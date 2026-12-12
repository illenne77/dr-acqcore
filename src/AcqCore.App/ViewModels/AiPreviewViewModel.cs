using System.Collections.ObjectModel;
using AcqCore.Ai;
using AcqCore.App.Controls;
using AcqCore.App.Services;
using AcqCore.App.Workflow;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AcqCore.App.ViewModels;

/// <summary>점수 한 줄. Percent는 막대 길이(0~100)다.</summary>
public sealed record AiFindingRow(string Label, float Score)
{
    public string ScoreText => Score.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    public double Percent => Math.Clamp(Score, 0f, 1f) * 100.0;
    /// <summary>모델의 기준점(0.5)을 넘었는지. 표시만 다르게 한다.</summary>
    public bool AboveOperatingPoint => Score > 0.5f;
}

/// <summary>활성 지도를 영상 위에 보이는 방법.</summary>
public enum AiOverlayMode
{
    Off,
    Heatmap,
    Contour,
}

/// <summary>
/// 영상 위에 그릴 활성 지도 하나. Values는 Width × Height 격자(행 순서)이고 가장 낮은 곳이 0, 가장 높은 곳이 1이다.
/// 격자는 영상 화소 좌표로 (CropX, CropY)에서 시작하는 한 변 CropSide의 정사각형을 덮는다(모델이 본 가운데 부분).
/// </summary>
public sealed record AiOverlayVisual(AiOverlayMode Mode, string Label, int Width, int Height, float[] Values,
    double CropX, double CropY, double CropSide, double Strength = 1);

/// <summary>
/// 검토 화면의 AI 미리보기. 새 영상이 오면 따로 추론하고 점수 목록을 보인다.
/// 워크플로우 상태를 바꾸지 않는다. 늦거나 실패해도 촬영과 전송은 그대로 된다.
/// </summary>
public sealed class AiPreviewViewModel : ObservableObject
{
    public const string DisclaimerText = "참고용 미리보기입니다. 진단용이 아닙니다.";
    private const string LogCategory = "AI";

    private readonly AcquisitionWorkflow _workflow;
    private readonly IAiPreviewService _service;
    private readonly IEventLog _log;
    private readonly IUiDispatcher _dispatcher;
    private IProcessedImage? _analyzedFor;
    private CancellationTokenSource? _cancel;
    private string _statusText;
    private string _modelText = "";
    private bool _isBusy;
    private IReadOnlyDictionary<string, AiCam> _cams = new Dictionary<string, AiCam>();
    private (int Width, int Height) _imageSize;
    private AiFindingRow? _selectedFinding;
    private AiOverlayMode _overlayMode = AiOverlayMode.Off; // 기본은 끔: 사용자가 켤 때만 영상 위에 그린다
    private AiOverlayVisual? _overlay;
    private string _overlayText = "";
    public AiPreviewViewModel(AcquisitionWorkflow workflow, IAiPreviewService service, IEventLog log, IUiDispatcher dispatcher)
    {
        _workflow = workflow;
        _service = service;
        _log = log;
        _dispatcher = dispatcher;
        _statusText = service.IsAvailable ? "촬영하면 분석합니다." : service.UnavailableReason;
        if (!service.IsAvailable)
        {
            _log.Write(LogCategory, "미리보기 꺼짐: " + service.UnavailableReason);
        }
    }

    /// <summary>점수가 높은 순서.</summary>
    public ObservableCollection<AiFindingRow> Findings { get; } = [];

    /// <summary>결과 창에 늘 보이는 문구.</summary>
    public string Disclaimer => DisclaimerText;

    public bool IsAvailable => _service.IsAvailable;

    /// <summary>분석 중, 추론 시간과 실행 공급자, 실패 이유 가운데 하나.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    /// <summary>화면의 한 줄: 점수가 있을 때는 모델의 기준점(0.50)을 앞에 붙인다.</summary>
    public string StatusLine => Findings.Count > 0 ? "기준점 0.50 · " + _statusText : _statusText;

    /// <summary>결과를 낸 모델 이름. 결과가 없으면 빈 문자열.</summary>
    public string ModelText { get => _modelText; private set => SetProperty(ref _modelText, value); }

    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    /// <summary>활성 지도를 볼 소견. 결과가 오면 점수가 가장 높은 소견이 골라진다.</summary>
    public AiFindingRow? SelectedFinding
    {
        get => _selectedFinding;
        set
        {
            if (SetProperty(ref _selectedFinding, value))
            {
                UpdateOverlay();
            }
        }
    }

    public AiOverlayMode OverlayMode
    {
        get => _overlayMode;
        set
        {
            if (SetProperty(ref _overlayMode, value))
            {
                OnPropertyChanged(nameof(OverlayModeIndex));
                UpdateOverlay();
            }
        }
    }

    /// <summary>화면의 고르기 상자용: 0 끔, 1 히트맵, 2 윤곽선.</summary>
    public int OverlayModeIndex
    {
        get => (int)_overlayMode;
        set
        {
            if (Enum.IsDefined((AiOverlayMode)value))
            {
                OverlayMode = (AiOverlayMode)value;
            }
        }
    }

    /// <summary>영상 위에 그릴 것. 끔이거나 지도가 없으면 null.</summary>
    public AiOverlayVisual? Overlay
    {
        get => _overlay;
        private set
        {
            if (SetProperty(ref _overlay, value))
            {
                OnPropertyChanged(nameof(ShowHeatLegend));
                OnPropertyChanged(nameof(ShowContourLegend));
                OnPropertyChanged(nameof(ShowLegendNote));
            }
        }
    }

    /// <summary>히트맵을 그리고 있을 때만 색 범례를 보인다.</summary>
    public bool ShowHeatLegend => _overlay?.Mode == AiOverlayMode.Heatmap;

    public bool ShowLegendNote => _overlay is not null;

    /// <summary>윤곽선을 그리고 있을 때만 선 범례를 보인다.</summary>
    public bool ShowContourLegend => _overlay?.Mode == AiOverlayMode.Contour;

    /// <summary>지금 무엇을 그리고 있는지, 또는 그리지 못하는 이유.</summary>
    public string OverlayText { get => _overlayText; private set => SetProperty(ref _overlayText, value); }

    /// <summary>
    /// 모델이 본 부분: 영상의 가운데 정사각형. 엔진의 acq::aiPreprocess와 같은 식이다
    /// (한 변은 짧은 변, 시작은 width / 2 - side / 2, 정수 나눗셈).
    /// </summary>
    internal static (int X, int Y, int Side) AnalyzedSquare(int width, int height)
    {
        int side = Math.Min(width, height);
        return (width / 2 - side / 2, height / 2 - side / 2, side);
    }

    private void UpdateOverlay()
    {
        if (Findings.Count == 0)
        {
            Overlay = null;
            OverlayText = "";
            return;
        }
        if (_cams.Count == 0)
        {
            Overlay = null;
            OverlayText = "모델 파일에 히트맵 출력이 없습니다(export-model.py로 다시 만들기).";
            return;
        }
        if (_overlayMode == AiOverlayMode.Off || _selectedFinding is not { } finding || !_cams.TryGetValue(finding.Label, out AiCam? cam))
        {
            Overlay = null;
            OverlayText = _overlayMode == AiOverlayMode.Off ? "" : "소견을 누르면 모델이 본 곳을 보입니다.";
            return;
        }
        (int x, int y, int side) = AnalyzedSquare(_imageSize.Width, _imageSize.Height);
        float[] evidence = CamMath.PositiveEvidence(cam.Values);
        Overlay = new AiOverlayVisual(_overlayMode, finding.Label, cam.Width, cam.Height, evidence, x, y, side,
            CamMath.Strength(finding.Score));
        OverlayText = !evidence.Any(value => value > 0)
            ? $"{finding.Label}: 이 소견 쪽으로 본 곳이 없어 그릴 것이 없습니다."
            : finding.Score < CamMath.OperatingPoint
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{finding.Label}: 점수({finding.Score:0.00})가 기준점보다 낮아 옅게 그립니다. 병변 위치가 아닙니다.")
            : $"{finding.Label}: 모델이 이 소견 쪽으로 본 곳. 병변 위치가 아닙니다.";
    }
    /// <summary>가장 최근에 시작한 분석. 시험이 끝나기를 기다릴 때 쓴다.</summary>
    internal Task LastAnalysis { get; private set; } = Task.CompletedTask;

    /// <summary>워크플로우가 바뀔 때마다 UI 스레드에서 불린다.</summary>
    internal void Refresh()
    {
        IProcessedImage? image = _workflow.CurrentImage;
        if (ReferenceEquals(image, _analyzedFor))
        {
            return;
        }
        _analyzedFor = image;
        _cancel?.Cancel();
        _cancel = null;
        ClearResult();
        ModelText = "";
        IsBusy = false;
        if (!_service.IsAvailable)
        {
            return; // 문구는 생성자에서 정했다
        }
        if (image is null)
        {
            StatusText = "촬영하면 분석합니다.";
            return;
        }
        var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsBusy = true;
        StatusText = "분석 중…";
        LastAnalysis = AnalyzeAsync(image, cancel.Token);
    }

    private async Task AnalyzeAsync(IProcessedImage image, CancellationToken cancellationToken)
    {
        try
        {
            AiResult result = await _service.AnalyzeAsync(image, cancellationToken).ConfigureAwait(false);
            _log.Write(LogCategory, $"추론 {result.InferenceMilliseconds:0} ms ({result.Provider}), {result.ModelName}");
            _dispatcher.Post(() => Show(image, result));
        }
        catch (OperationCanceledException)
        {
            // 새 영상이 와서 그만뒀다.
        }
        catch (ObjectDisposedException)
        {
            // 분석하는 사이 영상이 버려졌다(다시 처리, 다음 검사).
        }
        catch (Exception e)
        {
            // 추론 실패는 여기서 끝낸다. 촬영 흐름으로 올리지 않는다.
            _log.Write(LogCategory, "추론 실패: " + e.Message);
            _dispatcher.Post(() => ShowFailure(image, e.Message));
        }
    }

    private void Show(IProcessedImage image, AiResult result)
    {
        if (!ReferenceEquals(image, _analyzedFor))
        {
            return; // 그 사이 다른 영상으로 바뀌었다
        }
        ClearResult();
        foreach (AiFinding finding in result.Findings.OrderByDescending(f => f.Score))
        {
            Findings.Add(new AiFindingRow(finding.Label, finding.Score));
        }
        _cams = result.Cams;
        _imageSize = (image.Width, image.Height);
        _selectedFinding = null;
        SelectedFinding = Findings.FirstOrDefault();
        UpdateOverlay(); // 소견이 없거나 지도가 없을 때의 문구
        ModelText = result.ModelName;
        StatusText = $"추론 {result.InferenceMilliseconds:0} ms · {result.Provider}";
        IsBusy = false;
    }

    private void ClearResult()
    {
        _cams = new Dictionary<string, AiCam>();
        Findings.Clear();
        SelectedFinding = null;
        UpdateOverlay();
    }

    private void ShowFailure(IProcessedImage image, string message)
    {
        if (!ReferenceEquals(image, _analyzedFor))
        {
            return;
        }
        ClearResult();
        ModelText = "";
        StatusText = "분석하지 못했습니다: " + message;
        IsBusy = false;
    }
}
