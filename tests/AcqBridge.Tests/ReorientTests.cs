namespace AcqBridge.Tests;

// 엔진의 방향 바꾸기를 브리지로 부른다. 화소가 어디로 가는지는 엔진 시험(orientation_tests.cpp)이 본다.
public class ReorientTests
{
    // 3×2 영상:  1  2  3
    //           11 12 13
    private static ManagedImage Sample() => TestSupport.Generate(3, 2, (x, y) => (ushort)(10 * y + x + 1));

    [Fact]
    public void Quarter_turn_swaps_the_sides_and_leaves_the_source_alone()
    {
        using ManagedImage source = Sample();

        using ManagedImage turned = source.Reorient(1, false);

        Assert.Equal((2, 3), (turned.Width, turned.Height));
        Assert.Equal(new ushort[] { 11, 1, 12, 2, 13, 3 }, turned.ToArray());
        Assert.Equal((3, 2), (source.Width, source.Height));
        Assert.Equal(new ushort[] { 1, 2, 3, 11, 12, 13 }, source.ToArray());
    }

    [Fact]
    public void Flip_is_applied_before_the_rotation()
    {
        using ManagedImage source = Sample();
        using ManagedImage flipped = source.Reorient(0, true);
        using ManagedImage both = source.Reorient(1, true);

        Assert.Equal(new ushort[] { 3, 2, 1, 13, 12, 11 }, flipped.ToArray());
        Assert.Equal(new ushort[] { 13, 3, 12, 2, 11, 1 }, both.ToArray());
    }

    [Fact]
    public void The_new_image_is_owned_separately()
    {
        long before = ManagedImage.LiveNativeCount;
        ManagedImage source = Sample();
        ManagedImage turned = source.Reorient(2, false);
        Assert.Equal(before + 2, ManagedImage.LiveNativeCount);

        source.Dispose();
        Assert.Equal(new ushort[] { 13, 12, 11, 3, 2, 1 }, turned.ToArray()); // 원본을 해제해도 쓸 수 있다
        turned.Dispose();
        Assert.Equal(before, ManagedImage.LiveNativeCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void Turns_out_of_range_are_rejected(int quarterTurns)
    {
        using ManagedImage source = Sample();
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Reorient(quarterTurns, false));
    }

    [Fact]
    public void A_disposed_image_cannot_be_reoriented()
    {
        ManagedImage source = Sample();
        source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.Reorient(1, false));
    }
}
