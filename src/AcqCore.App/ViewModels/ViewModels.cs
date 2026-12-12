using System.Collections.ObjectModel;
using AcqCore.App.Services;
using AcqCore.App.Workflow;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AcqCore.App.ViewModels;

/// <summary>워크리스트: 검사 목록 조회와 선택. DICOM 워크리스트 서버가 없으면 내장 견본 목록을 쓴다.</summary>
public sealed class WorklistViewModel : ObservableObject
{
    private readonly AcquisitionWorkflow _workflow;
    private readonly IWorklistSource _samples;
    private readonly IDicomService _dicom;
    private readonly IEventLog _log;
    private StudyItem? _selectedItem;
    private string _sourceText = "견본";

    public WorklistViewModel(AcquisitionWorkflow workflow, IWorklistSource samples, IDicomService dicom, IEventLog log)
    {
        _workflow = workflow;
        _samples = samples;
        _dicom = dicom;
        _log = log;
        Items = new ObservableCollection<StudyItem>(samples.GetStudies());
        SelectCommand = new RelayCommand(
            () => _workflow.SelectStudy(SelectedItem!),
            () => SelectedItem is not null && _workflow.Machine.CanFire(WorkflowTrigger.SelectStudy));
        CancelCommand = new RelayCommand(
            () => _workflow.CancelStudy(),
            () => _workflow.Machine.CanFire(WorkflowTrigger.CancelStudy));
        QueryCommand = new AsyncRelayCommand(QueryAsync);
    }

    public ObservableCollection<StudyItem> Items { get; }

    /// <summary>목록이 어디서 왔는지: "DICOM 워크리스트" 또는 "견본".</summary>
    public string SourceText
    {
        get => _sourceText;
        private set => SetProperty(ref _sourceText, value);
    }

    public StudyItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                SelectCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public StudyItem? CurrentStudy => _workflow.CurrentStudy;

    public RelayCommand SelectCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand QueryCommand { get; }

    private async Task QueryAsync()
    {
        IReadOnlyList<StudyItem> studies;
        try
        {
            studies = await _dicom.QueryWorklistAsync();
            SourceText = "DICOM 워크리스트";
            _log.Write("DICOM", $"워크리스트 {studies.Count}건 받음");
        }
        catch (DicomUnavailableException e)
        {
            studies = _samples.GetStudies();
            SourceText = "견본";
            _log.Write("DICOM", $"{e.Message} 내장 견본 목록을 씁니다.");
        }
        Items.Clear();
        foreach (StudyItem study in studies)
        {
            Items.Add(study);
        }
        SelectedItem = null;
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(CurrentStudy));
        SelectCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>촬영: kV·mAs 설정, 준비·노출·재촬영 명령, 처리된 영상.</summary>
public sealed class AcquisitionViewModel : ObservableObject
{
    private readonly AcquisitionWorkflow _workflow;
    private double _kilovolts = 110;
    private double _milliampereSeconds = 4;
    private StudyItem? _techniqueFor;

    public AcquisitionViewModel(AcquisitionWorkflow workflow)
    {
        _workflow = workflow;
        PrepareCommand = new AsyncRelayCommand(
            () => _workflow.PrepareAsync(),
            // 장비에 연결된 뒤에만 준비할 수 있다.
            () => _workflow.State == WorkflowState.PatientSelected
                  && _workflow.IsDetectorConnected && _workflow.IsGeneratorConnected);
        ExposeCommand = new AsyncRelayCommand(
            () => _workflow.ExposeAsync(Kilovolts, MilliampereSeconds),
            () => _workflow.State == WorkflowState.Ready && IsTechniqueValid);
        RetakeCommand = new RelayCommand(
            () => _workflow.Retake(),
            () => _workflow.Machine.CanFire(WorkflowTrigger.Retake));
    }

    public double Kilovolts
    {
        get => _kilovolts;
        set
        {
            if (SetProperty(ref _kilovolts, value))
            {
                ExposeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public double MilliampereSeconds
    {
        get => _milliampereSeconds;
        set
        {
            if (SetProperty(ref _milliampereSeconds, value))
            {
                ExposeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>가상 제너레이터가 받는 범위와 같다.</summary>
    public bool IsTechniqueValid => Kilovolts is >= 40 and <= 150 && MilliampereSeconds is >= 0.1 and <= 500;

    public IProcessedImage? CurrentImage => _workflow.CurrentImage;

    public string StageTimesText => CurrentImage is { } image
        ? string.Join("   ", image.StageTimes.Select(t => $"{t.Name} {t.Milliseconds:0} ms"))
        : "";

    public AsyncRelayCommand PrepareCommand { get; }
    public AsyncRelayCommand ExposeCommand { get; }
    public RelayCommand RetakeCommand { get; }

    internal void Refresh()
    {
        // 검사를 새로 고르면 그 검사의 프로토콜 값을 촬영 조건으로 가져온다.
        StudyItem? study = _workflow.CurrentStudy;
        if (study is not null && !ReferenceEquals(study, _techniqueFor))
        {
            Kilovolts = study.Kilovolts;
            MilliampereSeconds = study.MilliampereSeconds;
        }
        _techniqueFor = study;

        OnPropertyChanged(nameof(CurrentImage));
        OnPropertyChanged(nameof(StageTimesText));
        PrepareCommand.NotifyCanExecuteChanged();
        ExposeCommand.NotifyCanExecuteChanged();
        RetakeCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>화면에 그릴 좌우 표시 하나: 자리(영상 화소 좌표), 글자 높이(영상 화소), 모양.</summary>
public sealed record MarkerVisual(MarkerKind Kind, double X, double Y, double Height, MarkerShapeInfo Shape);

/// <summary>검토: W/L, 흑백 반전, 단계별 켜기·끄기, 처리 전 영상 보기, 저장·전송.</summary>
public sealed class ReviewViewModel : ObservableObject
{
    private readonly AcquisitionWorkflow _workflow;
    private bool _offset = true;
    private bool _gain = true;
    private bool _defect = true;
    private bool _denoise = true;
    private bool _enhance = true;
    private bool _showRaw;
    private bool _invert = true;
    private double _windowCenter = 32768;
    private double _windowWidth = 65535;
    private IProcessedImage? _windowFor;
    private WorkflowState _lastState;
    private int _viewResetToken;
    private MarkerKind? _pendingMarker;
    private readonly Dictionary<MarkerKind, MarkerShapeInfo> _markerShapes = [];

    public ReviewViewModel(AcquisitionWorkflow workflow)
    {
        _workflow = workflow;
        AutoWindowCommand = new RelayCommand(ApplyAutoWindow, () => CurrentImage is not null);
        FitViewCommand = new RelayCommand(() => ViewResetToken++, () => CurrentImage is not null);
        _lastState = workflow.State;
        RotateLeftCommand = new AsyncRelayCommand(() => ReorientAsync(ImageOrientation.RotateCcw, fit: true), CanReorient);
        RotateRightCommand = new AsyncRelayCommand(() => ReorientAsync(ImageOrientation.RotateCw, fit: true), CanReorient);
        FlipHorizontalCommand = new AsyncRelayCommand(() => ReorientAsync(ImageOrientation.MirrorHorizontal, fit: false), CanReorient);
        FlipVerticalCommand = new AsyncRelayCommand(() => ReorientAsync(ImageOrientation.MirrorVertical, fit: false), CanReorient);
        PlaceLeftMarkerCommand = new RelayCommand(() => TogglePending(MarkerKind.Left), CanReorient);
        PlaceRightMarkerCommand = new RelayCommand(() => TogglePending(MarkerKind.Right), CanReorient);
        ClearMarkersCommand = new RelayCommand(
            () =>
            {
                PendingMarker = null;
                _workflow.ClearMarkers();
            },
            () => _workflow.Markers.Count > 0 || PendingMarker is not null);
        SetMarkerCommand = new RelayCommand<ImageMarker>(marker =>
        {
            if (_workflow.SetMarker(marker))
            {
                PendingMarker = null;
            }
        });        SendCommand = new AsyncRelayCommand(
            () => _workflow.SendAsync(Window),
            () => _workflow.State == WorkflowState.Review && !ShowRaw);
        NextStudyCommand = new RelayCommand(
            () => _workflow.NextStudy(),
            () => _workflow.Machine.CanFire(WorkflowTrigger.NextStudy));
        RetrySendCommand = new AsyncRelayCommand(
            () => _workflow.RetryPendingAsync(),
            () => _workflow.PendingSendCount > 0);
    }

    public bool OffsetEnabled { get => _offset; set => SetStage(ref _offset, value); }
    public bool GainEnabled { get => _gain; set => SetStage(ref _gain, value); }
    public bool DefectEnabled { get => _defect; set => SetStage(ref _defect, value); }
    public bool DenoiseEnabled { get => _denoise; set => SetStage(ref _denoise, value); }
    public bool EnhanceEnabled { get => _enhance; set => SetStage(ref _enhance, value); }

    /// <summary>켜면 단계 설정과 상관없이 처리 전 원시 영상을 보인다. 저장·전송은 막힌다.</summary>
    public bool ShowRaw
    {
        get => _showRaw;
        set
        {
            if (SetStage(ref _showRaw, value))
            {
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public double WindowCenter
    {
        get => _windowCenter;
        set
        {
            if (SetProperty(ref _windowCenter, Math.Clamp(value, 0, 65535)))
            {
                OnPropertyChanged(nameof(Window));
            }
        }
    }

    public double WindowWidth
    {
        get => _windowWidth;
        set
        {
            if (SetProperty(ref _windowWidth, Math.Clamp(value, 1, 65535)))
            {
                OnPropertyChanged(nameof(Window));
            }
        }
    }

    /// <summary>흑백 반전. 켜면 뼈가 밝게(흔한 임상 표시), 끄면 디텍터 신호 그대로(공기가 밝게) 보인다.</summary>
    public bool Invert
    {
        get => _invert;
        set
        {
            if (SetProperty(ref _invert, value))
            {
                OnPropertyChanged(nameof(Window));
            }
        }
    }

    public WindowSetting Window => new(WindowCenter, WindowWidth, Invert);

    /// <summary>
    /// 값이 바뀌면 영상 영역이 줌·팬을 버리고 화면 맞춤으로 돌아간다.
    /// 새로 촬영할 때와 "화면 맞춤" 단추에서 바뀐다. 처리 단계만 바꿔 다시 처리할 때는 보던 자리를 그대로 둔다.
    /// </summary>
    public int ViewResetToken
    {
        get => _viewResetToken;
        private set => SetProperty(ref _viewResetToken, value);
    }

    public IProcessedImage? CurrentImage => _workflow.CurrentImage;

    public string StageTimesText => CurrentImage is { } image
        ? image.StageTimes.Count == 0
            ? "처리 전 영상"
            : string.Join("   ", image.StageTimes.Select(t => $"{t.Name} {t.Milliseconds:0} ms"))
        : "";

    public int PendingCount => _workflow.PendingSendCount;
    public string PendingText => PendingCount > 0 ? $"미전송 {PendingCount}건" : "";

    /// <summary>가장 최근에 시작한 다시 처리. 시험이 끝나기를 기다릴 때 쓴다.</summary>
    internal Task LastReprocess { get; private set; } = Task.CompletedTask;

    public RelayCommand AutoWindowCommand { get; }
    public RelayCommand FitViewCommand { get; }
    public AsyncRelayCommand RotateLeftCommand { get; }
    public AsyncRelayCommand RotateRightCommand { get; }
    public AsyncRelayCommand FlipHorizontalCommand { get; }
    public AsyncRelayCommand FlipVerticalCommand { get; }
    public RelayCommand PlaceLeftMarkerCommand { get; }
    public RelayCommand PlaceRightMarkerCommand { get; }
    public RelayCommand ClearMarkersCommand { get; }
    /// <summary>영상 영역이 부른다: 놓거나 끌어 옮긴 표시의 새 자리.</summary>
    public RelayCommand<ImageMarker> SetMarkerCommand { get; }
    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand NextStudyCommand { get; }
    public AsyncRelayCommand RetrySendCommand { get; }

    /// <summary>지금 영상의 방향을 글로. 원래 방향이면 빈 글자.</summary>
    public string OrientationText => _workflow.Orientation.IsIdentity ? "" : $"방향: {_workflow.Orientation}";

    /// <summary>놓으려고 고른 표시. 값이 있으면 영상을 누른 자리에 그 표시가 놓인다.</summary>
    public MarkerKind? PendingMarker
    {
        get => _pendingMarker;
        set
        {
            if (SetProperty(ref _pendingMarker, value))
            {
                OnPropertyChanged(nameof(MarkerHintText));
                ClearMarkersCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string MarkerHintText => PendingMarker switch
    {
        MarkerKind.Left => "영상에서 L을 놓을 자리를 누르세요.",
        MarkerKind.Right => "영상에서 R을 놓을 자리를 누르세요.",
        _ => _workflow.Markers.Count > 0 ? "표시는 끌어서 옮길 수 있습니다." : "",
    };

    /// <summary>화면에 그릴 표시. 저장할 때 화소에 새기는 것과 자리·크기·모양이 같다.</summary>
    public IReadOnlyList<MarkerVisual> MarkerVisuals
    {
        get
        {
            if (CurrentImage is not { } image)
            {
                return [];
            }
            double height = MarkerRules.HeightFor(image.Width, image.Height);
            return _workflow.Markers.Select(m => new MarkerVisual(m.Kind, m.X, m.Y, height, ShapeOf(m.Kind))).ToArray();
        }
    }

    private MarkerShapeInfo ShapeOf(MarkerKind kind)
    {
        if (!_markerShapes.TryGetValue(kind, out MarkerShapeInfo? shape))
        {
            shape = _workflow.GetMarkerShape(kind);
            _markerShapes[kind] = shape;
        }
        return shape;
    }

    private void TogglePending(MarkerKind kind) => PendingMarker = PendingMarker == kind ? null : kind;

    private bool CanReorient() => _workflow.State == WorkflowState.Review && CurrentImage is not null;

    private async Task ReorientAsync(ImageOrientation step, bool fit)
    {
        await _workflow.ReorientAsync(step);
        if (fit)
        {
            // 가로와 세로가 바뀌므로 보던 자리가 의미를 잃는다.
            ViewResetToken++;
        }
    }

    private bool SetStage(ref bool field, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name))
        {
            return false;
        }
        ProcessingOptions options = _showRaw
            ? ProcessingOptions.None
            : new ProcessingOptions(_offset, _gain, _defect, _denoise, _enhance);
        LastReprocess = _workflow.SetOptionsAsync(options);
        return true;
    }

    private void ApplyAutoWindow()
    {
        if (CurrentImage is not { } image)
        {
            return;
        }
        try
        {
            WindowSetting auto = image.AutoWindow();
            WindowCenter = auto.Center;
            WindowWidth = auto.Width;
        }
        catch (ObjectDisposedException)
        {
            // 그 사이 영상이 버려졌다.
        }
    }

    internal void Refresh()
    {
        WorkflowState state = _workflow.State;
        if (state != _lastState)
        {
            if (state == WorkflowState.Exposing)
            {
                ViewResetToken++;
            }
            _lastState = state;
        }
        IProcessedImage? image = CurrentImage;
        if (!ReferenceEquals(image, _windowFor))
        {
            // 새 영상이 오면 그 영상에 맞는 창으로 시작한다.
            _windowFor = image;
            ApplyAutoWindow();
        }
        OnPropertyChanged(nameof(CurrentImage));
        OnPropertyChanged(nameof(StageTimesText));
        OnPropertyChanged(nameof(OrientationText));
        if (state != WorkflowState.Review)
        {
            PendingMarker = null;
        }
        OnPropertyChanged(nameof(MarkerVisuals));
        OnPropertyChanged(nameof(MarkerHintText));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(PendingText));
        AutoWindowCommand.NotifyCanExecuteChanged();
        FitViewCommand.NotifyCanExecuteChanged();
        RotateLeftCommand.NotifyCanExecuteChanged();
        RotateRightCommand.NotifyCanExecuteChanged();
        FlipHorizontalCommand.NotifyCanExecuteChanged();
        FlipVerticalCommand.NotifyCanExecuteChanged();
        PlaceLeftMarkerCommand.NotifyCanExecuteChanged();
        PlaceRightMarkerCommand.NotifyCanExecuteChanged();
        ClearMarkersCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        NextStudyCommand.NotifyCanExecuteChanged();
        RetrySendCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>보정 마법사: 다크 → 플랫(불량 화소 지도까지) 순서로 받고, 저장하거나 불러온다.</summary>
public sealed class CalibrationViewModel : ObservableObject
{
    private readonly AcquisitionWorkflow _workflow;
    private int _frames = 4;
    private double _kilovolts = 80;
    private double _milliampereSeconds = 10;

    public CalibrationViewModel(AcquisitionWorkflow workflow, string calibrationPath)
    {
        _workflow = workflow;
        CalibrationPath = calibrationPath;
        AcquireDarkCommand = new AsyncRelayCommand(
            () => _workflow.CalibrateDarkAsync(Frames),
            () => CanCalibrate);
        AcquireFlatCommand = new AsyncRelayCommand(
            () => _workflow.CalibrateFlatAsync(Frames, Kilovolts, MilliampereSeconds),
            () => CanCalibrate && _workflow.HasDarkFrame);
        ClearCommand = new RelayCommand(() => _workflow.ClearCalibration(), () => IsIdle);
        SaveCommand = new RelayCommand(() => _workflow.SaveCalibration(CalibrationPath), () => IsIdle && HasDark);
        LoadCommand = new RelayCommand(() => _workflow.LoadCalibration(CalibrationPath), () => IsIdle && File.Exists(CalibrationPath));
    }

    public string CalibrationPath { get; }

    /// <summary>평균할 장수. 1~16.</summary>
    public int Frames
    {
        get => _frames;
        set => SetProperty(ref _frames, Math.Clamp(value, 1, 16));
    }

    public double Kilovolts
    {
        get => _kilovolts;
        set => SetProperty(ref _kilovolts, Math.Clamp(value, 40, 150));
    }

    public double MilliampereSeconds
    {
        get => _milliampereSeconds;
        set => SetProperty(ref _milliampereSeconds, Math.Clamp(value, 0.1, 500));
    }

    public bool HasDark => _workflow.Calibration.HasDark;
    public bool HasFlat => _workflow.Calibration.HasFlat;
    public bool HasDefectMap => _workflow.Calibration.HasDefectMap;
    public bool IsBusy => _workflow.State == WorkflowState.Calibrating;

    /// <summary>마법사가 만든 불량 화소 지도. 파일에서 불러온 것은 보이지 않는다.</summary>
    public DefectMapImage? DefectMap => _workflow.DefectMap is { } map ? new DefectMapImage(map.Map, map.Width, map.Height) : null;

    public string DefectText => _workflow.DefectMap is { } map
        ? $"불량 화소 {map.Map.Count(b => b != 0)}개 ({map.Width}×{map.Height})"
        : HasDefectMap ? "불량 화소 지도 있음(파일에서 불러옴)" : "불량 화소 지도 없음";

    public string StepText
    {
        get
        {
            if (IsBusy)
            {
                return "받는 중입니다…";
            }
            if (!_workflow.IsDetectorConnected || !_workflow.IsGeneratorConnected)
            {
                return "먼저 장비에 연결하세요.";
            }
            if (!IsIdle)
            {
                return "보정은 검사를 고르지 않은 대기 상태에서 합니다.";
            }
            if (!_workflow.HasDarkFrame)
            {
                return "1단계: X선 없이 다크를 받으세요.";
            }
            if (!HasFlat)
            {
                return "2단계: 디텍터 앞을 비우고(시뮬레이터 창의 '피사체 치움') 플랫을 받으세요.";
            }
            return "보정을 마쳤습니다. 다음 촬영부터 적용됩니다. 저장해 두면 다시 불러올 수 있습니다.";
        }
    }

    public AsyncRelayCommand AcquireDarkCommand { get; }
    public AsyncRelayCommand AcquireFlatCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand LoadCommand { get; }

    private bool IsIdle => _workflow.State == WorkflowState.Idle;
    private bool CanCalibrate => IsIdle && _workflow.IsDetectorConnected && _workflow.IsGeneratorConnected;

    internal void Refresh()
    {
        OnPropertyChanged(nameof(HasDark));
        OnPropertyChanged(nameof(HasFlat));
        OnPropertyChanged(nameof(HasDefectMap));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(DefectMap));
        OnPropertyChanged(nameof(DefectText));
        OnPropertyChanged(nameof(StepText));
        AcquireDarkCommand.NotifyCanExecuteChanged();
        AcquireFlatCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        LoadCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>불량 화소 지도 한 장(0: 정상). 화면이 그림으로 바꿔 보인다.</summary>
public sealed record DefectMapImage(byte[] Map, int Width, int Height);

/// <summary>로그: 워크플로우·장비 이벤트 기록을 분류별로 거른다.</summary>
public sealed class EventLogViewModel : ObservableObject
{
    public const string AllCategories = "전체";
    private const int MaxEntries = 2000;
    private readonly List<EventLogEntry> _all = [];
    private string _selectedCategory = AllCategories;

    public EventLogViewModel(IEventLog log, IUiDispatcher dispatcher)
    {
        foreach (EventLogEntry entry in log.Entries)
        {
            Add(entry);
        }
        // 기록은 다른 스레드에서 온다. UI 스레드로 옮겨서 반영한다.
        log.EntryAdded += entry => dispatcher.Post(() => Add(entry));
        ClearCommand = new RelayCommand(() =>
        {
            _all.Clear();
            Entries.Clear();
        });
    }

    /// <summary>지금 거른 조건에 맞는 기록.</summary>
    public ObservableCollection<EventLogEntry> Entries { get; } = [];
    public ObservableCollection<string> Categories { get; } = [AllCategories];

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value ?? AllCategories))
            {
                Entries.Clear();
                foreach (EventLogEntry entry in _all.Where(Matches))
                {
                    Entries.Add(entry);
                }
            }
        }
    }

    public RelayCommand ClearCommand { get; }

    private bool Matches(EventLogEntry entry) =>
        _selectedCategory == AllCategories || entry.Category == _selectedCategory;

    private void Add(EventLogEntry entry)
    {
        _all.Add(entry);
        if (_all.Count > MaxEntries)
        {
            EventLogEntry removed = _all[0];
            _all.RemoveAt(0);
            Entries.Remove(removed);
        }
        if (!Categories.Contains(entry.Category))
        {
            Categories.Add(entry.Category);
        }
        if (Matches(entry))
        {
            Entries.Add(entry);
        }
    }
}

/// <summary>주 창: 워크플로우 단계, 장비 연결 상태, 오류 확인, 이벤트 기록.</summary>
public sealed class ShellViewModel : ObservableObject
{
    private const int MaxLogLines = 500;
    private readonly AcquisitionWorkflow _workflow;
    private readonly IUiDispatcher _dispatcher;

    public ShellViewModel(AcquisitionWorkflow workflow, IEventLog log, IUiDispatcher dispatcher,
        WorklistViewModel worklist, AcquisitionViewModel acquisition, ReviewViewModel review,
        CalibrationViewModel calibration, EventLogViewModel eventLog, AiPreviewViewModel aiPreview)
    {
        AiPreview = aiPreview;
        _workflow = workflow;
        _dispatcher = dispatcher;
        Worklist = worklist;
        Acquisition = acquisition;
        Review = review;
        Calibration = calibration;
        EventLog = eventLog;

        ConnectCommand = new AsyncRelayCommand(
            () => _workflow.ConnectAsync(),
            // 오류 상태에서는 "확인하고 재연결"만 쓴다.
            () => _workflow.State != WorkflowState.Fault && (!IsDetectorConnected || !IsGeneratorConnected));
        AcknowledgeFaultCommand = new AsyncRelayCommand(
            () => _workflow.AcknowledgeFaultAsync(),
            () => _workflow.State == WorkflowState.Fault);

        foreach (EventLogEntry entry in log.Entries)
        {
            LogLines.Add(entry.ToString());
        }
        // 장비·엔진 이벤트는 다른 스레드에서 온다. UI 스레드로 옮겨서 반영한다.
        log.EntryAdded += entry => _dispatcher.Post(() => AddLogLine(entry.ToString()));
        _workflow.Changed += () => _dispatcher.Post(Refresh);
    }

    public WorklistViewModel Worklist { get; }
    public AcquisitionViewModel Acquisition { get; }
    public ReviewViewModel Review { get; }
    public CalibrationViewModel Calibration { get; }
    public EventLogViewModel EventLog { get; }
    public AiPreviewViewModel AiPreview { get; }
    public ObservableCollection<string> LogLines { get; } = [];

    public WorkflowState State => _workflow.State;
    public bool IsFault => State == WorkflowState.Fault;
    public string FaultReason => _workflow.FaultReason;
    public bool IsDetectorConnected => _workflow.IsDetectorConnected;
    public bool IsGeneratorConnected => _workflow.IsGeneratorConnected;
    /// <summary>상태 막대에 보이는 미전송 건수. 없으면 빈 문자열.</summary>
    public string PendingSendText => _workflow.PendingSendCount > 0 ? $"미전송 {_workflow.PendingSendCount}건" : "";

    public string StateText => State switch
    {
        WorkflowState.Idle => "대기",
        WorkflowState.PatientSelected => "검사 선택됨",
        WorkflowState.Ready => "촬영 준비됨",
        WorkflowState.Exposing => "노출 중",
        WorkflowState.Processing => "영상 처리 중",
        WorkflowState.Review => "검토",
        WorkflowState.Sending => "전송 중",
        WorkflowState.Done => "완료",
        WorkflowState.Calibrating => "보정 중",
        WorkflowState.Fault => "오류",
        _ => State.ToString(),
    };

    public AsyncRelayCommand ConnectCommand { get; }
    public AsyncRelayCommand AcknowledgeFaultCommand { get; }

    private void AddLogLine(string line)
    {
        LogLines.Add(line);
        while (LogLines.Count > MaxLogLines)
        {
            LogLines.RemoveAt(0);
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsFault));
        OnPropertyChanged(nameof(FaultReason));
        OnPropertyChanged(nameof(IsDetectorConnected));
        OnPropertyChanged(nameof(IsGeneratorConnected));
        OnPropertyChanged(nameof(PendingSendText));
        ConnectCommand.NotifyCanExecuteChanged();
        AcknowledgeFaultCommand.NotifyCanExecuteChanged();
        Worklist.Refresh();
        Acquisition.Refresh();
        Review.Refresh();
        Calibration.Refresh();
        AiPreview.Refresh();
    }
}
