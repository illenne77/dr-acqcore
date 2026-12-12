namespace AcqCore.Simulators.Virtual;

/// <summary>
/// 합성 팬텀과, 거기에 디텍터의 결함(오프셋, 화소별 감도 차이, 불량 화소, 잡음)을 더한 원시 영상을 만든다.
/// 실제 환자 영상이나 특정 장비의 특성을 흉내 낸 것이 아니라, 보정 단계의 효과가 보이도록 꾸민 값이다.
/// </summary>
public sealed class PhantomSource
{
    private readonly Random _noise;

    public PhantomSource(int width, int height, int seed) : this(width, height, seed, null)
    {
    }

    /// <summary>
    /// 공개 영상(표시용 16비트 흑백)을 바탕으로 쓴다. 표시 값을 디텍터 신호처럼 보이게 선형으로 옮긴다:
    /// 밝게 보이는 곳(뼈)은 신호가 작고 어둡게 보이는 곳(공기)은 신호가 크다. 물리 모델이 아니라 데모용 변환이다.
    /// </summary>
    public static PhantomSource FromDisplayImage(ushort[] pixels, int width, int height, bool brightIsAir, int seed)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != width * height)
        {
            throw new ArgumentException("화소 수가 너비 × 높이와 다릅니다.", nameof(pixels));
        }
        // 양 끝 0.5%를 잘라 범위를 정한다.
        var histogram = new int[65536];
        foreach (ushort p in pixels)
        {
            histogram[p]++;
        }
        int cut = pixels.Length / 200;
        int low = 0;
        for (int sum = 0; low < 65535 && (sum += histogram[low]) <= cut; low++)
        {
        }
        int high = 65535;
        for (int sum = 0; high > low && (sum += histogram[high]) <= cut; high--)
        {
        }
        double range = Math.Max(1, high - low);
        var clean = new ushort[pixels.Length];
        for (int i = 0; i < clean.Length; i++)
        {
            double normalized = Math.Clamp((pixels[i] - low) / range, 0.0, 1.0);
            double exposure = brightIsAir ? normalized : 1.0 - normalized;
            clean[i] = (ushort)(4000 + exposure * 34000);
        }
        return new PhantomSource(width, height, seed, clean);
    }

    private PhantomSource(int width, int height, int seed, ushort[]? clean)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 16);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 16);
        Width = width;
        Height = height;
        _noise = new Random(seed + 1000);
        var fixedPattern = new Random(seed);

        Clean = new ushort[width * height];
        Offset = new ushort[width * height];
        Gain = new float[width * height];
        DefectMap = new byte[width * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                double u = (x + 0.5) / width - 0.5;  // -0.5..0.5
                double v = (y + 0.5) / height - 0.5;
                Clean[i] = clean is null ? (ushort)PhantomSignal(u, v) : clean[i];

                // 오프셋: 바닥 값 + 세로줄 무늬 + 화소마다 조금씩 다른 값
                Offset[i] = (ushort)(200 + (x % 64 == 0 ? 40 : 0) + fixedPattern.Next(0, 12));

                // 감도: 가운데가 높고 가장자리가 낮음 + 오른쪽 절반이 5% 높음 + 화소마다 ±2%
                double radial = 1.0 - 0.5 * (u * u + v * v) / 0.5;
                double half = x >= width / 2 ? 1.05 : 1.0;
                Gain[i] = (float)(0.8 * radial * half * (1.0 + (fixedPattern.NextDouble() - 0.5) * 0.04) + 0.15);
            }
        }

        // 불량 화소: 흩어진 화소들과 죽은 가로줄 한 토막
        int scattered = Math.Max(4, width * height / 5000);
        for (int n = 0; n < scattered; n++)
        {
            DefectMap[fixedPattern.Next(0, width * height)] = (byte)(n % 2 == 0 ? 1 : 2); // 1: 죽은 화소, 2: 뜨거운 화소
        }
        int row = height / 3;
        for (int x = width / 4; x < width / 4 + width / 8; x++)
        {
            DefectMap[row * width + x] = 1;
        }
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>결함이 없는 이상적인 신호.</summary>
    public ushort[] Clean { get; }
    /// <summary>화소별 오프셋(잡음 제외).</summary>
    public ushort[] Offset { get; }
    /// <summary>화소별 감도.</summary>
    public float[] Gain { get; }
    /// <summary>0: 정상, 그 밖: 불량.</summary>
    public byte[] DefectMap { get; }

    /// <summary>노출 영상. mAs가 크면 신호가 커진다(10 mAs가 기준).</summary>
    public ushort[] CreateExposure(double milliampereSeconds)
    {
        double scale = Math.Clamp(milliampereSeconds / 10.0, 0.1, 1.6);
        return Create(i => Clean[i] * scale);
    }

    /// <summary>X선 없이 읽은 다크 프레임.</summary>
    public ushort[] CreateDark() => Create(_ => 0.0);

    /// <summary>아무것도 놓지 않고 고르게 쬔 플랫 프레임.</summary>
    public ushort[] CreateFlat() => Create(_ => 30000.0);

    private ushort[] Create(Func<int, double> signal)
    {
        var pixels = new ushort[Width * Height];
        lock (_noise)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                if (DefectMap[i] != 0)
                {
                    pixels[i] = DefectMap[i] == 1 ? (ushort)0 : ushort.MaxValue;
                    continue;
                }
                double detected = signal(i) * Gain[i];
                double sigma = 6.0 + Math.Sqrt(detected) * 0.25;
                double value = detected + Offset[i] + NextGaussian() * sigma;
                pixels[i] = (ushort)Math.Clamp(Math.Round(value), 0, 65535);
            }
        }
        return pixels;
    }

    private double NextGaussian()
    {
        double u1 = 1.0 - _noise.NextDouble();
        double u2 = _noise.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    // 흉부를 단순하게 본뜬 도형: 몸통 타원 안에 폐 두 개, 가운데 척추, 폐 위의 갈비뼈 줄무늬.
    private static double PhantomSignal(double u, double v)
    {
        const double air = 38000;
        bool body = u * u / (0.44 * 0.44) + v * v / (0.47 * 0.47) < 1.0;
        if (!body)
        {
            return air;
        }
        double signal = 7000;
        bool leftLung = Ellipse(u + 0.19, v + 0.03, 0.14, 0.30);
        bool rightLung = Ellipse(u - 0.19, v + 0.03, 0.14, 0.30);
        if (leftLung || rightLung)
        {
            signal = 24000;
            double rib = Math.Sin((v + Math.Abs(u) * 0.35) * 2.0 * Math.PI * 11.0);
            if (rib > 0.55)
            {
                signal -= 3500;
            }
            // 폐 안의 작은 원(결절처럼 보이는 표적)
            if (Ellipse(u - 0.21, v - 0.08, 0.018, 0.018))
            {
                signal -= 2500;
            }
        }
        if (Math.Abs(u) < 0.035)
        {
            signal -= 2500; // 척추
        }
        return signal;
    }

    private static bool Ellipse(double dx, double dy, double rx, double ry) =>
        dx * dx / (rx * rx) + dy * dy / (ry * ry) < 1.0;
}
