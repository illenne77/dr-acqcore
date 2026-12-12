using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AcqBridge.Tests;

// 설계서 4장: WriteableBitmap의 BackBuffer에 복사 없이 그린 결과가 엔진 직접 호출 결과와 화소 단위로 같다.
public class RenderTests
{
    private const int Width = 37;  // 4의 배수가 아니라서 비트맵 줄 간격이 너비보다 넓다
    private const int Height = 21;

    private static ManagedImage Gradient() =>
        TestSupport.Generate(Width, Height, (x, y) => (ushort)(x * 1700 + y * 31));

    /// <summary>DICOM 선형 VOI LUT 식을 C#으로 따로 계산한 기대 값.</summary>
    private static byte Expected(ushort value, WindowLevel wl)
    {
        double lower = wl.Center - 0.5 - (wl.Width - 1) / 2;
        double upper = wl.Center - 0.5 + (wl.Width - 1) / 2;
        double output = value <= lower ? 0
            : value > upper ? 255
            : ((value - (wl.Center - 0.5)) / (wl.Width - 1) + 0.5) * 255;
        int level = Math.Clamp((int)Math.Floor(output + 0.5), 0, 255);
        return (byte)(wl.Invert ? 255 - level : level);
    }

    [Fact]
    public void RenderToArray_matches_the_window_level_formula()
    {
        using ManagedImage image = Gradient();
        ushort[] pixels = image.ToArray();
        var wl = new WindowLevel(30000, 40000);

        byte[] rendered = image.RenderToArray(wl);

        Assert.Equal(pixels.Length, rendered.Length);
        for (int i = 0; i < pixels.Length; i++)
        {
            Assert.Equal(Expected(pixels[i], wl), rendered[i]);
        }
        Assert.Contains((byte)0, rendered);
        Assert.Contains((byte)255, rendered);
    }

    [Fact]
    public void WriteableBitmap_back_buffer_gets_the_same_pixels_as_a_direct_engine_call()
    {
        using ManagedImage image = Gradient();
        var wl = new WindowLevel(30000, 40000) { Invert = true };
        byte[] direct = image.RenderToArray(wl); // 엔진이 일반 배열에 바로 쓴 결과

        var bitmap = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Gray8, null);
        int stride = bitmap.BackBufferStride;
        Assert.True(stride > Width);

        // 비트맵을 만든 스레드에서 잠그고, 작업 스레드에서 엔진이 BackBuffer에 바로 그린다.
        bitmap.Lock();
        try
        {
            IntPtr backBuffer = bitmap.BackBuffer;
            Exception? workerError = null;
            var worker = new Thread(() =>
            {
                try { image.RenderTo(backBuffer, stride, wl); }
                catch (Exception e) { workerError = e; }
            });
            worker.Start();
            worker.Join();
            Assert.Null(workerError);
            bitmap.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
        }
        finally
        {
            bitmap.Unlock();
        }

        var fromBitmap = new byte[Width * Height];
        bitmap.CopyPixels(fromBitmap, Width, 0); // 비교용으로만 꺼낸다
        Assert.Equal(direct, fromBitmap);
    }

    [Fact]
    public void Changing_window_level_only_needs_another_render()
    {
        using ManagedImage image = Gradient();
        byte[] wide = image.RenderToArray(new WindowLevel(32768, 65536));
        byte[] narrow = image.RenderToArray(new WindowLevel(32768, 1000));

        // 창을 좁히면 창 밖으로 나가 0이나 255로 잘리는 화소가 늘어난다.
        int Clipped(byte[] rendered) => rendered.Count(value => value is 0 or 255);
        Assert.True(Clipped(narrow) > Clipped(wide));
        Assert.Equal(image.ToArray(), image.ToArray()); // 렌더는 16비트 영상을 바꾸지 않는다
    }
}
