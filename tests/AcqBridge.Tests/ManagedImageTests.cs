namespace AcqBridge.Tests;

public class ManagedImageTests
{
    [Fact]
    public void Pixels_round_trip_through_native_memory()
    {
        ushort[] pixels = [0, 1, 500, 65535, 1234, 42];
        using var image = ManagedImage.FromPixels(pixels, 3, 2);

        Assert.Equal(3, image.Width);
        Assert.Equal(2, image.Height);
        Assert.Equal(pixels, image.ToArray());
    }

    [Fact]
    public void FromPixels_copies_so_later_array_changes_do_not_show()
    {
        ushort[] pixels = [10, 20, 30, 40];
        using var image = ManagedImage.FromPixels(pixels, 2, 2);
        pixels[0] = 999;
        Assert.Equal(10, image.ToArray()[0]);
    }

    [Fact]
    public void FromPixels_rejects_wrong_length_without_leaking()
    {
        long before = ManagedImage.LiveNativeCount;
        Assert.Throws<ArgumentException>(() => ManagedImage.FromPixels(new ushort[5], 3, 2));
        Assert.Throws<ArgumentNullException>(() => ManagedImage.FromPixels(null!, 3, 2));
        Assert.Equal(before, ManagedImage.LiveNativeCount);
    }

    [Fact]
    public void Dispose_releases_native_memory_once()
    {
        long before = ManagedImage.LiveNativeCount;
        var image = new ManagedImage(16, 16);
        Assert.Equal(before + 1, ManagedImage.LiveNativeCount);

        image.Dispose();
        image.Dispose(); // 두 번 불러도 안전하다
        Assert.True(image.IsDisposed);
        Assert.Equal(before, ManagedImage.LiveNativeCount);
    }

    [Fact]
    public void Disposed_image_throws_ObjectDisposedException()
    {
        var image = new ManagedImage(4, 4);
        image.Dispose();
        Assert.Throws<ObjectDisposedException>(() => image.Width);
        Assert.Throws<ObjectDisposedException>(() => image.ToArray());
        Assert.Throws<ObjectDisposedException>(() => image.RenderToArray(new WindowLevel(100, 200)));
    }

    [Fact]
    public void AutoWindowLevel_comes_from_engine()
    {
        using var image = TestSupport.Generate(100, 10, (x, y) => (ushort)(1000 + x * 10 + y));
        WindowLevel wl = image.AutoWindowLevel();
        Assert.InRange(wl.Center, 1470, 1530);
        Assert.InRange(wl.Width, 960, 1040);
        Assert.False(wl.Invert);
    }
}
