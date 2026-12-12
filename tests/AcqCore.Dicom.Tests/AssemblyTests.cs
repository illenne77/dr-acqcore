namespace AcqCore.Dicom.Tests;

public class AssemblyTests
{
    [Fact]
    public void Assembly_loads()
    {
        Assert.Equal("AcqCore.Dicom", AcqCore.Dicom.AssemblyMarker.Name);
    }
}
