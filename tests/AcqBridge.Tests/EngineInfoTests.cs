namespace AcqBridge.Tests;

// 네이티브 엔진 → C++/CLI 브리지 → C# 호출이 한 줄로 이어지는지 본다.
public class EngineInfoTests
{
    [Fact]
    public void Version_comes_from_native_engine()
    {
        Assert.Equal("0.1.0", EngineInfo.Version);
    }

    [Fact]
    public void Imaging_backend_is_OpenCV_4()
    {
        Assert.StartsWith("4.", EngineInfo.ImagingBackendVersion);
    }
}
