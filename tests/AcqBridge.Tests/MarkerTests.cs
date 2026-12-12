namespace AcqBridge.Tests;

// 엔진의 마커 그리기를 브리지로 부른다. 그린 모양은 엔진 시험(marker_tests.cpp)이 본다.
public class MarkerTests
{
    private const ushort Background = 30000;

    [Fact]
    public void DrawMarker_writes_the_letter_and_its_outline_into_the_image()
    {
        using ManagedImage image = TestSupport.Uniform(200, 160, Background);

        image.DrawMarker('L', 100, 80, 60, 65535);

        ushort[] pixels = image.ToArray();
        Assert.Contains((ushort)65535, pixels);
        Assert.Contains((ushort)0, pixels);
        Assert.Equal(Background, pixels[0]);
        // L의 아래 가로 획의 가운데: 중심에서 아래로 높이의 절반
        Assert.Equal(65535, pixels[(80 + 30) * 200 + 100]);
    }

    [Fact]
    public void Clone_is_independent_of_the_source()
    {
        using ManagedImage source = TestSupport.Uniform(120, 120, Background);
        using ManagedImage copy = source.Clone();

        copy.DrawMarker('R', 60, 60, 50, 65535);

        Assert.All(source.ToArray(), value => Assert.Equal(Background, value));
        Assert.Contains((ushort)65535, copy.ToArray());
    }

    [Fact]
    public void An_unknown_letter_or_a_tiny_height_is_a_bridge_error()
    {
        using ManagedImage image = TestSupport.Uniform(100, 100, Background);
        Assert.Throws<BridgeException>(() => image.DrawMarker('X', 50, 50, 40, 65535));
        Assert.Throws<BridgeException>(() => image.DrawMarker('L', 50, 50, 2, 65535));
        Assert.Throws<BridgeException>(() => MarkerShape.Outline('?'));
    }

    [Theory]
    [InlineData('L')]
    [InlineData('R')]
    public void Shape_is_a_polyline_inside_the_letter_box(char letter)
    {
        double[] outline = MarkerShape.Outline(letter);
        double aspect = MarkerShape.Aspect(letter);

        Assert.True(outline.Length >= 6 && outline.Length % 2 == 0);
        for (int i = 0; i < outline.Length; i += 2)
        {
            Assert.InRange(outline[i], 0, aspect);
            Assert.InRange(outline[i + 1], 0, 1);
        }
        Assert.InRange(MarkerShape.StrokeRatio, 0.05, 0.3);
        Assert.True(MarkerShape.OutlineRatio > MarkerShape.StrokeRatio);
    }
}
