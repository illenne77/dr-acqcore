namespace AcqCore.App.Workflow;

public enum WorkflowState
{
    Idle,
    PatientSelected,
    Ready,
    Exposing,
    Processing,
    Review,
    Sending,
    Done,
    Calibrating,
    Fault,
}

public enum WorkflowTrigger
{
    SelectStudy,
    DevicesReady,
    StartExposure,
    ImageReceived,
    ProcessingCompleted,
    Retake,
    Send,
    SendCompleted,
    NextStudy,
    CancelStudy,
    SaveFailed,
    StartCalibration,
    CalibrationCompleted,
    DeviceFault,
    FaultCleared,
}

public sealed record WorkflowTransition(WorkflowState From, WorkflowState To, WorkflowTrigger Trigger, string Reason);

/// <summary>
/// 워크플로우 상태를 혼자 관리한다. 다른 코드는 상태를 직접 바꾸지 못하고 전이를 요청한다.
/// 여러 스레드에서 요청이 겹쳐도 한 번에 하나씩 처리한다.
/// </summary>
public sealed class WorkflowStateMachine
{
    private static readonly Dictionary<(WorkflowState, WorkflowTrigger), WorkflowState> Table = new()
    {
        [(WorkflowState.Idle, WorkflowTrigger.SelectStudy)] = WorkflowState.PatientSelected,
        [(WorkflowState.PatientSelected, WorkflowTrigger.SelectStudy)] = WorkflowState.PatientSelected, // 다른 검사로 바꿔 고름
        [(WorkflowState.PatientSelected, WorkflowTrigger.DevicesReady)] = WorkflowState.Ready,
        [(WorkflowState.Ready, WorkflowTrigger.StartExposure)] = WorkflowState.Exposing,
        [(WorkflowState.Exposing, WorkflowTrigger.ImageReceived)] = WorkflowState.Processing,
        [(WorkflowState.Processing, WorkflowTrigger.ProcessingCompleted)] = WorkflowState.Review,
        [(WorkflowState.Review, WorkflowTrigger.Retake)] = WorkflowState.Ready,
        [(WorkflowState.Review, WorkflowTrigger.Send)] = WorkflowState.Sending,
        [(WorkflowState.Sending, WorkflowTrigger.SendCompleted)] = WorkflowState.Done,
        [(WorkflowState.Done, WorkflowTrigger.NextStudy)] = WorkflowState.Idle,
        [(WorkflowState.PatientSelected, WorkflowTrigger.CancelStudy)] = WorkflowState.Idle,
        [(WorkflowState.Ready, WorkflowTrigger.CancelStudy)] = WorkflowState.Idle,
        [(WorkflowState.Review, WorkflowTrigger.CancelStudy)] = WorkflowState.Idle, // 보내지 않고 검사를 닫음(영상은 버림)
        [(WorkflowState.Sending, WorkflowTrigger.SaveFailed)] = WorkflowState.Review, // 파일을 쓰지 못함. 다시 보낼 수 있게 돌아간다
        [(WorkflowState.Idle, WorkflowTrigger.StartCalibration)] = WorkflowState.Calibrating,
        [(WorkflowState.Calibrating, WorkflowTrigger.CalibrationCompleted)] = WorkflowState.Idle,
        [(WorkflowState.Fault, WorkflowTrigger.FaultCleared)] = WorkflowState.Idle,
    };

    private readonly object _gate = new();
    private WorkflowState _state = WorkflowState.Idle;

    public WorkflowState State
    {
        get { lock (_gate) { return _state; } }
    }

    /// <summary>전이가 일어날 때마다, 일어난 순서대로 올라온다. 전이를 요청한 스레드에서 불린다.</summary>
    public event Action<WorkflowTransition>? Transitioned;

    /// <summary>지금 상태에서 이 전이가 허용되는지.</summary>
    public bool CanFire(WorkflowTrigger trigger)
    {
        lock (_gate)
        {
            return Next(_state, trigger) is not null;
        }
    }

    /// <summary>전이를 요청한다. 허용되지 않으면 false를 돌려주고 상태는 그대로다.</summary>
    public bool TryFire(WorkflowTrigger trigger, string reason = "")
    {
        lock (_gate)
        {
            if (Next(_state, trigger) is not { } next)
            {
                return false;
            }
            var transition = new WorkflowTransition(_state, next, trigger, reason);
            _state = next;
            Transitioned?.Invoke(transition); // 잠근 채로 알려 순서를 지킨다. 처리기는 오래 붙들지 않는다.
            return true;
        }
    }

    private static WorkflowState? Next(WorkflowState state, WorkflowTrigger trigger)
    {
        // 어느 단계에서든 장비 오류면 Fault로 간다.
        if (trigger == WorkflowTrigger.DeviceFault)
        {
            return state == WorkflowState.Fault ? null : WorkflowState.Fault;
        }
        return Table.TryGetValue((state, trigger), out WorkflowState next) ? next : null;
    }
}
