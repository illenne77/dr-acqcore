using AcqCore.App.Services;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Devices.Transport;
using AcqCore.Simulators.Virtual;

namespace AcqCore.IntegrationTests;

/// <summary>
/// 가상 장비를 프로세스 안에 띄우고(창 없음), 실제 TCP 클라이언트와 실제 엔진(브리지)으로 촬영 흐름을 끝까지 돌린다.
/// </summary>
public sealed class AcquisitionIntegrationTests : IAsyncLifetime
{
    private const int ImageSize = 256;
    private static readonly StudyItem Study = new("ACC-INT", "ID-INT", "TEST^INTEGRATION", "CHEST", "PA", 110, 10);

    private readonly SimulatorHost _simulator = new(new SimulatorOptions
    {
        DetectorControlPort = 0,
        DetectorImagePort = 0,
        GeneratorPort = 0,
        ImageWidth = ImageSize,
        ImageHeight = ImageSize,
        PrepareDelay = TimeSpan.FromMilliseconds(30),
        ExposureDuration = TimeSpan.FromMilliseconds(30),
    });

    private readonly DeviceSettings _settings = new()
    {
        ResponseTimeout = TimeSpan.FromMilliseconds(250),
        MaxRetries = 1,
        ReadyTimeout = TimeSpan.FromSeconds(3),
        ExposureTimeout = TimeSpan.FromSeconds(3),
        ImageTimeout = TimeSpan.FromSeconds(3),
        ConnectAttempts = 2,
        ReconnectDelay = TimeSpan.FromMilliseconds(50),
    };

    private readonly EventLog _log = new();
    private BridgeImageProcessingService _processing = null!;
    private DetectorClient _detector = null!;
    private GeneratorClient _generator = null!;
    private AcquisitionWorkflow _workflow = null!;

    public Task InitializeAsync()
    {
        _simulator.Start();
        _processing = new BridgeImageProcessingService();
        _detector = new DetectorClient(
            () => new TcpTransport("127.0.0.1", _simulator.DetectorControlPort),
            () => new TcpTransport("127.0.0.1", _simulator.DetectorImagePort),
            _settings);
        _generator = new GeneratorClient(() => new TcpTransport("127.0.0.1", _simulator.GeneratorPort), _settings);
        _workflow = new AcquisitionWorkflow(_detector, _generator, _processing, _log, _settings);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _workflow.CancelStudy();
        await _detector.DisposeAsync();
        await _generator.DisposeAsync();
        _processing.Dispose();
        await _simulator.DisposeAsync();
    }

    private async Task ToReadyAsync()
    {
        await _workflow.ConnectAsync();
        Assert.Equal(WorkflowState.Idle, _workflow.State);
        Assert.True(_workflow.SelectStudy(Study));
        await _workflow.PrepareAsync();
        Assert.True(_workflow.State == WorkflowState.Ready, Dump());
    }

    private string Dump() => $"상태 {_workflow.State}, 이유 '{_workflow.FaultReason}'\n" + string.Join("\n", _log.Entries);

    private async Task WaitForStateAsync(WorkflowState expected)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (_workflow.State != expected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.True(_workflow.State == expected, Dump());
    }

    [Fact]
    public async Task One_expose_command_receives_and_processes_an_image()
    {
        await ToReadyAsync();
        Assert.True(_processing.HasDark); // 준비 단계에서 다크 프레임을 받아 둔다

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        IProcessedImage image = _workflow.CurrentImage!;
        Assert.Equal(ImageSize, image.Width);
        Assert.Equal(ImageSize, image.Height);
        Assert.Equal(["offset", "denoise", "enhance"], image.StageTimes.Select(t => t.Name));
        Assert.Equal((110, 10), _simulator.Technique);

        // 처리된 영상을 8비트로 그리면 팬텀의 밝은 곳(공기)이 어두운 곳(척추)보다 밝다.
        var pixels = new byte[ImageSize * ImageSize];
        WindowSetting window = image.AutoWindow();
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            Assert.True(image.RenderTo(pin.AddrOfPinnedObject(), ImageSize, window));
        }
        finally
        {
            pin.Free();
        }
        // 게인 보정은 M2에서 꺼져 있어 가장자리가 어두워지지만, 공기와 척추의 대비는 남는다.
        int corner = pixels[0];
        int center = pixels[(ImageSize / 2) * ImageSize + ImageSize / 2];
        Assert.True(corner > center + 50, $"모서리(공기) {corner}, 가운데(척추) {center}");
    }

    [Fact]
    public async Task Retake_produces_a_second_image()
    {
        await ToReadyAsync();
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        IProcessedImage first = _workflow.CurrentImage!;

        Assert.True(_workflow.Retake());
        await _workflow.ExposeAsync(90, 20);

        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        Assert.NotSame(first, _workflow.CurrentImage);
        Assert.Equal((90, 20), _simulator.Technique);
    }

    [Fact]
    public async Task Injected_interlock_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.InjectInterlockOnNextExposure();

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("인터록", _workflow.FaultReason);
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Injected_image_drop_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.InjectImageDropOnNextTransfer();

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("영상 전송이 중간에 끊겼습니다", _workflow.FaultReason);
        Assert.Null(_workflow.CurrentImage);
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Injected_slow_response_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.StallResponses(TimeSpan.FromSeconds(1.5)); // 응답 시간 초과(250 ms × 2회)보다 길다

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("응답하지 않습니다", _workflow.FaultReason);

        await Task.Delay(TimeSpan.FromSeconds(1.8)); // 지연이 끝나기를 기다린다
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Simulator_shutdown_is_detected_as_a_fault()
    {
        await ToReadyAsync();

        await _simulator.DisposeAsync();

        await WaitForStateAsync(WorkflowState.Fault);
        Assert.Contains("끊겼습니다", _workflow.FaultReason);

        // 장비가 없으면 확인해도 Fault에 머문다.
        await _workflow.AcknowledgeFaultAsync();
        Assert.Equal(WorkflowState.Fault, _workflow.State);
    }

    /// <summary>오류를 확인해 Idle로 돌아온 뒤, 처음부터 다시 촬영이 되는지 본다.</summary>
    private async Task RecoverAndShootAsync()
    {
        await _workflow.AcknowledgeFaultAsync();
        Assert.True(_workflow.State == WorkflowState.Idle, Dump());
        Assert.Null(_workflow.CurrentStudy);

        Assert.True(_workflow.SelectStudy(Study));
        await _workflow.PrepareAsync();
        Assert.True(_workflow.State == WorkflowState.Ready, Dump());
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        Assert.NotNull(_workflow.CurrentImage);
    }
}
