namespace AcqCore.Devices.Tests;

public class AssemblyTests
{
    [Fact]
    public void Assembly_loads()
    {
        Assert.Equal("AcqCore.Devices", AcqCore.Devices.AssemblyMarker.Name);
    }
}
