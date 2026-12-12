using AcqCore.App.Services;
using AcqCore.Devices;

namespace AcqCore.App.Workflow;

/// <summary>
/// 촬영 흐름을 이끈다: 장비 연결, 검사 선택, 준비, 노출 → 영상 수신 → 처리, 재촬영, 오류와 복구.
/// 화면을 모른다. 상태는 상태 기계에 전이를 요청해서만 바꾼다.
/// </summary>
public sealed class AcquisitionWorkflow
{
    private readonly IDetectorService _detector;
    private readonly IGeneratorService _generator;
    private readonly IImageProcessingService _processing;
    private readonly IEventLog _log;
    private readonly DeviceSettings _settings;
    private readonly object _gate = new();
    private TaskCompletionSource<RawFrame>? _awaitedImage;
    private IProcessedImage? _currentImage;
    private StudyItem? _currentStudy;
    private string _faultReason = "";

    public AcquisitionWorkflow(IDetectorService detector, IGeneratorService generator,
        IImageProcessingService processing, IEventLog log, DeviceSettings settings)
    {
        _detector = detector;
        _generator = generator;
        _processing = processing;
        _log = log;
        _settings = settings;

        Machine.Transitioned += t =>
        {
            _log.Write("워크플로우", $"{t.From} → {t.To} ({t.Trigger}){(t.Reason.Length > 0 ? ": " + t.Reason : "")}");
            Changed?.Invoke();
        };
        _detector.Faulted += (_, e) => OnDeviceFault(e);
        _generator.Faulted += (_, e) => OnDeviceFault(e);
        _detector.ImageReceived += (_, frame) => OnImageReceived(frame);
        _generator.ExposureStarted += (_, _) => _log.Write("제너레이터", "노출 시작");
        _generator.ExposureEnded += (_, _) => _log.Write("제너레이터", "노출 끝");
    }

    public WorkflowStateMachine Machine { get; } = new();
    public WorkflowState State => Machine.State;
    public bool IsDetectorConnected => _detector.IsConnected;
    public bool IsGeneratorConnected => _generator.IsConnected;
    public StudyItem? CurrentStudy { get { lock (_gate) { return _currentStudy; } } }
    public IProcessedImage? CurrentImage { get { lock (_gate) { return _currentImage; } } }
    public string FaultReason { get { lock (_gate) { return _faultReason; } } }

    /// <summary>상태, 연결, 현재 검사나 영상이 바뀌면 올라온다. 아무 스레드에서나 올라온다.</summary>
    public event Action? Changed;

    /// <summary>두 장비에 연결한다. 실패하면 Fault로 간다.</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _detector.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await _generator.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _log.Write("장비", "디텍터와 제너레이터에 연결됨");
        }
        catch (DeviceException e)
        {
            EnterFault(e.Message);
        }
        Changed?.Invoke();
    }

    public bool SelectStudy(StudyItem study)
    {
        ArgumentNullException.ThrowIfNull(study);
        if (!Machine.CanFire(WorkflowTrigger.SelectStudy))
        {
            return false;
        }
        lock (_gate)
        {
            _currentStudy = study;
        }
        return Machine.TryFire(WorkflowTrigger.SelectStudy, $"{study.AccessionNumber} {study.BodyPart} {study.ViewPosition}");
    }

    public bool CancelStudy()
    {
        if (!Machine.TryFire(WorkflowTrigger.CancelStudy))
        {
            return false;
        }
        ClearStudy();
        return true;
    }

    /// <summary>디텍터를 준비시키고, 다크 프레임이 없으면 받아 둔다. 끝나면 Ready.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (State != WorkflowState.PatientSelected)
        {
            return;
        }
        try
        {
            await _detector.PrepareAsync(cancellationToken).ConfigureAwait(false);
            if (!_processing.HasDark)
            {
                RawFrame dark = await _detector.AcquireDarkAsync(cancellationToken).ConfigureAwait(false);
                _processing.SetDark(dark);
                _log.Write("보정", $"다크 프레임 받음 ({dark.Width}×{dark.Height})");
            }
            Machine.TryFire(WorkflowTrigger.DevicesReady);
        }
        catch (DeviceException e)
        {
            EnterFault(e.Message);
        }
    }

    /// <summary>
    /// 촬영 단추 하나가 하는 일 전체: 디텍터 촬영 대기 → 조건 설정 → 제너레이터 준비 → 노출 → 영상 수신 → 엔진 처리.
    /// 끝나면 Review. 장비 오류나 처리 실패면 Fault.
    /// </summary>
    public async Task ExposeAsync(double kilovolts, double milliampereSeconds, CancellationToken cancellationToken = default)
    {
        var awaited = new TaskCompletionSource<RawFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _awaitedImage = awaited;
        }
        if (!Machine.TryFire(WorkflowTrigger.StartExposure, $"{kilovolts:0.#} kV, {milliampereSeconds:0.##} mAs"))
        {
            return;
        }
        try
        {
            await _detector.ArmAsync(cancellationToken).ConfigureAwait(false);
            await _generator.SetTechniqueAsync(kilovolts, milliampereSeconds, cancellationToken).ConfigureAwait(false);
            await _generator.PrepAsync(cancellationToken).ConfigureAwait(false);
            await _generator.ExposeAsync(cancellationToken).ConfigureAwait(false);

            RawFrame raw;
            try
            {
                raw = await awaited.Task.WaitAsync(_settings.ImageTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new DeviceException(_detector.Name, DeviceFaultKind.Timeout, "노출 뒤 영상이 오지 않습니다.");
            }
            if (!Machine.TryFire(WorkflowTrigger.ImageReceived, $"프레임 {raw.FrameNumber}, {raw.Width}×{raw.Height}"))
            {
                return; // 그 사이 Fault로 갔다
            }

            IProcessedImage processed = await _processing.ProcessAsync(raw, cancellationToken).ConfigureAwait(false);
            IProcessedImage? previous;
            lock (_gate)
            {
                previous = _currentImage;
                _currentImage = processed;
            }
            if (Machine.TryFire(WorkflowTrigger.ProcessingCompleted,
                    string.Join(", ", processed.StageTimes.Select(t => $"{t.Name} {t.Milliseconds:0} ms"))))
            {
                previous?.Dispose();
            }
            else
            {
                // 처리하는 동안 Fault로 갔다. 진행 중이던 촬영은 버린다.
                lock (_gate)
                {
                    _currentImage = previous;
                }
                processed.Dispose();
            }
        }
        catch (DeviceException e)
        {
            EnterFault(e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            EnterFault($"영상 처리 실패: {e.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_awaitedImage, awaited))
                {
                    _awaitedImage = null;
                }
            }
        }
    }

    /// <summary>검토 중인 영상을 버리지 않고 같은 검사를 다시 찍을 준비로 돌아간다.</summary>
    public bool Retake() => Machine.TryFire(WorkflowTrigger.Retake);

    /// <summary>사용자가 오류를 확인했다. 장비에 다시 연결하고, 성공하면 Idle로 돌아간다.</summary>
    public async Task AcknowledgeFaultAsync(CancellationToken cancellationToken = default)
    {
        if (State != WorkflowState.Fault)
        {
            return;
        }
        try
        {
            await _detector.DisconnectAsync().ConfigureAwait(false);
            await _generator.DisconnectAsync().ConfigureAwait(false);
            await _detector.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await _generator.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DeviceException e)
        {
            lock (_gate)
            {
                _faultReason = e.Message;
            }
            _log.Write("장비", $"재연결 실패: {e.Message}");
            Changed?.Invoke();
            return;
        }
        ClearStudy();
        lock (_gate)
        {
            _faultReason = "";
        }
        _log.Write("장비", "재연결 성공. 진행 중이던 촬영은 버림");
        Machine.TryFire(WorkflowTrigger.FaultCleared);
    }

    private void OnImageReceived(RawFrame frame)
    {
        TaskCompletionSource<RawFrame>? awaited;
        lock (_gate)
        {
            awaited = _awaitedImage;
        }
        if (awaited is null || !awaited.TrySetResult(frame))
        {
            _log.Write("디텍터", $"기다리지 않던 영상 {frame.FrameNumber}을(를) 버림");
        }
    }

    private void OnDeviceFault(DeviceFaultEventArgs e)
    {
        TaskCompletionSource<RawFrame>? awaited;
        lock (_gate)
        {
            awaited = _awaitedImage;
        }
        awaited?.TrySetException(new DeviceException(e.Device, e.Kind, e.Message));
        EnterFault(e.Message);
    }

    private void EnterFault(string reason)
    {
        lock (_gate)
        {
            if (Machine.State != WorkflowState.Fault)
            {
                _faultReason = reason;
            }
        }
        if (!Machine.TryFire(WorkflowTrigger.DeviceFault, reason))
        {
            _log.Write("장비", $"Fault 상태에서 추가 오류: {reason}");
        }
        Changed?.Invoke();
    }

    private void ClearStudy()
    {
        IProcessedImage? image;
        lock (_gate)
        {
            image = _currentImage;
            _currentImage = null;
            _currentStudy = null;
        }
        image?.Dispose();
        Changed?.Invoke();
    }
}
