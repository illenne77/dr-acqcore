using AcqCore.Ai;

namespace AcqCore.App.Services;

/// <summary>AI 미리보기 설정. 모델 파일은 저장소에 없고 tools/export-model.py가 만든다.</summary>
public sealed record AiSettings
{
    public const string ModelFileName = "chest-nih.onnx";

    /// <summary>모델 파일 경로. 비어 있으면 AI 미리보기를 끈다.</summary>
    public string ModelPath { get; init; } = "";

    /// <summary>
    /// 실행 파일 옆의 models 폴더를 먼저 보고, 없으면 위 폴더로 올라가며 testdata\downloaded를 찾는다
    /// (저장소에서 바로 실행할 때). 못 찾으면 빈 경로다.
    /// </summary>
    public static AiSettings Locate(string baseDirectory)
    {
        string beside = Path.Combine(baseDirectory, "models", ModelFileName);
        if (File.Exists(beside))
        {
            return new AiSettings { ModelPath = beside };
        }
        for (DirectoryInfo? dir = new(baseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "testdata", "downloaded", ModelFileName);
            if (File.Exists(candidate))
            {
                return new AiSettings { ModelPath = candidate };
            }
        }
        return new AiSettings();
    }
}

/// <summary>
/// 처리한 영상으로 흉부 분류 모델을 돌린다. 결과는 참고용 미리보기이고 진단이 아니다.
/// 촬영 흐름과 따로 돈다. 실패는 AiException으로 알리고, 워크플로우는 이 서비스를 모른다.
/// </summary>
public interface IAiPreviewService
{
    /// <summary>모델 파일이 있어 추론을 시도할 수 있는지.</summary>
    bool IsAvailable { get; }

    /// <summary>쓸 수 없을 때 화면에 보일 이유.</summary>
    string UnavailableReason { get; }

    /// <summary>
    /// 전처리(엔진)와 추론(ONNX Runtime)을 작업 스레드에서 한다.
    /// 그 사이 영상이 버려지면 ObjectDisposedException, 그 밖의 실패는 AiException.
    /// </summary>
    Task<AiResult> AnalyzeAsync(IProcessedImage image, CancellationToken cancellationToken);
}

public sealed class OnnxAiPreviewService : IAiPreviewService, IDisposable
{
    private readonly AiSettings _settings;
    private readonly Lazy<ChestClassifier> _classifier;

    public OnnxAiPreviewService(AiSettings settings)
    {
        _settings = settings;
        // 모델은 처음 쓸 때 작업 스레드에서 읽는다. 앱 시동을 늦추지 않는다.
        _classifier = new Lazy<ChestClassifier>(() => ChestClassifier.Load(_settings.ModelPath));
    }

    public bool IsAvailable => _settings.ModelPath.Length > 0 && File.Exists(_settings.ModelPath);

    public string UnavailableReason => IsAvailable
        ? ""
        : "모델 파일이 없습니다. tools/export-model.py로 만들면 켜집니다.";

    public Task<AiResult> AnalyzeAsync(IProcessedImage image, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
        {
            throw new AiException(UnavailableReason);
        }
        return Task.Run(() =>
        {
            ChestClassifier classifier = _classifier.Value;
            cancellationToken.ThrowIfCancellationRequested();

            // 모델은 뼈가 밝은 표시 영상으로 학습됐다. 처리 영상은 공기가 밝으므로
            // 자동 창(1%~99%)을 [-1024, 1024]로 펴고 뒤집는다. 화면의 창 조절과는 상관없다.
            WindowSetting window = image.AutoWindow();
            double low = window.Center - window.Width / 2.0;
            double high = window.Center + window.Width / 2.0;
            float[] input = image.ToAiInput(classifier.InputSize, low, high, invert: true);

            cancellationToken.ThrowIfCancellationRequested();
            return classifier.Run(input);
        }, cancellationToken);
    }

    public void Dispose()
    {
        if (_classifier.IsValueCreated)
        {
            _classifier.Value.Dispose();
        }
    }
}
