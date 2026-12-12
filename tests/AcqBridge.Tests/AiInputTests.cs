namespace AcqBridge.Tests;

// 엔진의 AI 전처리를 브리지로 불러 관리 float[]로 받는다. 계산 자체는 엔진 시험(ai_preprocess_tests.cpp)이 본다.
public class AiInputTests
{
    [Fact]
    public void ToAiInput_returns_size_times_size_floats_in_model_range()
    {
        // 4×4, 값 250, 창 0..1000 → (250 / 1000 × 2 − 1) × 1024 = −512.
        using ManagedImage image = TestSupport.Uniform(4, 4, 250);

        float[] input = image.ToAiInput(2, 0, 1000, false);

        Assert.Equal(4, input.Length);
        Assert.All(input, value => Assert.Equal(-512f, value, 3));
    }

    [Fact]
    public void Invert_flips_the_sign()
    {
        using ManagedImage image = TestSupport.Uniform(4, 4, 250);
        Assert.All(image.ToAiInput(2, 0, 1000, true), value => Assert.Equal(512f, value, 3));
    }

    [Fact]
    public void Wide_image_uses_the_centre_square()
    {
        // 8×4에서 가운데 4×4(x = 2..5)만 1000이다.
        using ManagedImage image = TestSupport.Generate(8, 4, (x, _) => (ushort)(x is >= 2 and <= 5 ? 1000 : 0));
        Assert.All(image.ToAiInput(2, 0, 1000, false), value => Assert.Equal(1024f, value, 3));
    }

    [Fact]
    public void Bad_window_becomes_BridgeException_and_bad_size_is_rejected()
    {
        using ManagedImage image = TestSupport.Uniform(4, 4, 1);

        var error = Assert.Throws<BridgeException>(() => image.ToAiInput(2, 10, 10, false));
        Assert.Equal(BridgeErrorCode.InvalidArgument, error.ErrorCode);
        Assert.Throws<ArgumentOutOfRangeException>(() => image.ToAiInput(0, 0, 1, false));
    }

    [Fact]
    public void Disposed_image_throws_and_nothing_leaks()
    {
        long before = ManagedImage.LiveNativeCount;
        ManagedImage image = TestSupport.Uniform(4, 4, 1);
        image.ToAiInput(2, 0, 10, false);
        image.Dispose();

        Assert.Throws<ObjectDisposedException>(() => image.ToAiInput(2, 0, 10, false));
        Assert.Equal(before, ManagedImage.LiveNativeCount);
    }
}
