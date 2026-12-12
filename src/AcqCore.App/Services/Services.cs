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

/// <summary>
/// 영상을 놓는 방향. 90도 회전과 뒤집기를 몇 번 겹쳐도 여덟 가지 중 하나다.
/// 뜻: 먼저 좌우로 뒤집고(FlipHorizontal), 그다음 시계 방향으로 90도씩 QuarterTurnsCw번(0..3) 돌린다. 엔진의 Orientation과 같다.
/// </summary>
public readonly record struct ImageOrientation(int QuarterTurnsCw, bool FlipHorizontal)
{
    public static readonly ImageOrientation Identity = new(0, false);
    public static readonly ImageOrientation RotateCw = new(1, false);
    public static readonly ImageOrientation RotateCcw = new(3, false);
    public static readonly ImageOrientation MirrorHorizontal = new(0, true);
    /// <summary>상하 뒤집기는 좌우로 뒤집고 180도 돌린 것과 같다.</summary>
    public static readonly ImageOrientation MirrorVertical = new(2, true);

    public bool IsIdentity => QuarterTurnsCw == 0 && !FlipHorizontal;

    /// <summary>이 방향으로 놓은 영상에 next를 이어서 적용한 것과 같은 한 번의 방향.</summary>
    public ImageOrientation Then(ImageOrientation next)
    {
        // 좌우 뒤집기 F와 회전 R 사이에는 F·R^q = R^(-q)·F 가 성립한다.
        int turns = next.FlipHorizontal ? next.QuarterTurnsCw - QuarterTurnsCw : next.QuarterTurnsCw + QuarterTurnsCw;
        return new ImageOrientation(((turns % 4) + 4) % 4, FlipHorizontal ^ next.FlipHorizontal);
    }

    public override string ToString() => (QuarterTurnsCw, FlipHorizontal) switch
    {
        (0, false) => "원래 방향",
        (_, false) => $"시계 방향 {QuarterTurnsCw * 90}도",
        (0, true) => "좌우 뒤집음",
        _ => $"좌우 뒤집고 시계 방향 {QuarterTurnsCw * 90}도",
    };
}

public enum MarkerKind
{
    Left,
    Right,
}

/// <summary>
/// 영상 위의 좌우 표시 글자 하나. 좌표는 화소 격자의 연속 좌표(화소 (i, j)는 [i, i+1) × [j, j+1))이고 글자 상자의 중심이다.
/// </summary>
public readonly record struct ImageMarker(MarkerKind Kind, double X, double Y)
{
    public char Letter => Kind == MarkerKind.Left ? 'L' : 'R';

    /// <summary>
    /// 가로 width, 세로 height인 영상을 orientation대로 돌렸을 때 이 표시가 가는 자리.
    /// 표시는 몸의 같은 곳을 따라가고, 글자 자체는 돌거나 뒤집히지 않는다.
    /// </summary>
    public ImageMarker Reoriented(ImageOrientation orientation, int width, int height)
    {
        double x = X;
        double y = Y;
        double w = width;
        double h = height;
        if (orientation.FlipHorizontal)
        {
            x = w - x;
        }
        for (int i = 0; i < orientation.QuarterTurnsCw; i++)
        {
            // 시계 방향 90도: 왼쪽 아래 구석이 왼쪽 위로 간다.
            (x, y) = (h - y, x);
            (w, h) = (h, w);
        }
        return this with { X = x, Y = y };
    }
}

/// <summary>표시 글자의 크기 규칙. 화면에 그릴 때와 파일에 새길 때 같은 값을 쓴다.</summary>
public static class MarkerRules
{
    /// <summary>글자 높이(화소): 영상 짧은 변의 6%, 최소 8.</summary>
    public static double HeightFor(int imageWidth, int imageHeight) =>
        Math.Max(8, 0.06 * Math.Min(imageWidth, imageHeight));
}

/// <summary>
/// 표시 글자의 모양(엔진이 파일에 새기는 것과 같다). Outline은 한 줄로 잇는 꺾은선의 꼭짓점이고,
/// 좌표는 글자 상자 기준(세로 0..1, 가로 0..Aspect)이다. 굵기는 글자 높이에 대한 비율이다.
/// </summary>
public sealed record MarkerShapeInfo(IReadOnlyList<(double X, double Y)> Outline, double Aspect, double StrokeRatio, double OutlineRatio);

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

    /// <summary>
    /// 방향을 바꾼 새 영상을 만든다. 이 영상은 그대로 남고, 단계 시간은 새 영상에 그대로 옮겨 간다.
    /// 이미 Dispose됐으면 ObjectDisposedException.
    /// </summary>
    IProcessedImage Reorient(ImageOrientation orientation);

    /// <summary>
    /// 표시 글자를 새긴 사본을 만든다. 이 영상은 그대로 남는다. 글자는 value로, 테두리는 그 반대 값으로 그린다.
    /// 글자 높이는 <see cref="MarkerRules.HeightFor"/>를 따른다. 이미 Dispose됐으면 ObjectDisposedException.
    /// </summary>
    IProcessedImage WithMarkers(IReadOnlyList<ImageMarker> markers, ushort value);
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
    /// <summary>표시 글자의 모양. 화면에서 파일에 새길 것과 같은 모양을 그릴 때 쓴다.</summary>
    MarkerShapeInfo GetMarkerShape(MarkerKind kind);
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

/// <param name="Orientation">영상이 디텍터에서 온 방향에서 얼마나 돌았는지. 화소는 이미 돌아가 있고, 방향 속성을 맞추는 데 쓴다.</param>
public sealed record DxSaveRequest(StudyItem Study, IProcessedImage Image, WindowSetting Window,
    double Kilovolts, double MilliampereSeconds, ImageOrientation Orientation = default);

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
