using System.Collections.ObjectModel;
using AcqCore.App.Services;
using AcqCore.App.Workflow;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AcqCore.App.ViewModels;

/// <summary>워크리스트: 검사 목록과 선택.</summary>
public sealed class WorklistViewModel : ObservableObject
{
    private readonly AcquisitionWorkflow _workflow;
    private StudyItem? _selectedItem;

    public WorklistViewModel(AcquisitionWorkflow workflow, IWorklistSource source)
    {
        _workflow = workflow;
        Items = new ObservableCollection<StudyItem>(source.GetStudies());
        SelectCommand = new RelayCommand(
            () => _workflow.SelectStudy(SelectedItem!),
            () => SelectedItem is not null && _workflow.Machine.CanFire(WorkflowTrigger.SelectStudy));
        CancelCommand = new RelayCommand(
            () => _workflow.CancelStudy(),
            () => _workflow.Machine.CanFire(WorkflowTrigger.CancelStudy));
    }

    public ObservableCollection<StudyItem> Items { get; }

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

/// <summary>주 창: 워크플로우 단계, 장비 연결 상태, 오류 확인, 이벤트 기록.</summary>
public sealed class ShellViewModel : ObservableObject
{
    private const int MaxLogLines = 500;
    private readonly AcquisitionWorkflow _workflow;
    private readonly IUiDispatcher _dispatcher;

    public ShellViewModel(AcquisitionWorkflow workflow, IEventLog log, IUiDispatcher dispatcher,
        WorklistViewModel worklist, AcquisitionViewModel acquisition)
    {
        _workflow = workflow;
        _dispatcher = dispatcher;
        Worklist = worklist;
        Acquisition = acquisition;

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
    public ObservableCollection<string> LogLines { get; } = [];

    public WorkflowState State => _workflow.State;
    public bool IsFault => State == WorkflowState.Fault;
    public string FaultReason => _workflow.FaultReason;
    public bool IsDetectorConnected => _workflow.IsDetectorConnected;
    public bool IsGeneratorConnected => _workflow.IsGeneratorConnected;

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
        ConnectCommand.NotifyCanExecuteChanged();
        AcknowledgeFaultCommand.NotifyCanExecuteChanged();
        Worklist.Refresh();
        Acquisition.Refresh();
    }
}
