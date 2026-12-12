namespace AcqCore.App.Controls;

/// <summary>
/// 활성 지도(작은 격자)를 화면에 그리기 위한 계산. 화면 요소를 모른다.
/// 격자의 칸 (i, j)는 단위 정사각형에서 [i/W, (i+1)/W) × [j/H, (j+1)/H)를 덮고, 값은 칸의 가운데에 있다고 본다.
/// </summary>
internal static class CamMath
{
    /// <summary>이 값보다 낮은 곳은 히트맵을 칠하지 않는다(가장 낮은 곳 0, 가장 높은 곳 1).</summary>
    public const double HeatThreshold = 0.5;

    /// <summary>가장 낮은 값을 0, 가장 높은 값을 1로 편다. 값이 모두 같으면 모두 0이다.</summary>
    public static float[] Normalize(IReadOnlyList<float> values)
    {
        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        foreach (float v in values)
        {
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
        var result = new float[values.Count];
        float range = max - min;
        if (!(range > 0) || !float.IsFinite(range))
        {
            return result;
        }
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = (values[i] - min) / range;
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
    /// 히트맵 색(앞에 곱하지 않은 값). 문턱 아래는 투명하고, 위로 갈수록 노랑에서 빨강으로, 더 불투명하게 간다.
    /// 무지개색을 쓰지 않는 까닭: 밝기가 들쭉날쭉해 없는 경계가 보인다.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) HeatColor(double value)
    {
        double t = (Math.Clamp(value, 0, 1) - HeatThreshold) / (1 - HeatThreshold);
        if (!(t > 0))
        {
            return (0, 0, 0, 0);
        }
        byte Mix(double from, double to) => (byte)Math.Round(from + (to - from) * t);
        return ((byte)Math.Round(150 * Math.Sqrt(t)), 255, Mix(215, 60), Mix(70, 40));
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
