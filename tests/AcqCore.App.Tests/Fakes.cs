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

    /// <summary>다크 프레임의 화소 값.</summary>
    public ushort DarkLevel { get; set; } = 100;
    /// <summary>노출 영상의 화소 값.</summary>
    public ushort ImageLevel { get; set; } = 1000;

    public Task<RawFrame> AcquireDarkAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("AcquireDark");
        return Task.FromResult(new RawFrame(4, 4, Enumerable.Repeat(DarkLevel, 16).ToArray(), 1, FrameKind.Dark));
    }

    public void SendImage(uint frameNumber = 2) =>
        ImageReceived?.Invoke(this, new RawFrame(4, 4, Enumerable.Repeat(ImageLevel, 16).ToArray(), frameNumber, FrameKind.Exposure));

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

internal sealed class FakeProcessedImage(int width, int height, ProcessingOptions options) : IProcessedImage
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public ProcessingOptions Options { get; } = options;
    public bool IsDisposed { get; private set; }
    public IReadOnlyList<StageTime> StageTimes { get; } =
        options == ProcessingOptions.None ? [] : [new("denoise", 12), new("enhance", 5)];
    public WindowSetting AutoWindow() => new(2000, 4000);
    public ushort[] CopyPixels() => Enumerable.Repeat((ushort)1000, Width * Height).ToArray();
    public float[] ToAiInput(int size, double low, double high, bool invert)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new float[size * size];
    }
    public bool RenderTo(IntPtr buffer, int stride, WindowSetting window) => !IsDisposed;

    /// <summary>처리 결과에서 지금까지 겹쳐 적용된 방향.</summary>
    public ImageOrientation Orientation { get; private init; }

    public IProcessedImage Reorient(ImageOrientation orientation)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        bool swaps = orientation.QuarterTurnsCw % 2 == 1;
        return new FakeProcessedImage(swaps ? Height : Width, swaps ? Width : Height, Options)
        {
            Orientation = Orientation.Then(orientation),
        };
    }

    /// <summary>이 영상이 표시를 새긴 사본이면 그 표시와 글자 값.</summary>
    public IReadOnlyList<ImageMarker> BurnedMarkers { get; private init; } = [];
    public ushort BurnedValue { get; private init; }

    public IProcessedImage WithMarkers(IReadOnlyList<ImageMarker> markers, ushort value)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new FakeProcessedImage(Width, Height, Options)
        {
            Orientation = Orientation,
            BurnedMarkers = markers.ToArray(),
            BurnedValue = value,
        };
    }

    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeProcessing : IImageProcessingService
{
    public RawFrame? Dark { get; private set; }
    public RawFrame? Flat { get; private set; }
    public byte[]? DefectMap { get; private set; }
    public bool HasDark => Dark is not null;
    public CalibrationStatus Calibration => new(Dark is not null, Flat is not null, DefectMap is not null);
    public Exception? ProcessError { get; set; }
    public List<FakeProcessedImage> Produced { get; } = [];
    public List<string> Files { get; } = [];

    public MarkerShapeInfo GetMarkerShape(MarkerKind kind) =>
        new([(0, 0), (0, 1), (0.6, 1)], 0.6, 0.14, 0.26);

    public void SetDark(RawFrame dark) => Dark = dark;
    public void SetFlat(RawFrame flat) => Flat = flat;
    public void SetDefectMap(byte[] map, int width, int height) => DefectMap = map;

    public void ClearCalibration()
    {
        Dark = null;
        Flat = null;
        DefectMap = null;
    }

    public void SaveCalibration(string path) => Files.Add("save:" + path);

    public void LoadCalibration(string path)
    {
        Files.Add("load:" + path);
        Dark = new RawFrame(4, 4, new ushort[16], 0, FrameKind.Dark);
        Flat = new RawFrame(4, 4, new ushort[16], 0, FrameKind.Exposure);
        DefectMap = new byte[16];
    }

    public Task<IProcessedImage> ProcessAsync(RawFrame raw, ProcessingOptions options, CancellationToken cancellationToken = default)
    {
        if (ProcessError is not null)
        {
            return Task.FromException<IProcessedImage>(ProcessError);
        }
        var image = new FakeProcessedImage(raw.Width, raw.Height, options);
        Produced.Add(image);
        return Task.FromResult<IProcessedImage>(image);
    }
}

internal sealed class FakeDicom : IDicomService
{
    private readonly List<string> _pending = [];

    /// <summary>null이면 워크리스트 서버가 없는 것처럼 실패한다.</summary>
    public IReadOnlyList<StudyItem>? Worklist { get; set; }
    public Exception? SaveError { get; set; }
    /// <summary>false면 전송에 실패해 대기열에 남는다.</summary>
    public bool ServerAccepts { get; set; } = true;
    public List<DxSaveRequest> Saved { get; } = [];
    public List<string> Sent { get; } = [];
    public int PendingCount => _pending.Count;

    public Task<IReadOnlyList<StudyItem>> QueryWorklistAsync(CancellationToken cancellationToken = default) =>
        Worklist is null
            ? Task.FromException<IReadOnlyList<StudyItem>>(new DicomUnavailableException("워크리스트 조회 실패"))
            : Task.FromResult(Worklist);

    public Task<string> SaveAsync(DxSaveRequest request)
    {
        if (SaveError is not null)
        {
            return Task.FromException<string>(SaveError);
        }
        Saved.Add(request);
        return Task.FromResult($"file{Saved.Count}.dcm");
    }

    public Task<bool> SendAsync(string path)
    {
        if (ServerAccepts)
        {
            Sent.Add(path);
            return Task.FromResult(true);
        }
        _pending.Add(path);
        return Task.FromResult(false);
    }

    public Task<int> RetryPendingAsync()
    {
        if (!ServerAccepts)
        {
            return Task.FromResult(0);
        }
        int count = _pending.Count;
        Sent.AddRange(_pending);
        _pending.Clear();
        return Task.FromResult(count);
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
        Workflow = new AcquisitionWorkflow(Detector, Generator, Processing, Dicom, Log, Settings);
        Generator.AfterExposure = () => Detector.SendImage();
    }

    public FakeDetector Detector { get; } = new();
    public FakeGenerator Generator { get; } = new();
    public FakeProcessing Processing { get; } = new();
    public FakeDicom Dicom { get; } = new();
    public FakeAi Ai { get; } = new();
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

/// <summary>AI 미리보기 대역. 정해 둔 점수를 돌려주거나 실패한다.</summary>
internal sealed class FakeAi : IAiPreviewService
{
    public bool IsAvailable { get; set; } = true;
    public string UnavailableReason => IsAvailable ? "" : "모델 파일이 없습니다.";
    public Exception? Error { get; set; }
    /// <summary>끝나기 전에 기다릴 관문. 늦은 추론을 흉내 낸다.</summary>
    public TaskCompletionSource? Gate { get; set; }
    public int Calls { get; private set; }
    /// <summary>false면 활성 지도 없는 예전 모델 파일을 흉내 낸다.</summary>
    public bool WithCams { get; set; } = true;

    public async Task<AcqCore.Ai.AiResult> AnalyzeAsync(IProcessedImage image, CancellationToken cancellationToken)
    {
        Calls++;
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }
        if (Error is not null)
        {
            throw Error;
        }
        image.ToAiInput(4, 0, 1, true); // 버려진 영상이면 여기서 ObjectDisposedException
        return new AcqCore.Ai.AiResult("TEST MODEL", "CPU",
            [new("Cardiomegaly", 0.41f), new("Infiltration", 0.57f), new("Mass", 0.17f)], 12.3)
        {
            Cams = WithCams
                ? new Dictionary<string, AcqCore.Ai.AiCam>
                {
                    ["Cardiomegaly"] = new(2, 2, [0f, 0f, 0f, 4f]),
                    ["Infiltration"] = new(2, 2, [-1f, 1f, 0f, 3f]),
                    ["Mass"] = new(2, 2, [-5f, -1f, -2f, -0.5f]), // 소견 쪽 근거가 없는 지도
                }
                : new Dictionary<string, AcqCore.Ai.AiCam>(),
        };
    }
}
