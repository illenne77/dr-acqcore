using System.Windows;
using AcqCore.App.Controls;
using AcqCore.App.Services;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Devices.Transport;
using Microsoft.Extensions.DependencyInjection;

namespace AcqCore.App;

public partial class App : Application
{
    // 가상 장비(AcqCore.Simulators)의 기본 포트.
    private const string DeviceHost = "127.0.0.1";
    private const int DetectorControlPort = 47001;
    private const int DetectorImagePort = 47002;
    private const int GeneratorPort = 47003;

    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _services = ConfigureServices();
        _services.GetRequiredService<MainWindow>().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.OnExit(e);
    }

    private ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new DeviceSettings());
        services.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(Dispatcher));
        services.AddSingleton<IEventLog, EventLog>();
        services.AddSingleton<IWorklistSource, SampleWorklistSource>();
        services.AddSingleton<IImageProcessingService, BridgeImageProcessingService>();
        // DICOM 상대는 실행 파일 옆의 acqcore.json으로 바꾼다. 없으면 시뮬레이터의 가상 PACS를 쓴다.
        services.AddSingleton(DicomSettings.LoadOrDefault(Path.Combine(AppContext.BaseDirectory, "acqcore.json")));
        services.AddSingleton<IDicomService, DicomService>();
        // AI 모델 파일은 저장소에 없다. 없으면 미리보기만 꺼지고 나머지는 그대로 돈다.
        services.AddSingleton(AiSettings.Locate(AppContext.BaseDirectory));
        services.AddSingleton<IAiPreviewService, OnnxAiPreviewService>();
        services.AddSingleton<IDetectorService>(provider => new DetectorClient(
            () => new TcpTransport(DeviceHost, DetectorControlPort),
            () => new TcpTransport(DeviceHost, DetectorImagePort),
            provider.GetRequiredService<DeviceSettings>()));
        services.AddSingleton<IGeneratorService>(provider => new GeneratorClient(
            () => new TcpTransport(DeviceHost, GeneratorPort),
            provider.GetRequiredService<DeviceSettings>()));
        services.AddSingleton<AcquisitionWorkflow>();
        services.AddSingleton<WorklistViewModel>();
        services.AddSingleton<AcquisitionViewModel>();
        services.AddSingleton<ReviewViewModel>();
        services.AddSingleton(provider => new CalibrationViewModel(
            provider.GetRequiredService<AcquisitionWorkflow>(),
            Path.Combine(AppContext.BaseDirectory, "data", "calibration.bin")));
        services.AddSingleton<EventLogViewModel>();
        services.AddSingleton<AiPreviewViewModel>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }
}
