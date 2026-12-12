using System.Diagnostics;
using AcqCore.App.Services;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Devices.Transport;
using AcqCore.Dicom;
using AcqCore.Simulators;
using AcqCore.Simulators.Virtual;
using Xunit.Abstractions;

namespace AcqCore.IntegrationTests;

/// <summary>
/// 내려받은 공개 흉부 영상을 원래 크기로 촬영부터 전송까지 돌리고 걸린 시간을 적는다.
/// 영상은 저장소에 없으므로(tools/Get-TestData.ps1로 받는다) 파일이 없으면 아무것도 하지 않고 지나간다.
/// </summary>
public sealed class PublicImageTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Public_chest_image_in_its_original_size_goes_from_exposure_to_PACS()
    {
        string? source = SampleData.FindSourceImage();
        if (source is null)
        {
            output.WriteLine("공개 영상이 없어 건너뜀 (tools/Get-TestData.ps1)");
            return;
        }
        string directory = Path.Combine(Path.GetTempPath(), "acqcore-tests", Guid.NewGuid().ToString("N"));
        var settings = new DeviceSettings();
        var log = new AcqCore.App.Services.EventLog();
        await using var simulator = new SimulatorHost(new SimulatorOptions
        {
            DetectorControlPort = 0,
            DetectorImagePort = 0,
            GeneratorPort = 0,
            SourceImagePath = source,
            PrepareDelay = TimeSpan.FromMilliseconds(30),
            ExposureDuration = TimeSpan.FromMilliseconds(30),
        });
        simulator.Start();
        using var pacs = new LoopbackPacs(0, []);
        using var processing = new BridgeImageProcessingService();
        await using var detector = new DetectorClient(
            () => new TcpTransport("127.0.0.1", simulator.DetectorControlPort),
            () => new TcpTransport("127.0.0.1", simulator.DetectorImagePort),
            settings);
        await using var generator = new GeneratorClient(() => new TcpTransport("127.0.0.1", simulator.GeneratorPort), settings);
        var dicom = new DicomService(new DicomSettings { Port = pacs.Port, CalledAeTitle = pacs.AeTitle, OutputDirectory = directory });
        var workflow = new AcquisitionWorkflow(detector, generator, processing, dicom, log, settings);
        try
        {
            Assert.StartsWith("공개 영상", simulator.ImageSource);
            int width = simulator.Phantom.Width;
            int height = simulator.Phantom.Height;
            output.WriteLine($"영상 {width}×{height} ({width * height * 2 / 1048576.0:0.0} MB)");

            await workflow.ConnectAsync();
            var watch = Stopwatch.StartNew();
            Assert.True(await workflow.CalibrateDarkAsync(2), Dump());
            simulator.ObjectPresent = false;
            Assert.True(await workflow.CalibrateFlatAsync(2, 80, 10), Dump());
            simulator.ObjectPresent = true;
            output.WriteLine($"보정(다크 2장, 플랫 2장, 불량 화소 지도): {watch.ElapsedMilliseconds} ms");

            Assert.True(workflow.SelectStudy(new StudyItem("ACC-PUB", "ID-PUB", "TEST^PUBLIC", "CHEST", "PA", 110, 10)));
            await workflow.PrepareAsync();
            watch.Restart();
            await workflow.ExposeAsync(110, 10);
            Assert.True(workflow.State == WorkflowState.Review, Dump());
            output.WriteLine($"촬영 단추부터 검토까지: {watch.ElapsedMilliseconds} ms");
            IProcessedImage image = workflow.CurrentImage!;
            Assert.Equal((width, height), (image.Width, image.Height));
            Assert.Equal(["offset", "gain", "defect", "denoise", "enhance"], image.StageTimes.Select(t => t.Name));
            output.WriteLine("단계별: " + string.Join(", ", image.StageTimes.Select(t => $"{t.Name} {t.Milliseconds:0} ms")));

            watch.Restart();
            await workflow.SendAsync(image.AutoWindow() with { Invert = true });
            Assert.True(workflow.State == WorkflowState.Done, Dump());
            output.WriteLine($"DX 저장과 C-STORE: {watch.ElapsedMilliseconds} ms");
            FellowOakDicom.DicomDataset received = Assert.Single(pacs.Received);
            Assert.Equal(width, received.GetSingleValue<ushort>(FellowOakDicom.DicomTag.Columns));
            Assert.Equal(height, received.GetSingleValue<ushort>(FellowOakDicom.DicomTag.Rows));
        }
        finally
        {
            workflow.NextStudy();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }

        string Dump() => $"상태 {workflow.State}, 이유 '{workflow.FaultReason}'\n" + string.Join("\n", log.Entries);
    }
}
