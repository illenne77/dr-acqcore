using AcqCore.Devices;

namespace AcqCore.App.Services;

/// <summary>워크리스트의 검사 한 건. DICOM 워크리스트에서 오거나, 서버가 없으면 앱 안의 견본 목록에서 온다.</summary>
public sealed record StudyItem(string AccessionNumber, string PatientId, string PatientName, string BodyPart,
    string ViewPosition, double Kilovolts, double MilliampereSeconds,
    string StudyInstanceUid = "", string PatientBirthDate = "", string PatientSex = "");

/// <summary>표시 창. Invert면 흑백을 뒤집어(뼈가 밝게) 보인다.</summary>
public readonly record struct WindowSetting(double Center, double Width, bool Invert = false);

/// <summary>켜고 끌 수 있는 처리 단계. 보정 데이터가 없는 보정 단계는 켜져 있어도 건너뛴다.</summary>
public sealed record ProcessingOptions(bool Offset = true, bool Gain = true, bool Defect = true,
    bool Denoise = true, bool Enhance = true)
{
    public static ProcessingOptions None { get; } = new(false, false, false, false, false);
}

public sealed record CalibrationStatus(bool HasDark, bool HasFlat, bool HasDefectMap);

public sealed record StageTime(string Name, double Milliseconds);

/// <summary>엔진이 처리한 16비트 영상. 앱은 네이티브 타입을 모르고 이 인터페이스만 쓴다.</summary>
public interface IProcessedImage : IDisposable
{
    int Width { get; }
    int Height { get; }
    IReadOnlyList<StageTime> StageTimes { get; }
    WindowSetting AutoWindow();
    /// <summary>16비트 화소의 사본(행 순서). DICOM 저장에 쓴다.</summary>
    ushort[] CopyPixels();

    /// <summary>
    /// AI 모델 입력을 만든다: 가운데 정사각형 → [low, high]를 [-1024, 1024]로 → size × size(행 순서).
    /// 아무 스레드에서나 불러도 된다. 이미 Dispose됐으면 ObjectDisposedException.
    /// </summary>
    float[] ToAiInput(int size, double low, double high, bool invert);
    /// <summary>
    /// W/L을 적용한 8비트(Gray8) 영상을 buffer에 바로 쓴다. 아무 스레드에서나 불러도 된다.
    /// 이미 Dispose됐으면 아무것도 쓰지 않고 false를 돌려준다.
    /// </summary>
    bool RenderTo(IntPtr buffer, int stride, WindowSetting window);
}

/// <summary>브리지를 감싼 서비스. 엔진 호출은 작업 스레드에서 한다.</summary>
public interface IImageProcessingService
{
    bool HasDark { get; }
    CalibrationStatus Calibration { get; }
    /// <summary>오프셋 보정에 쓸 다크 프레임을 등록한다.</summary>
    void SetDark(RawFrame dark);
    /// <summary>게인 보정에 쓸 플랫 프레임을 등록한다.</summary>
    void SetFlat(RawFrame flat);
    /// <summary>불량 화소 지도를 등록한다. 0이 아닌 화소가 불량이다.</summary>
    void SetDefectMap(byte[] map, int width, int height);
    void ClearCalibration();
    void SaveCalibration(string path);
    void LoadCalibration(string path);
    Task<IProcessedImage> ProcessAsync(RawFrame raw, ProcessingOptions options, CancellationToken cancellationToken = default);
}

/// <summary>DICOM 워크리스트 조회, DX 저장, PACS 전송. 전송에 실패한 파일은 대기열에 남는다.</summary>
public interface IDicomService
{
    /// <summary>서버에서 검사 목록을 받는다. 실패하면 <see cref="DicomUnavailableException"/>.</summary>
    Task<IReadOnlyList<StudyItem>> QueryWorklistAsync(CancellationToken cancellationToken = default);
    /// <summary>DX 파일로 저장하고 경로를 돌려준다.</summary>
    Task<string> SaveAsync(DxSaveRequest request);
    /// <summary>파일을 보낸다. 실패하면 대기열에 넣고 false를 돌려준다.</summary>
    Task<bool> SendAsync(string path);
    /// <summary>대기열의 파일을 다시 보낸다. 보낸 건수를 돌려준다.</summary>
    Task<int> RetryPendingAsync();
    int PendingCount { get; }
}

public sealed record DxSaveRequest(StudyItem Study, IProcessedImage Image, WindowSetting Window,
    double Kilovolts, double MilliampereSeconds);

public sealed class DicomUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record EventLogEntry(DateTime Time, string Category, string Message)
{
    public override string ToString() => $"{Time:HH:mm:ss.fff}  [{Category}] {Message}";
}

public interface IEventLog
{
    void Write(string category, string message);
    IReadOnlyList<EventLogEntry> Entries { get; }
    /// <summary>기록한 스레드에서 올라온다.</summary>
    event Action<EventLogEntry>? EntryAdded;
}

public sealed class EventLog : IEventLog
{
    private readonly List<EventLogEntry> _entries = [];

    public event Action<EventLogEntry>? EntryAdded;

    public IReadOnlyList<EventLogEntry> Entries
    {
        get { lock (_entries) { return _entries.ToArray(); } }
    }

    public void Write(string category, string message)
    {
        var entry = new EventLogEntry(DateTime.Now, category, message);
        lock (_entries)
        {
            _entries.Add(entry);
        }
        EntryAdded?.Invoke(entry);
    }
}

/// <summary>뷰모델이 다른 스레드의 이벤트를 UI 스레드로 옮길 때 쓴다.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>내장 견본 목록. DICOM 워크리스트 서버가 없을 때 쓴다. 이름은 모두 지어낸 것이다.</summary>
public interface IWorklistSource
{
    IReadOnlyList<StudyItem> GetStudies();
}

public sealed class SampleWorklistSource : IWorklistSource
{
    public IReadOnlyList<StudyItem> GetStudies() =>
    [
        new("ACC-0001", "DEMO-001", "DEMO^ALPHA", "CHEST", "PA", 110, 4),
        new("ACC-0002", "DEMO-002", "DEMO^BRAVO", "CHEST", "AP", 90, 6.3),
        new("ACC-0003", "DEMO-003", "DEMO^CHARLIE", "CHEST", "LAT", 120, 12.5),
    ];
}
