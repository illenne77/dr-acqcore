using System.Collections.ObjectModel;
using AcqCore.Ai;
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
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>결과를 낸 모델 이름. 결과가 없으면 빈 문자열.</summary>
    public string ModelText { get => _modelText; private set => SetProperty(ref _modelText, value); }

    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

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
        Findings.Clear();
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
        Findings.Clear();
        foreach (AiFinding finding in result.Findings.OrderByDescending(f => f.Score))
        {
            Findings.Add(new AiFindingRow(finding.Label, finding.Score));
        }
        ModelText = result.ModelName;
        StatusText = $"추론 {result.InferenceMilliseconds:0} ms · {result.Provider}";
        IsBusy = false;
    }

    private void ShowFailure(IProcessedImage image, string message)
    {
        if (!ReferenceEquals(image, _analyzedFor))
        {
            return;
        }
        Findings.Clear();
        ModelText = "";
        StatusText = "분석하지 못했습니다: " + message;
        IsBusy = false;
    }
}
