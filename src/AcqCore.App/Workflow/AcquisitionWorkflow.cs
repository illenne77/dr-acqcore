using AcqCore.App.Services;
using AcqCore.Devices;

namespace AcqCore.App.Workflow;

/// <summary>
/// 촬영 흐름을 이끈다: 장비 연결, 검사 선택, 준비, 노출 → 영상 수신 → 처리, 재촬영, 저장·전송, 보정, 오류와 복구.
/// 화면을 모른다. 상태는 상태 기계에 전이를 요청해서만 바꾼다.
/// </summary>
public sealed class AcquisitionWorkflow
{
    private readonly IDetectorService _detector;
    private readonly IGeneratorService _generator;
    private readonly IImageProcessingService _processing;
    private readonly IDicomService _dicom;
    private readonly IEventLog _log;
    private readonly DeviceSettings _settings;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _reprocessing = new(1, 1);
    private TaskCompletionSource<RawFrame>? _awaitedImage;
    private IProcessedImage? _currentImage;
    private StudyItem? _currentStudy;
    private RawFrame? _lastRaw;
    private RawFrame? _darkFrame;
    private (double Kilovolts, double MilliampereSeconds) _lastTechnique;
    private ProcessingOptions _options = new();
    private ImageOrientation _orientation; // 지금 영상에 겹쳐 적용된 회전·뒤집기. 새로 촬영하면 처음으로 돌아간다
    private ImageMarker[] _markers = []; // 지금 영상 위의 좌우 표시(종류마다 하나). 바꿀 때는 새 배열로 갈아 끼운다
    private byte[]? _defectMap;
    private (int Width, int Height) _defectMapSize;
    private string _faultReason = "";

    public AcquisitionWorkflow(IDetectorService detector, IGeneratorService generator,
        IImageProcessingService processing, IDicomService dicom, IEventLog log, DeviceSettings settings)
    {
        _detector = detector;
        _generator = generator;
        _processing = processing;
        _dicom = dicom;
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
    /// <summary>다음 처리에 쓸 단계 설정.</summary>
    public ProcessingOptions Options { get { lock (_gate) { return _options; } } }
    public ImageOrientation Orientation { get { lock (_gate) { return _orientation; } } }
    public IReadOnlyList<ImageMarker> Markers { get { lock (_gate) { return _markers; } } }
    public MarkerShapeInfo GetMarkerShape(MarkerKind kind) => _processing.GetMarkerShape(kind);
    public CalibrationStatus Calibration => _processing.Calibration;
    /// <summary>보정 마법사가 만든 불량 화소 지도(0: 정상). 없으면 null.</summary>
    public (byte[] Map, int Width, int Height)? DefectMap
    {
        get { lock (_gate) { return _defectMap is null ? null : (_defectMap, _defectMapSize.Width, _defectMapSize.Height); } }
    }
    /// <summary>보내지 못해 대기열에 남은 파일 수.</summary>
    public int PendingSendCount => _dicom.PendingCount;

    /// <summary>상태, 연결, 현재 검사나 영상, 보정 데이터, 대기열이 바뀌면 올라온다. 아무 스레드에서나 올라온다.</summary>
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
                SetDark(dark);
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
        TaskCompletionSource<RawFrame> awaited = AwaitImage();
        if (!Machine.TryFire(WorkflowTrigger.StartExposure, $"{kilovolts:0.#} kV, {milliampereSeconds:0.##} mAs"))
        {
            StopAwaiting(awaited);
            return;
        }
        try
        {
            RawFrame raw = await ExposeAndReceiveAsync(awaited, kilovolts, milliampereSeconds, cancellationToken).ConfigureAwait(false);
            if (!Machine.TryFire(WorkflowTrigger.ImageReceived, $"프레임 {raw.FrameNumber}, {raw.Width}×{raw.Height}"))
            {
                return; // 그 사이 Fault로 갔다
            }

            IProcessedImage processed = await _processing.ProcessAsync(raw, Options, cancellationToken).ConfigureAwait(false);
            IProcessedImage? previous;
            ImageOrientation restoreOrientation;
            ImageMarker[] restoreMarkers;
            lock (_gate)
            {
                previous = _currentImage;
                _currentImage = processed;
                _lastRaw = raw;
                _lastTechnique = (kilovolts, milliampereSeconds);
                restoreOrientation = _orientation;
                restoreMarkers = _markers;
                _orientation = ImageOrientation.Identity;
                _markers = [];
            }
            if (Machine.TryFire(WorkflowTrigger.ProcessingCompleted, DescribeStages(processed)))
            {
                previous?.Dispose();
            }
            else
            {
                // 처리하는 동안 Fault로 갔다. 진행 중이던 촬영은 버린다.
                lock (_gate)
                {
                    _currentImage = previous;
                    _orientation = restoreOrientation;
                    _markers = restoreMarkers;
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
            StopAwaiting(awaited);
        }
    }

    /// <summary>검토 중인 영상을 버리지 않고 같은 검사를 다시 찍을 준비로 돌아간다.</summary>
    public bool Retake() => Machine.TryFire(WorkflowTrigger.Retake);

    /// <summary>
    /// 단계 설정을 바꾼다. 검토 중이면 받아 둔 원시 영상을 그 설정으로 다시 처리해 보여 준다.
    /// 다시 처리하다 실패하면 설정만 바뀌고 영상은 그대로 남는다.
    /// </summary>
    public async Task SetOptionsAsync(ProcessingOptions options, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _options = options;
        }
        await _reprocessing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RawFrame? raw;
            ProcessingOptions latest;
            ImageOrientation orientation;
            lock (_gate)
            {
                raw = _lastRaw;
                latest = _options;
                orientation = _orientation;
            }
            if (State != WorkflowState.Review || raw is null)
            {
                return;
            }
            IProcessedImage processed;
            try
            {
                processed = await _processing.ProcessAsync(raw, latest, cancellationToken).ConfigureAwait(false);
                if (!orientation.IsIdentity)
                {
                    // 다시 처리한 영상은 디텍터 방향이다. 보던 방향으로 다시 돌려놓는다.
                    using IProcessedImage unturned = processed;
                    processed = unturned.Reorient(orientation);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.Write("처리", $"다시 처리하지 못함: {e.Message}");
                return;
            }
            IProcessedImage? previous;
            lock (_gate)
            {
                if (Machine.State != WorkflowState.Review || !ReferenceEquals(_lastRaw, raw))
                {
                    previous = processed; // 그 사이 검토를 떠났다. 새로 만든 것을 버린다.
                }
                else
                {
                    previous = _currentImage;
                    _currentImage = processed;
                }
            }
            previous?.Dispose();
            if (!ReferenceEquals(previous, processed))
            {
                _log.Write("처리", $"다시 처리: {DescribeStages(processed)}");
            }
        }
        finally
        {
            _reprocessing.Release();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 검토 중인 영상을 돌리거나 뒤집는다. 화소를 실제로 옮기므로 저장하는 파일에도 그대로 들어간다.
    /// 처리 단계를 다시 돌려도 이 방향은 남고, 새로 촬영하면 처음으로 돌아간다.
    /// </summary>
    public async Task ReorientAsync(ImageOrientation step, CancellationToken cancellationToken = default)
    {
        await _reprocessing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IProcessedImage? current;
            lock (_gate)
            {
                current = _currentImage;
            }
            if (State != WorkflowState.Review || current is null || step.IsIdentity)
            {
                return;
            }
            IProcessedImage turned;
            try
            {
                turned = await Task.Run(() => current.Reorient(step), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.Write("처리", $"방향을 바꾸지 못함: {e.Message}");
                return;
            }
            IProcessedImage? previous;
            ImageOrientation total = default;
            lock (_gate)
            {
                if (Machine.State != WorkflowState.Review || !ReferenceEquals(_currentImage, current))
                {
                    previous = turned; // 그 사이 검토를 떠났거나 영상이 바뀌었다. 새로 만든 것을 버린다.
                }
                else
                {
                    previous = _currentImage;
                    _currentImage = turned;
                    _orientation = _orientation.Then(step);
                    total = _orientation;
                    // 표시는 몸의 같은 곳을 따라간다.
                    _markers = _markers.Select(m => m.Reoriented(step, current.Width, current.Height)).ToArray();
                }
            }
            previous?.Dispose();
            if (!ReferenceEquals(previous, turned))
            {
                _log.Write("처리", $"방향: {total} ({turned.Width}×{turned.Height})");
            }
        }
        finally
        {
            _reprocessing.Release();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 좌우 표시를 놓거나 옮긴다. 종류마다 하나만 두므로 같은 종류가 있으면 자리를 바꾼다.
    /// 영상 밖 좌표는 가장자리로 당긴다. 검토 중이 아니면 아무 일도 하지 않고 false.
    /// </summary>
    public bool SetMarker(ImageMarker marker)
    {
        lock (_gate)
        {
            if (Machine.State != WorkflowState.Review || _currentImage is not { } image
                || !double.IsFinite(marker.X) || !double.IsFinite(marker.Y))
            {
                return false;
            }
            marker = marker with { X = Math.Clamp(marker.X, 0, image.Width), Y = Math.Clamp(marker.Y, 0, image.Height) };
            _markers = [.. _markers.Where(m => m.Kind != marker.Kind), marker];
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>좌우 표시를 모두 지운다.</summary>
    public void ClearMarkers()
    {
        lock (_gate)
        {
            if (_markers.Length == 0)
            {
                return;
            }
            _markers = [];
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 검토한 영상을 DX 파일로 저장하고 PACS로 보낸다. 전송 실패는 오류 상태가 아니다:
    /// 파일은 저장된 채 대기열에 남고 Done으로 간다. 파일을 쓰지 못하면 Review로 돌아온다.
    /// </summary>
    public async Task SendAsync(WindowSetting window)
    {
        StudyItem? study;
        IProcessedImage? image;
        (double Kilovolts, double MilliampereSeconds) technique;
        ImageOrientation orientation;
        ImageMarker[] markers;
        lock (_gate)
        {
            study = _currentStudy;
            image = _currentImage;
            technique = _lastTechnique;
            orientation = _orientation;
            markers = _markers;
        }
        if (study is null || image is null || !Machine.TryFire(WorkflowTrigger.Send))
        {
            return;
        }
        string path;
        IProcessedImage? burned = null;
        try
        {
            if (markers.Length > 0)
            {
                // 표시는 화면에서 밝게 보이게 새긴다. 흑백 반전으로 저장하면 화소도 뒤집히므로 그 전 값은 0이다.
                burned = image.WithMarkers(markers, window.Invert ? ushort.MinValue : ushort.MaxValue);
            }
            path = await _dicom.SaveAsync(new DxSaveRequest(study, burned ?? image, window, technique.Kilovolts, technique.MilliampereSeconds, orientation))
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Write("DICOM", $"저장 실패: {e.Message}");
            Machine.TryFire(WorkflowTrigger.SaveFailed, e.Message);
            return;
        }
        finally
        {
            burned?.Dispose();
        }
        if (markers.Length > 0)
        {
            _log.Write("DICOM", $"좌우 표시 {markers.Length}개를 화소에 새김: {string.Join(", ", markers.Select(m => m.Letter))}");
        }
        _log.Write("DICOM", $"DX 파일 저장: {path}");

        bool sent = await _dicom.SendAsync(path).ConfigureAwait(false);
        if (sent)
        {
            _log.Write("DICOM", "PACS로 전송함");
            if (_dicom.PendingCount > 0)
            {
                await RetryPendingAsync().ConfigureAwait(false);
            }
        }
        else
        {
            _log.Write("DICOM", $"전송 실패. 대기열에 둠(미전송 {_dicom.PendingCount}건)");
        }
        Machine.TryFire(WorkflowTrigger.SendCompleted, sent ? "전송됨" : "전송 실패, 대기열에 남김");
        Changed?.Invoke();
    }

    /// <summary>대기열에 남은 파일을 다시 보낸다.</summary>
    public async Task RetryPendingAsync()
    {
        int before = _dicom.PendingCount;
        if (before == 0)
        {
            return;
        }
        int sent = await _dicom.RetryPendingAsync().ConfigureAwait(false);
        _log.Write("DICOM", $"대기열 다시 보내기: {before}건 중 {sent}건 전송, 미전송 {_dicom.PendingCount}건");
        Changed?.Invoke();
    }

    /// <summary>전송을 마친 검사를 닫고 다음 검사를 받을 준비로 돌아간다.</summary>
    public bool NextStudy()
    {
        if (!Machine.TryFire(WorkflowTrigger.NextStudy))
        {
            return false;
        }
        ClearStudy();
        return true;
    }

    // ---- 보정 ----

    /// <summary>다크 프레임을 여러 장 받아 평균한 것을 오프셋 보정에 쓴다. Idle에서만 한다.</summary>
    public async Task<bool> CalibrateDarkAsync(int frames, CancellationToken cancellationToken = default)
    {
        if (!Machine.TryFire(WorkflowTrigger.StartCalibration, $"다크 {frames}장"))
        {
            return false;
        }
        try
        {
            await _detector.PrepareAsync(cancellationToken).ConfigureAwait(false);
            var acquired = new List<RawFrame>();
            for (int i = 0; i < frames; i++)
            {
                acquired.Add(await _detector.AcquireDarkAsync(cancellationToken).ConfigureAwait(false));
            }
            RawFrame dark = CalibrationMath.Average(acquired);
            SetDark(dark);
            // 다크가 바뀌면 그 다크로 만든 불량 화소 지도는 플랫을 다시 찍을 때 새로 만든다.
            _log.Write("보정", $"다크 {frames}장 평균을 등록 ({dark.Width}×{dark.Height})");
            return Machine.TryFire(WorkflowTrigger.CalibrationCompleted, "다크");
        }
        catch (DeviceException e)
        {
            EnterFault(e.Message);
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Write("보정", $"다크 등록 실패: {e.Message}");
            Machine.TryFire(WorkflowTrigger.CalibrationCompleted, "실패");
            return false;
        }
    }

    /// <summary>
    /// 피사체 없이 여러 장을 찍어 평균한 플랫을 게인 보정에 쓰고, 다크와 플랫에서 불량 화소 지도를 만든다.
    /// 다크를 먼저 받아야 한다. Idle에서만 한다.
    /// </summary>
    public async Task<bool> CalibrateFlatAsync(int frames, double kilovolts, double milliampereSeconds, CancellationToken cancellationToken = default)
    {
        RawFrame? dark;
        lock (_gate)
        {
            dark = _darkFrame;
        }
        if (dark is null || !Machine.TryFire(WorkflowTrigger.StartCalibration, $"플랫 {frames}장, {kilovolts:0.#} kV, {milliampereSeconds:0.##} mAs"))
        {
            return false;
        }
        try
        {
            await _detector.PrepareAsync(cancellationToken).ConfigureAwait(false);
            var acquired = new List<RawFrame>();
            for (int i = 0; i < frames; i++)
            {
                TaskCompletionSource<RawFrame> awaited = AwaitImage();
                try
                {
                    acquired.Add(await ExposeAndReceiveAsync(awaited, kilovolts, milliampereSeconds, cancellationToken).ConfigureAwait(false));
                }
                finally
                {
                    StopAwaiting(awaited);
                }
                if (State != WorkflowState.Calibrating)
                {
                    return false; // 그 사이 Fault로 갔다
                }
            }
            RawFrame flat = CalibrationMath.Average(acquired);
            byte[] map = CalibrationMath.FindDefects(dark, flat);
            _processing.SetFlat(flat);
            _processing.SetDefectMap(map, flat.Width, flat.Height);
            lock (_gate)
            {
                _defectMap = map;
                _defectMapSize = (flat.Width, flat.Height);
            }
            _log.Write("보정", $"플랫 {frames}장 평균을 등록, 불량 화소 {map.Count(b => b != 0)}개");
            return Machine.TryFire(WorkflowTrigger.CalibrationCompleted, "플랫, 불량 화소 지도");
        }
        catch (DeviceException e)
        {
            EnterFault(e.Message);
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Write("보정", $"플랫 등록 실패: {e.Message}");
            Machine.TryFire(WorkflowTrigger.CalibrationCompleted, "실패");
            return false;
        }
    }

    /// <summary>등록된 보정 데이터를 모두 지운다. 다음 준비 때 다크 한 장을 다시 받는다.</summary>
    public void ClearCalibration()
    {
        _processing.ClearCalibration();
        lock (_gate)
        {
            _darkFrame = null;
            _defectMap = null;
        }
        _log.Write("보정", "보정 데이터를 지움");
        Changed?.Invoke();
    }

    public bool SaveCalibration(string path)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            _processing.SaveCalibration(path);
            _log.Write("보정", $"보정 데이터 저장: {path}");
            return true;
        }
        catch (Exception e)
        {
            _log.Write("보정", $"보정 데이터 저장 실패: {e.Message}");
            return false;
        }
    }

    public bool LoadCalibration(string path)
    {
        try
        {
            _processing.LoadCalibration(path);
            lock (_gate)
            {
                // 파일에서 온 다크와 지도는 서비스 안에만 있다. 플랫을 다시 찍으려면 다크부터 받는다.
                _darkFrame = null;
                _defectMap = null;
            }
            _log.Write("보정", $"보정 데이터 불러옴: {path}");
            Changed?.Invoke();
            return true;
        }
        catch (Exception e)
        {
            _log.Write("보정", $"보정 데이터 불러오기 실패: {e.Message}");
            return false;
        }
    }

    /// <summary>다크를 받아 둔 적이 있는지(플랫을 찍을 수 있는지).</summary>
    public bool HasDarkFrame { get { lock (_gate) { return _darkFrame is not null; } } }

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

    private void SetDark(RawFrame dark)
    {
        _processing.SetDark(dark);
        lock (_gate)
        {
            _darkFrame = dark;
        }
        Changed?.Invoke();
    }

    private static string DescribeStages(IProcessedImage image) =>
        image.StageTimes.Count == 0
            ? "처리 단계 없음"
            : string.Join(", ", image.StageTimes.Select(t => $"{t.Name} {t.Milliseconds:0} ms"));

    private TaskCompletionSource<RawFrame> AwaitImage()
    {
        var awaited = new TaskCompletionSource<RawFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _awaitedImage = awaited;
        }
        return awaited;
    }

    private void StopAwaiting(TaskCompletionSource<RawFrame> awaited)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_awaitedImage, awaited))
            {
                _awaitedImage = null;
            }
        }
    }

    /// <summary>디텍터 촬영 대기 → 조건 설정 → 제너레이터 준비 → 노출 → 영상 수신.</summary>
    private async Task<RawFrame> ExposeAndReceiveAsync(TaskCompletionSource<RawFrame> awaited, double kilovolts,
        double milliampereSeconds, CancellationToken cancellationToken)
    {
        await _detector.ArmAsync(cancellationToken).ConfigureAwait(false);
        await _generator.SetTechniqueAsync(kilovolts, milliampereSeconds, cancellationToken).ConfigureAwait(false);
        await _generator.PrepAsync(cancellationToken).ConfigureAwait(false);
        await _generator.ExposeAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await awaited.Task.WaitAsync(_settings.ImageTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new DeviceException(_detector.Name, DeviceFaultKind.Timeout, "노출 뒤 영상이 오지 않습니다.");
        }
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
            _log.Write("디텍터", $"기다리지 않던 영상 {frame.FrameNumber}번을 버림");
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
            _lastRaw = null;
            _orientation = ImageOrientation.Identity;
            _markers = [];
        }
        image?.Dispose();
        Changed?.Invoke();
    }
}
