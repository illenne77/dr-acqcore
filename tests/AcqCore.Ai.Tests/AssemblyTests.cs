namespace AcqCore.Ai.Tests;

public class AssemblyTests
{
    [Fact]
    public void Assembly_loads()
    {
        Assert.Equal("AcqCore.Ai", AcqCore.Ai.AssemblyMarker.Name);
    }
}
