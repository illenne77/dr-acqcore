using AcqCore.Devices;

namespace AcqCore.App.Services;

/// <summary>
/// 보정 마법사가 쓰는 계산: 여러 장 평균, 다크·플랫에서 불량 화소 찾기.
/// 일반적인 방법이다(출처는 docs/decisions/ADR-0003). 문턱 값은 데모용이다.
/// </summary>
public static class CalibrationMath
{
    /// <summary>같은 크기의 프레임 여러 장을 화소별로 평균한다. 잡음이 줄어든다.</summary>
    public static RawFrame Average(IReadOnlyList<RawFrame> frames)
    {
        if (frames.Count == 0)
        {
            throw new ArgumentException("프레임이 없습니다.", nameof(frames));
        }
        RawFrame first = frames[0];
        var sum = new uint[first.Pixels.Length];
        foreach (RawFrame frame in frames)
        {
            if (frame.Width != first.Width || frame.Height != first.Height)
            {
                throw new ArgumentException("프레임 크기가 서로 다릅니다.", nameof(frames));
            }
            for (int i = 0; i < sum.Length; i++)
            {
                sum[i] += frame.Pixels[i];
            }
        }
        var pixels = new ushort[sum.Length];
        uint half = (uint)frames.Count / 2;
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (ushort)((sum[i] + half) / (uint)frames.Count);
        }
        return first with { Pixels = pixels };
    }

    /// <summary>
    /// 불량 화소 지도를 만든다(0: 정상, 1: 불량).
    /// 플랫에서 다크를 뺀 응답이 주변(가로세로 2×radius+1 창) 평균과 tolerance 비율보다 더 다르면 불량으로 본다.
    /// 죽은 화소(응답 없음)와 뜨거운 화소(늘 포화)가 모두 걸린다.
    /// </summary>
    public static byte[] FindDefects(RawFrame dark, RawFrame flat, int radius = 8, double tolerance = 0.3)
    {
        if (dark.Width != flat.Width || dark.Height != flat.Height)
        {
            throw new ArgumentException("다크와 플랫의 크기가 다릅니다.");
        }
        int width = flat.Width;
        int height = flat.Height;
        var response = new double[width * height];
        for (int i = 0; i < response.Length; i++)
        {
            response[i] = Math.Max(0, flat.Pixels[i] - dark.Pixels[i]);
        }

        // 적분 영상으로 창 평균을 빠르게 구한다.
        var integral = new double[(width + 1) * (height + 1)];
        for (int y = 0; y < height; y++)
        {
            double rowSum = 0;
            for (int x = 0; x < width; x++)
            {
                rowSum += response[y * width + x];
                integral[(y + 1) * (width + 1) + x + 1] = integral[y * (width + 1) + x + 1] + rowSum;
            }
        }

        var map = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            int y0 = Math.Max(0, y - radius);
            int y1 = Math.Min(height, y + radius + 1);
            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Max(0, x - radius);
                int x1 = Math.Min(width, x + radius + 1);
                double sum = integral[y1 * (width + 1) + x1] - integral[y0 * (width + 1) + x1]
                             - integral[y1 * (width + 1) + x0] + integral[y0 * (width + 1) + x0];
                int count = (x1 - x0) * (y1 - y0);
                double value = response[y * width + x];
                // 자기 자신은 평균에서 뺀다(뜨거운 화소가 제 평균을 끌어올리지 않게).
                double mean = (sum - value) / (count - 1);
                if (Math.Abs(value - mean) > tolerance * Math.Max(mean, 1.0))
                {
                    map[y * width + x] = 1;
                }
            }
        }
        return map;
    }
}
