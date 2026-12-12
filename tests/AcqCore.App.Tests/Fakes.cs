using AcqCore.App.Services;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Devices.Protocol;

namespace AcqCore.App.Tests;

internal sealed class FakeDetector : IDetectorService
{
    public string Name => "디텍터";
    public bool IsConnected { get; private set; }
    public bool FailConnect { get; set; }
    public Exception? PrepareError { get; set; }
    public Exception? ArmError { get; set; }
    public List<string> Calls { get; } = [];

    public event EventHandler<DeviceFaultEventArgs>? Faulted;
    public event EventHandler<RawFrame>? ImageReceived;

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Connect");
        if (FailConnect)
        {
            throw new DeviceException(Name, DeviceFaultKind.ConnectFailed, "디텍터에 연결하지 못했습니다.");
        }
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        Calls.Add("Disconnect");
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Prepare");
        return PrepareError is null ? Task.CompletedTask : Task.FromException(PrepareError);
    }

    public Task ArmAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Arm");
        return ArmError is null ? Task.CompletedTask : Task.FromException(ArmError);
    }

    public Task<RawFrame> AcquireDarkAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("AcquireDark");
        return Task.FromResult(new RawFrame(4, 4, new ushort[16], 1, FrameKind.Dark));
    }

    public void SendImage(uint frameNumber = 2) =>
        ImageReceived?.Invoke(this, new RawFrame(4, 4, new ushort[16], frameNumber, FrameKind.Exposure));

    public void RaiseFault(DeviceFaultKind kind, string message) =>
        Faulted?.Invoke(this, new DeviceFaultEventArgs(Name, kind, message));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeGenerator : IGeneratorService
{
    public string Name => "제너레이터";
    public bool IsConnected { get; private set; }
    public Exception? ExposeError { get; set; }
    /// <summary>노출이 끝난 뒤 할 일. 보통 디텍터가 영상을 보내게 한다.</summary>
    public Action? AfterExposure { get; set; }
    /// <summary>값이 있으면 ExposeAsync가 이 작업이 끝날 때까지 기다린다.</summary>
    public TaskCompletionSource? ExposureGate { get; set; }
    public List<string> Calls { get; } = [];
    public (double Kilovolts, double MilliampereSeconds) Technique { get; private set; }

    public event EventHandler<DeviceFaultEventArgs>? Faulted;
    public event EventHandler? ExposureStarted;
    public event EventHandler? ExposureEnded;

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Connect");
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        Calls.Add("Disconnect");
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task SetTechniqueAsync(double kilovolts, double milliampereSeconds, CancellationToken cancellationToken = default)
    {
        Calls.Add("SetTechnique");
        Technique = (kilovolts, milliampereSeconds);
        return Task.CompletedTask;
    }

    public Task PrepAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Prep");
        return Task.CompletedTask;
    }

    public async Task ExposeAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Expose");
        if (ExposeError is not null)
        {
            throw ExposeError;
        }
        ExposureStarted?.Invoke(this, EventArgs.Empty);
        if (ExposureGate is not null)
        {
            await ExposureGate.Task;
        }
        ExposureEnded?.Invoke(this, EventArgs.Empty);
        AfterExposure?.Invoke();
    }

    public void RaiseFault(DeviceFaultKind kind, string message) =>
        Faulted?.Invoke(this, new DeviceFaultEventArgs(Name, kind, message));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeProcessedImage(int width, int height) : IProcessedImage
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public bool IsDisposed { get; private set; }
    public IReadOnlyList<StageTime> StageTimes { get; } = [new("denoise", 12), new("enhance", 5)];
    public WindowSetting AutoWindow() => new(2000, 4000);
    public bool RenderTo(IntPtr buffer, int stride, WindowSetting window) => !IsDisposed;
    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeProcessing : IImageProcessingService
{
    public bool HasDark { get; private set; }
    public Exception? ProcessError { get; set; }
    public List<FakeProcessedImage> Produced { get; } = [];

    public void SetDark(RawFrame? dark) => HasDark = dark is not null;

    public Task<IProcessedImage> ProcessAsync(RawFrame raw, CancellationToken cancellationToken = default)
    {
        if (ProcessError is not null)
        {
            return Task.FromException<IProcessedImage>(ProcessError);
        }
        var image = new FakeProcessedImage(raw.Width, raw.Height);
        Produced.Add(image);
        return Task.FromResult<IProcessedImage>(image);
    }
}

/// <summary>Post한 일을 그 자리에서 바로 실행한다.</summary>
internal sealed class ImmediateDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

/// <summary>모의 서비스로 꾸린 워크플로우 한 벌.</summary>
internal sealed class Rig
{
    public static readonly StudyItem Study = new("ACC-TEST", "ID-1", "TEST^ONE", "CHEST", "PA", 100, 5);

    public Rig()
    {
        Settings = new DeviceSettings { ImageTimeout = TimeSpan.FromMilliseconds(300) };
        Workflow = new AcquisitionWorkflow(Detector, Generator, Processing, Log, Settings);
        Generator.AfterExposure = () => Detector.SendImage();
    }

    public FakeDetector Detector { get; } = new();
    public FakeGenerator Generator { get; } = new();
    public FakeProcessing Processing { get; } = new();
    public EventLog Log { get; } = new();
    public DeviceSettings Settings { get; }
    public AcquisitionWorkflow Workflow { get; }

    /// <summary>연결하고 검사를 골라 Ready까지 간다.</summary>
    public async Task ToReadyAsync()
    {
        await Workflow.ConnectAsync();
        Assert.True(Workflow.SelectStudy(Study));
        await Workflow.PrepareAsync();
        Assert.Equal(WorkflowState.Ready, Workflow.State);
    }

    public async Task ToReviewAsync()
    {
        await ToReadyAsync();
        await Workflow.ExposeAsync(100, 5);
        Assert.Equal(WorkflowState.Review, Workflow.State);
    }
}
