namespace AcqCore.App.Tests;

public class AssemblyTests
{
    [Fact]
    public void App_assembly_loads()
    {
        Assert.Equal("AcqCore.App", typeof(AcqCore.App.MainWindow).Assembly.GetName().Name);
    }
}
