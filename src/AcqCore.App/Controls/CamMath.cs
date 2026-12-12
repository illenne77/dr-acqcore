namespace AcqCore.App.Controls;

/// <summary>
/// 활성 지도(작은 격자)를 화면에 그리기 위한 계산. 화면 요소를 모른다.
/// 격자의 칸 (i, j)는 단위 정사각형에서 [i/W, (i+1)/W) × [j/H, (j+1)/H)를 덮고, 값은 칸의 가운데에 있다고 본다.
/// </summary>
internal static class CamMath
{

    /// <summary>
    /// 지도 값이 이만큼이면 가장 진하게 그린다. 가장 높은 칸이 이보다 크면 그 칸을 기준으로 삼는다.
    /// 지도마다 최댓값으로 펴면 근거가 약한 지도도 빨갛게 보이므로 바닥을 둔다. 3은 이 데모에서 고른 값이다.
    /// </summary>
    public const float PositiveScaleFloor = 3f;

    /// <summary>윤곽선을 그리는 높이(PositiveEvidence가 낸 0~1 값).</summary>
    public const double ContourOuterLevel = 0.15;
    public const double ContourInnerLevel = 0.6;

    /// <summary>
    /// 소견 쪽 근거만 남긴다. 지도의 칸 값은 그 자리가 소견 쪽으로 기여한 양이고 음수는 "아니다" 쪽이다.
    /// 0 이하는 0으로, 양수는 max(가장 높은 칸, PositiveScaleFloor)로 나눠 0~1로 만든다.
    /// 양수인 칸이 없으면 모두 0이라 그릴 것이 없다.
    /// </summary>
    public static float[] PositiveEvidence(IReadOnlyList<float> values)
    {
        float max = 0f;
        foreach (float v in values)
        {
            if (float.IsFinite(v))
            {
                max = Math.Max(max, v);
            }
        }
        var result = new float[values.Count];
        if (!(max > 0))
        {
            return result;
        }
        float scale = Math.Max(max, PositiveScaleFloor);
        for (int i = 0; i < result.Length; i++)
        {
            float v = values[i];
            result[i] = float.IsFinite(v) && v > 0 ? v / scale : 0f;
        }
        return result;
    }

    /// <summary>
    /// 격자를 size × size로 늘린다(쌍선형 보간, 가장자리 밖은 가장자리 값).
    /// 결과의 (u, v)는 단위 정사각형의 ((u + 0.5) / size, (v + 0.5) / size) 자리의 값이다.
    /// </summary>
    public static float[] Upsample(float[] values, int width, int height, int size)
    {
        if (width < 1 || height < 1 || values.Length != width * height)
        {
            throw new ArgumentException("격자 크기와 값의 개수가 맞지 않습니다.", nameof(values));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var result = new float[size * size];
        for (int v = 0; v < size; v++)
        {
            double sy = Math.Clamp((v + 0.5) / size * height - 0.5, 0, height - 1);
            int y0 = Math.Min((int)sy, height - 1);
            int y1 = Math.Min(y0 + 1, height - 1);
            double fy = sy - y0;
            for (int u = 0; u < size; u++)
            {
                double sx = Math.Clamp((u + 0.5) / size * width - 0.5, 0, width - 1);
                int x0 = Math.Min((int)sx, width - 1);
                int x1 = Math.Min(x0 + 1, width - 1);
                double fx = sx - x0;
                double top = values[y0 * width + x0] * (1 - fx) + values[y0 * width + x1] * fx;
                double bottom = values[y1 * width + x0] * (1 - fx) + values[y1 * width + x1] * fx;
                result[v * size + u] = (float)(top * (1 - fy) + bottom * fy);
            }
        }
        return result;
    }

    /// <summary>
    /// size × size 격자(Upsample의 결과)에서 값이 level인 선을 찾는다(marching squares).
    /// 선분의 좌표는 단위 정사각형 기준이다. 격자 가장자리에서 선은 닫히지 않고 끊긴다.
    /// </summary>
    public static List<(double X0, double Y0, double X1, double Y1)> Contours(float[] grid, int size, double level)
    {
        if (size < 2 || grid.Length != size * size)
        {
            throw new ArgumentException("격자 크기와 값의 개수가 맞지 않습니다.", nameof(grid));
        }
        var segments = new List<(double, double, double, double)>();
        Span<(double X, double Y)> hits = stackalloc (double, double)[4];
        for (int v = 0; v < size - 1; v++)
        {
            for (int u = 0; u < size - 1; u++)
            {
                double a = grid[v * size + u];           // 왼쪽 위
                double b = grid[v * size + u + 1];       // 오른쪽 위
                double c = grid[(v + 1) * size + u + 1]; // 오른쪽 아래
                double d = grid[(v + 1) * size + u];     // 왼쪽 아래
                int count = 0;
                // 변의 순서: 위, 오른쪽, 아래, 왼쪽
                if (Crosses(a, b, level, out double t)) { hits[count++] = (u + t, v); }
                if (Crosses(b, c, level, out t)) { hits[count++] = (u + 1, v + t); }
                if (Crosses(d, c, level, out t)) { hits[count++] = (u + t, v + 1); }
                if (Crosses(a, d, level, out t)) { hits[count++] = (u, v + t); }
                if (count == 2)
                {
                    segments.Add(Segment(hits[0], hits[1], size));
                }
                else if (count == 4)
                {
                    // 대각선끼리 같은 쪽인 칸: 가운데 값이 왼쪽 위와 같은 쪽이면 왼쪽 위를 잇는 쪽으로 가른다.
                    bool centreHigh = (a + b + c + d) / 4 >= level;
                    if (centreHigh == (a >= level))
                    {
                        segments.Add(Segment(hits[0], hits[1], size));
                        segments.Add(Segment(hits[2], hits[3], size));
                    }
                    else
                    {
                        segments.Add(Segment(hits[0], hits[3], size));
                        segments.Add(Segment(hits[1], hits[2], size));
                    }
                }
            }
        }
        return segments;
    }

    /// <summary>
    /// 히트맵이 가장 진한 곳의 불투명도(0~255). 90이면 약 35%라 아래 영상이 65%쯤 비친다.
    /// </summary>
    public const byte MaxHeatAlpha = 90;

    /// <summary>모델의 기준점. 점수가 이보다 높으면 "있음" 쪽이다.</summary>
    public const double OperatingPoint = 0.5;

    /// <summary>
    /// 소견 점수에 따른 진하기(0~1). 기준점 이상이면 1, 그 아래는 점수에 비례해 옅어진다.
    /// 지도는 소견마다 따로 펴서 그리므로, 이것이 없으면 점수 0.02인 소견도 진하게 보인다.
    /// </summary>
    public static double Strength(double score) =>
        double.IsNaN(score) ? 0 : Math.Clamp(score / OperatingPoint, 0, 1);

    /// <summary>
    /// Jet 컬러맵(0 = 남색, 파랑, 청록, 초록, 노랑, 빨강, 1 = 검붉은색). 흔히 쓰는 조각 선형 식이다:
    /// 성분마다 1.5 - |4v - c|를 0~1로 자른다(c는 빨강 3, 초록 2, 파랑 1).
    /// </summary>
    public static (byte R, byte G, byte B) Jet(double value)
    {
        double v = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
        static byte Channel(double v, double centre) => (byte)Math.Round(255 * Math.Clamp(1.5 - Math.Abs(4 * v - centre), 0, 1));
        return (Channel(v, 3), Channel(v, 2), Channel(v, 1));
    }

    /// <summary>
    /// 히트맵 색(앞에 곱하지 않은 값). value는 PositiveEvidence가 낸 0~1 값이고 0은 칠하지 않는다.
    /// 0에서 1까지를 Jet 전체(파랑에서 빨강)로 칠하고, 위로 갈수록 더 불투명하게 한다.
    /// strength는 소견 점수에 따른 진하기.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) HeatColor(double value, double strength = 1)
    {
        double t = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
        if (!(t > 0))
        {
            return (0, 0, 0, 0);
        }
        (byte r, byte g, byte b) = Jet(t);
        return ((byte)Math.Round(MaxHeatAlpha * Math.Sqrt(t) * Math.Clamp(strength, 0, 1)), r, g, b);
    }

    private static bool Crosses(double from, double to, double level, out double t)
    {
        t = 0;
        if ((from >= level) == (to >= level))
        {
            return false;
        }
        t = (level - from) / (to - from);
        return true;
    }

    private static (double, double, double, double) Segment((double X, double Y) p, (double X, double Y) q, int size) =>
        ((p.X + 0.5) / size, (p.Y + 0.5) / size, (q.X + 0.5) / size, (q.Y + 0.5) / size);
}
