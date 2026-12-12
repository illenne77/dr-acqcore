using FellowOakDicom;

namespace AcqCore.Dicom.Tests;

// 영상을 돌리거나 뒤집어 저장할 때 방향 속성이 화소와 맞는지 본다.
public class OrientationAttributeTests
{
    [Theory]
    // 흉부 정면(PA): 돌리기 전에는 행이 환자 왼쪽(L), 열이 발(F)을 향한다.
    [InlineData("PA", 0, false, "L", "F")]
    [InlineData("PA", 1, false, "H", "L")] // 시계 방향 90도: 머리가 오른쪽으로, 환자 왼쪽이 아래로 간다
    [InlineData("PA", 2, false, "R", "H")]
    [InlineData("PA", 3, false, "F", "R")]
    [InlineData("PA", 0, true, "R", "F")]  // 좌우 뒤집기
    [InlineData("PA", 2, true, "L", "H")]  // 상하 뒤집기(좌우로 뒤집고 180도)
    [InlineData("PA", 1, true, "H", "R")]
    [InlineData("LAT", 0, false, "P", "F")]
    [InlineData("LAT", 1, false, "H", "P")]
    [InlineData("LAT", 0, true, "A", "F")]
    public void Patient_orientation_follows_the_pixels(string view, int quarterTurns, bool flip, string row, string column)
    {
        Assert.Equal([row, column], DxImageBuilder.PatientOrientationFor(view, quarterTurns, flip));
    }

    [Fact]
    public void Four_quarter_turns_and_two_flips_return_to_the_start()
    {
        Assert.Equal(["L", "F"], DxImageBuilder.PatientOrientationFor("PA", 4, false));
        Assert.Equal(["L", "F"], DxImageBuilder.PatientOrientationFor("PA", -4, false));
    }

    [Fact]
    public void A_turned_image_is_written_with_its_new_size_and_orientation()
    {
        // 돌린 뒤의 영상: 가로 6, 세로 8(돌리기 전 8×6을 시계 방향으로 90도)
        DxImageInfo info = Sample.Image(width: 6, height: 8) with { QuarterTurnsCw = 1 };

        DicomDataset ds = DxImageBuilder.Build(info);

        Assert.Equal(8, ds.GetSingleValue<ushort>(DicomTag.Rows));
        Assert.Equal(6, ds.GetSingleValue<ushort>(DicomTag.Columns));
        Assert.Equal(["H", "L"], ds.GetValues<string>(DicomTag.PatientOrientation));
    }

    [Fact]
    public void An_unturned_image_keeps_the_view_default()
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image());
        Assert.Equal(["L", "F"], ds.GetValues<string>(DicomTag.PatientOrientation));
    }
}
