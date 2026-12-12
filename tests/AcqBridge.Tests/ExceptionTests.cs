namespace AcqBridge.Tests;

// 네이티브 예외가 관리 코드로 그대로 새지 않고 BridgeException으로 바뀌는지 본다.
public class ExceptionTests
{
    [Fact]
    public void Bad_image_size_becomes_BridgeException_with_code_and_message()
    {
        var error = Assert.Throws<BridgeException>(() => new ManagedImage(0, 10));
        Assert.Equal(BridgeErrorCode.InvalidArgument, error.ErrorCode);
        Assert.Contains("영상 크기", error.Message); // UTF-8 메시지가 깨지지 않는다
    }

    [Fact]
    public void Missing_calibration_is_reported()
    {
        using var input = TestSupport.Uniform(8, 8, 1000);
        using var pipeline = new ProcessingPipeline();
        var error = Assert.Throws<BridgeException>(() => pipeline.Process(input, null));
        Assert.Equal(BridgeErrorCode.CalibrationMissing, error.ErrorCode);
    }

    [Fact]
    public void Calibration_size_mismatch_is_reported()
    {
        using var input = TestSupport.Uniform(8, 8, 1000);
        using var dark = TestSupport.Uniform(4, 4, 100);
        using var calibration = new CalibrationStore();
        calibration.SetDark(dark);
        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.OffsetEnabled = true;

        var error = Assert.Throws<BridgeException>(() => pipeline.Process(input, calibration));
        Assert.Equal(BridgeErrorCode.SizeMismatch, error.ErrorCode);

        using var flat = TestSupport.Uniform(8, 8, 2000);
        error = Assert.Throws<BridgeException>(() => calibration.SetFlat(flat));
        Assert.Equal(BridgeErrorCode.SizeMismatch, error.ErrorCode);
    }

    [Fact]
    public void Out_of_range_options_are_reported()
    {
        using var input = TestSupport.Uniform(8, 8, 1000);
        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.DenoiseDiameter = 0;
        var error = Assert.Throws<BridgeException>(() => pipeline.Process(input, null));
        Assert.Equal(BridgeErrorCode.InvalidArgument, error.ErrorCode);
    }

    [Fact]
    public void Missing_calibration_file_is_an_io_error()
    {
        using var calibration = new CalibrationStore();
        string path = Path.Combine(Path.GetTempPath(), "acq-no-such-file-" + Guid.NewGuid().ToString("N") + ".acqcal");
        var error = Assert.Throws<BridgeException>(() => calibration.Load(path));
        Assert.Equal(BridgeErrorCode.Io, error.ErrorCode);
    }

    [Fact]
    public void Bad_render_arguments_are_reported()
    {
        using var image = TestSupport.Uniform(4, 4, 100);
        var error = Assert.Throws<BridgeException>(() => image.RenderTo(IntPtr.Zero, 4, new WindowLevel(100, 200)));
        Assert.Equal(BridgeErrorCode.InvalidArgument, error.ErrorCode);

        error = Assert.Throws<BridgeException>(() => image.RenderToArray(new WindowLevel(100, 0)));
        Assert.Equal(BridgeErrorCode.InvalidArgument, error.ErrorCode);
    }

    [Fact]
    public void Null_arguments_are_ordinary_dotnet_exceptions()
    {
        using var pipeline = new ProcessingPipeline();
        using var calibration = new CalibrationStore();
        Assert.Throws<ArgumentNullException>(() => pipeline.Process(null!, null));
        Assert.Throws<ArgumentNullException>(() => calibration.SetDark(null!));
        Assert.Throws<ArgumentNullException>(() => calibration.Save(null!));
    }
}
