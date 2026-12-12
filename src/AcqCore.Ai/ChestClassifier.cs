using System.Diagnostics;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace AcqCore.Ai;

/// <summary>소견 하나의 점수. 0.5가 모델의 기준점이고, 높을수록 그 소견 쪽이다. 진단이 아니다.</summary>
public sealed record AiFinding(string Label, float Score);

/// <summary>
/// 소견 하나의 활성 지도(class activation map). 모델 입력(가운데 정사각형)을 Width × Height 칸으로 나눈 격자이고,
/// 값은 그 칸이 이 소견의 점수를 올리는 쪽(큰 값)인지 내리는 쪽(작은 값)인지다. 행 순서로 담는다.
/// 모델이 본 곳을 보여 줄 뿐이고, 병변의 위치를 뜻하지 않는다.
/// </summary>
public sealed record AiCam(int Width, int Height, float[] Values);

/// <summary>추론 한 번의 결과.</summary>
public sealed record AiResult(string ModelName, string Provider, IReadOnlyList<AiFinding> Findings, double InferenceMilliseconds)
{
    /// <summary>소견 이름별 활성 지도. 모델 파일에 그 출력이 없으면 비어 있다.</summary>
    public IReadOnlyDictionary<string, AiCam> Cams { get; init; } = new Dictionary<string, AiCam>();
}

/// <summary>모델 파일을 읽지 못하거나 추론이 실패했을 때.</summary>
public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 흉부 X-ray 분류 모델(ONNX)을 읽어 추론한다. 실행 공급자는 CPU다.
/// 모델 파일은 tools/export-model.py가 만든다. 소견 이름과 모델 이름은 그 스크립트가 넣은 ONNX 메타데이터에서 읽는다.
/// 입력은 1×1×N×N float(값 범위 [-1024, 1024])이고, 전처리는 엔진의 acq::aiPreprocess가 한다.
/// 객체 하나를 여러 스레드에서 동시에 써도 된다(ONNX Runtime의 Run은 스레드에 안전하다).
/// </summary>
public sealed class ChestClassifier : IDisposable
{
    public const string ProviderName = "CPU";
    private const string ModelKey = "acqcore.model";
    private const string LabelsKey = "acqcore.labels";
    private const string ScoresOutput = "scores";
    private const string CamOutput = "cam";

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly string[] _outputNames;
    private readonly string[] _labels;

    private ChestClassifier(InferenceSession session, string modelName, string[] labels, int inputSize)
    {
        _session = session;
        _inputName = session.InputNames[0];
        _outputName = session.OutputNames.Contains(ScoresOutput) ? ScoresOutput : session.OutputNames[0];
        HasCam = session.OutputNames.Contains(CamOutput);
        _outputNames = HasCam ? [_outputName, CamOutput] : [_outputName];
        _labels = labels;
        ModelName = modelName;
        InputSize = inputSize;
    }

    /// <summary>화면에 보일 모델 이름.</summary>
    public string ModelName { get; }

    /// <summary>모델 파일에 활성 지도 출력(cam)이 있는지. 없으면 점수만 낸다.</summary>
    public bool HasCam { get; }

    /// <summary>입력 한 변의 화소 수(224).</summary>
    public int InputSize { get; }

    /// <summary>모델 출력 순서의 소견 이름. 학습되지 않은 출력은 빈 문자열이다.</summary>
    public IReadOnlyList<string> Labels => _labels;

    public static ChestClassifier Load(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new AiException($"모델 파일이 없습니다: {modelPath}");
        }
        InferenceSession? session = null;
        try
        {
            using var options = new SessionOptions();
            session = new InferenceSession(modelPath, options);
            Dictionary<string, string> metadata = session.ModelMetadata.CustomMetadataMap;
            if (!metadata.TryGetValue(LabelsKey, out string? labelsJson) ||
                JsonSerializer.Deserialize<string[]>(labelsJson) is not { Length: > 0 } labels)
            {
                throw new AiException("모델 파일에 소견 이름(acqcore.labels)이 없습니다. tools/export-model.py로 만든 파일이 아닙니다.");
            }
            string modelName = metadata.TryGetValue(ModelKey, out string? name) ? name : Path.GetFileNameWithoutExtension(modelPath);

            int[] shape = session.InputMetadata[session.InputNames[0]].Dimensions;
            if (shape.Length != 4 || shape[1] != 1 || shape[2] < 1 || shape[2] != shape[3])
            {
                throw new AiException("모델 입력이 1×1×N×N 꼴이 아닙니다.");
            }
            var classifier = new ChestClassifier(session, modelName, labels, shape[2]);
            session = null; // 소유권을 넘겼다
            return classifier;
        }
        catch (OnnxRuntimeException e)
        {
            throw new AiException("모델 파일을 읽지 못했습니다: " + e.Message, e);
        }
        catch (JsonException e)
        {
            throw new AiException("모델 파일의 소견 이름을 읽지 못했습니다.", e);
        }
        finally
        {
            session?.Dispose();
        }
    }

    /// <summary>
    /// 전처리한 입력(InputSize × InputSize개, 행 순서)으로 추론한다.
    /// 배열 위에 바로 텐서를 만들기 때문에 입력을 복사하지 않는다. 호출 동안 배열을 바꾸지 않는다.
    /// </summary>
    public AiResult Run(float[] input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length != InputSize * InputSize)
        {
            throw new ArgumentException($"입력 길이가 {InputSize}×{InputSize}와 다릅니다.", nameof(input));
        }
        try
        {
            long started = Stopwatch.GetTimestamp();
            using OrtValue tensor = OrtValue.CreateTensorValueFromMemory(input, [1, 1, InputSize, InputSize]);
            using var runOptions = new RunOptions();
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(
                runOptions, new Dictionary<string, OrtValue> { [_inputName] = tensor }, _outputNames);
            ReadOnlySpan<float> scores = outputs[0].GetTensorDataAsSpan<float>();
            if (scores.Length != _labels.Length)
            {
                throw new AiException($"모델 출력이 {scores.Length}개인데 소견 이름은 {_labels.Length}개입니다.");
            }
            var findings = new List<AiFinding>(_labels.Length);
            for (int i = 0; i < _labels.Length; i++)
            {
                if (_labels[i].Length > 0) // 학습되지 않은 출력은 버린다
                {
                    findings.Add(new AiFinding(_labels[i], scores[i]));
                }
            }
            IReadOnlyDictionary<string, AiCam> cams = HasCam ? ReadCams(outputs[1]) : new Dictionary<string, AiCam>();
            return new AiResult(ModelName, ProviderName, findings, Stopwatch.GetElapsedTime(started).TotalMilliseconds) { Cams = cams };
        }
        catch (OnnxRuntimeException e)
        {
            throw new AiException("추론에 실패했습니다: " + e.Message, e);
        }
    }

    /// <summary>cam 출력(1 × 출력 수 × 세로 × 가로)에서 이름이 있는 소견의 지도를 복사해 낸다.</summary>
    private Dictionary<string, AiCam> ReadCams(OrtValue value)
    {
        long[] shape = value.GetTensorTypeAndShape().Shape;
        if (shape.Length != 4 || shape[0] != 1 || shape[1] != _labels.Length || shape[2] < 1 || shape[3] < 1)
        {
            throw new AiException("모델의 활성 지도 출력이 1×(출력 수)×세로×가로 꼴이 아닙니다.");
        }
        int height = (int)shape[2];
        int width = (int)shape[3];
        ReadOnlySpan<float> all = value.GetTensorDataAsSpan<float>();
        var cams = new Dictionary<string, AiCam>(_labels.Length);
        for (int i = 0; i < _labels.Length; i++)
        {
            if (_labels[i].Length > 0)
            {
                cams[_labels[i]] = new AiCam(width, height, all.Slice(i * width * height, width * height).ToArray());
            }
        }
        return cams;
    }

    public void Dispose() => _session.Dispose();
}
