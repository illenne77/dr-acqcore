using AcqCore.Devices;

namespace AcqCore.App.Services;

/// <summary>워크리스트의 검사 한 건. M2에서는 앱 안의 견본 목록이고, 이름은 모두 지어낸 것이다.</summary>
public sealed record StudyItem(string AccessionNumber, string PatientId, string PatientName, string BodyPart,
    string ViewPosition, double Kilovolts, double MilliampereSeconds);

public readonly record struct WindowSetting(double Center, double Width);

public sealed record StageTime(string Name, double Milliseconds);

/// <summary>엔진이 처리한 16비트 영상. 앱은 네이티브 타입을 모르고 이 인터페이스만 쓴다.</summary>
public interface IProcessedImage : IDisposable
{
    int Width { get; }
    int Height { get; }
    IReadOnlyList<StageTime> StageTimes { get; }
    WindowSetting AutoWindow();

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
    /// <summary>오프셋 보정에 쓸 다크 프레임을 등록한다. null이면 지운다.</summary>
    void SetDark(RawFrame? dark);
    Task<IProcessedImage> ProcessAsync(RawFrame raw, CancellationToken cancellationToken = default);
}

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

/// <summary>워크리스트 조회. M3에서 DICOM 워크리스트(C-FIND)로 바꾼다.</summary>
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
