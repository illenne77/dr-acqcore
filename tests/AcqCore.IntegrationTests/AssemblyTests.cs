namespace AcqCore.IntegrationTests;

public class AssemblyTests
{
    [Fact]
    public void App_and_simulators_load_together()
    {
        Assert.Equal("AcqCore.App", typeof(AcqCore.App.MainWindow).Assembly.GetName().Name);
        Assert.Equal("AcqCore.Simulators", typeof(AcqCore.Simulators.MainWindow).Assembly.GetName().Name);
    }
}
