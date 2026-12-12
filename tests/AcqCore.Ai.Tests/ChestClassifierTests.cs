using Xunit.Abstractions;

namespace AcqCore.Ai.Tests;

/// <summary>
/// 모델 파일은 저장소에 없다(tools/export-model.py가 testdata/downloaded에 만든다).
/// 파일이 필요한 시험은 없으면 아무것도 하지 않고 지나간다.
/// </summary>
public sealed class ChestClassifierTests(ITestOutputHelper output)
{
    internal static string? FindModel()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "testdata", "downloaded", "chest-nih.onnx");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    [Fact]
    public void Missing_model_file_is_an_AiException()
    {
        var error = Assert.Throws<AiException>(() => ChestClassifier.Load(Path.Combine(Path.GetTempPath(), "no-such-model.onnx")));
        Assert.Contains("모델 파일이 없습니다", error.Message);
    }

    [Fact]
    public void File_that_is_not_a_model_is_an_AiException()
    {
        string path = Path.Combine(Path.GetTempPath(), $"acqcore-{Guid.NewGuid():N}.onnx");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]);
        try
        {
            Assert.Throws<AiException>(() => ChestClassifier.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Model_reports_its_name_input_size_and_fourteen_findings()
    {
        if (FindModel() is not { } path)
        {
            output.WriteLine("모델 파일이 없어 건너뜀 (tools/export-model.py)");
            return;
        }
        using ChestClassifier classifier = ChestClassifier.Load(path);

        Assert.Equal(224, classifier.InputSize);
        Assert.Contains("densenet121-res224-nih", classifier.ModelName);
        Assert.Equal(18, classifier.Labels.Count);
        Assert.Equal(14, classifier.Labels.Count(label => label.Length > 0));
        Assert.Contains("Cardiomegaly", classifier.Labels);
    }

    [Fact]
    public void Run_returns_a_score_between_0_and_1_for_each_named_finding()
    {
        if (FindModel() is not { } path)
        {
            output.WriteLine("모델 파일이 없어 건너뜀 (tools/export-model.py)");
            return;
        }
        using ChestClassifier classifier = ChestClassifier.Load(path);
        var input = new float[224 * 224]; // 값 0: 중간 밝기의 고른 영상

        AiResult first = classifier.Run(input);
        AiResult second = classifier.Run(input);

        Assert.Equal(14, first.Findings.Count);
        Assert.All(first.Findings, finding => Assert.InRange(finding.Score, 0f, 1f));
        Assert.Equal("CPU", first.Provider);
        Assert.True(first.InferenceMilliseconds > 0);
        // 같은 입력이면 같은 점수다.
        Assert.Equal(first.Findings.Select(f => f.Score), second.Findings.Select(f => f.Score));
        output.WriteLine($"추론 {first.InferenceMilliseconds:0.0} ms, 다시 {second.InferenceMilliseconds:0.0} ms");
    }

    [Fact]
    public void Run_returns_a_seven_by_seven_activation_map_for_each_named_finding()
    {
        if (FindModel() is not { } path)
        {
            output.WriteLine("모델 파일이 없어 건너뜀 (tools/export-model.py)");
            return;
        }
        using ChestClassifier classifier = ChestClassifier.Load(path);
        if (!classifier.HasCam)
        {
            output.WriteLine("예전 모델 파일이라 활성 지도 출력이 없음. tools/export-model.py로 다시 만들면 확인한다.");
            return;
        }
        var input = new float[224 * 224];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (i % 224 - 112) * 8f; // 왼쪽이 어둡고 오른쪽이 밝은 영상
        }

        AiResult result = classifier.Run(input);

        Assert.Equal(result.Findings.Select(f => f.Label).Order(), result.Cams.Keys.Order());
        Assert.All(result.Cams.Values, cam =>
        {
            Assert.Equal((7, 7, 49), (cam.Width, cam.Height, cam.Values.Length));
            Assert.All(cam.Values, v => Assert.True(float.IsFinite(v)));
        });
        // 지도는 소견마다 다르다(같은 배열을 나눠 쓰지 않는다).
        Assert.NotEqual(result.Cams["Cardiomegaly"].Values, result.Cams["Mass"].Values);
        Assert.NotSame(result.Cams["Cardiomegaly"].Values, result.Cams["Mass"].Values);
    }

    [Fact]
    public void Run_rejects_an_input_of_the_wrong_length()
    {
        if (FindModel() is not { } path)
        {
            output.WriteLine("모델 파일이 없어 건너뜀 (tools/export-model.py)");
            return;
        }
        using ChestClassifier classifier = ChestClassifier.Load(path);
        Assert.Throws<ArgumentException>(() => classifier.Run(new float[10]));
        Assert.Throws<ArgumentNullException>(() => classifier.Run(null!));
    }
}