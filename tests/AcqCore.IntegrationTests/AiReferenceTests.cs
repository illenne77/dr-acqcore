using System.Text.Json;
using AcqBridge;
using AcqCore.Ai;
using AcqCore.App.Services;
using AcqCore.Dicom;
using Xunit.Abstractions;

namespace AcqCore.IntegrationTests;

/// <summary>
/// M4 완료 조건: 기준 영상의 점수가 PyTorch 결과와 허용 오차 안.
/// 전처리는 엔진(브리지 경유), 추론은 ONNX Runtime으로 하고, tools/export-model.py가 적어 둔 PyTorch 점수와 견준다.
/// 모델과 영상은 저장소에 없으므로 없으면 아무것도 하지 않고 지나간다.
/// </summary>
public sealed class AiReferenceTests(ITestOutputHelper output)
{
    // PyTorch 쪽 전처리는 Python의 OpenCV, 이쪽은 엔진의 OpenCV라 줄이기 결과가 조금 다를 수 있다.
    private const float Tolerance = 0.001f;
    // 활성 지도는 점수로 눌리기 전의 값이다. 값 범위(약 2.7)의 0.1% 안쪽으로 둔다. 이 PC에서 잰 차는 0.00001이었다.
    private const float CamTolerance = 0.002f;

    private static string? FindUp(params string[] parts)
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    [Fact]
    public void Reference_image_scores_match_PyTorch_within_tolerance()
    {
        string? model = FindUp("testdata", "downloaded", AiSettings.ModelFileName);
        string? image = FindUp("testdata", "downloaded", "chest.dcm");
        string? reference = FindUp("tools", "ai-reference.json");
        Assert.NotNull(reference); // 이 파일은 저장소에 있다
        if (model is null || image is null)
        {
            output.WriteLine("모델이나 공개 영상이 없어 건너뜀 (tools/Get-TestData.ps1, tools/export-model.py)");
            return;
        }
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(reference));
        Dictionary<string, float> expected = json.RootElement.GetProperty("pytorchScores")
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetSingle());

        // 기준 영상: 원래 값 범위 전체를 [-1024, 1024]로, MONOCHROME1이면 뒤집어 뼈가 밝게.
        DicomPixelReader.Gray16Image source = DicomPixelReader.ReadGray16(image);
        double maxValue = (1 << source.BitsStored) - 1;
        using ManagedImage managed = ManagedImage.FromPixels(source.Pixels, source.Width, source.Height);
        using ChestClassifier classifier = ChestClassifier.Load(model);
        float[] input = managed.ToAiInput(classifier.InputSize, 0, maxValue, source.IsMonochrome1);

        AiResult result = classifier.Run(input);

        Assert.Equal(expected.Count, result.Findings.Count);
        float worst = 0;
        foreach (AiFinding finding in result.Findings)
        {
            float difference = Math.Abs(finding.Score - expected[finding.Label]);
            worst = Math.Max(worst, difference);
            output.WriteLine($"{finding.Label,-20} onnx {finding.Score:0.0000}  pytorch {expected[finding.Label]:0.0000}  차 {difference:0.00000}");
            Assert.True(difference <= Tolerance, $"{finding.Label}: {finding.Score} vs {expected[finding.Label]}");
        }
        output.WriteLine($"가장 큰 차 {worst:0.000000} (허용 {Tolerance}), 추론 {result.InferenceMilliseconds:0.0} ms");

        // M6: 활성 지도도 PyTorch로 계산한 값과 견준다. 기준은 점수가 가장 높은 소견의 지도 하나다.
        if (!classifier.HasCam)
        {
            output.WriteLine("예전 모델 파일이라 활성 지도 출력이 없음. tools/export-model.py로 다시 만들면 확인한다.");
            return;
        }
        JsonElement camReference = json.RootElement.GetProperty("cam");
        string camLabel = camReference.GetProperty("referenceLabel").GetString()!;
        float[] expectedMap = camReference.GetProperty("pytorchMap").EnumerateArray().Select(v => v.GetSingle()).ToArray();
        AiCam cam = result.Cams[camLabel];
        Assert.Equal(expectedMap.Length, cam.Values.Length);
        float worstCam = 0;
        for (int k = 0; k < expectedMap.Length; k++)
        {
            worstCam = Math.Max(worstCam, Math.Abs(cam.Values[k] - expectedMap[k]));
        }
        float range = expectedMap.Max() - expectedMap.Min();
        output.WriteLine($"활성 지도 {camLabel}: 가장 큰 차 {worstCam:0.00000} (허용 {CamTolerance}), 값 범위 {expectedMap.Min():0.000}~{expectedMap.Max():0.000}");
        Assert.True(worstCam <= CamTolerance, $"{camLabel} 활성 지도: 차 {worstCam}");
        Assert.True(range > 100 * CamTolerance); // 허용 오차가 지도의 값 범위에 견줘 충분히 작다
    }

    [Fact]
    public async Task Service_analyzes_a_processed_image_and_times_the_inference()
    {
        string? model = FindUp("testdata", "downloaded", AiSettings.ModelFileName);
        string? image = FindUp("testdata", "downloaded", "chest.dcm");
        if (model is null || image is null)
        {
            output.WriteLine("모델이나 공개 영상이 없어 건너뜀");
            return;
        }
        DicomPixelReader.Gray16Image source = DicomPixelReader.ReadGray16(image);
        using var processing = new BridgeImageProcessingService();
        using var service = new OnnxAiPreviewService(new AiSettings { ModelPath = model });
        var frame = new AcqCore.Devices.RawFrame(source.Width, source.Height, source.Pixels, 1, default);
        using IProcessedImage processed = await processing.ProcessAsync(frame, ProcessingOptions.None, CancellationToken.None);

        var times = new List<double>();
        for (int i = 0; i < 6; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            AiResult result = await service.AnalyzeAsync(processed, CancellationToken.None);
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(14, result.Findings.Count);
            output.WriteLine($"{i + 1}회: 전처리+추론 {watch.Elapsed.TotalMilliseconds:0} ms (추론만 {result.InferenceMilliseconds:0} ms)");
        }
        output.WriteLine($"첫 회(모델 읽기 포함) {times[0]:0} ms, 그 뒤 중앙값 {times.Skip(1).Order().ElementAt(2):0} ms");
    }

    [Fact]
    public async Task Service_without_a_model_reports_unavailable_and_fails_softly()
    {
        using var service = new OnnxAiPreviewService(new AiSettings());
        Assert.False(service.IsAvailable);
        Assert.Contains("모델 파일이 없습니다", service.UnavailableReason);
        using var processing = new BridgeImageProcessingService();
        using IProcessedImage processed = await processing.ProcessAsync(
            new AcqCore.Devices.RawFrame(8, 8, new ushort[64], 1, default), ProcessingOptions.None, CancellationToken.None);
        await Assert.ThrowsAsync<AiException>(() => service.AnalyzeAsync(processed, CancellationToken.None));
    }
}