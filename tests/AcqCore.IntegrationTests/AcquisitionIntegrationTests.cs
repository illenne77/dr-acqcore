using AcqCore.App.Services;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Dicom;
using AcqCore.Devices.Transport;
using AcqCore.Simulators.Virtual;

namespace AcqCore.IntegrationTests;

/// <summary>
/// 가상 장비를 프로세스 안에 띄우고(창 없음), 실제 TCP 클라이언트와 실제 엔진(브리지)으로 촬영 흐름을 끝까지 돌린다.
/// </summary>
public sealed class AcquisitionIntegrationTests : IAsyncLifetime
{
    private const int ImageSize = 256;
    private static readonly StudyItem Study = new("ACC-INT", "ID-INT", "TEST^INTEGRATION", "CHEST", "PA", 110, 10);

    private readonly SimulatorHost _simulator = new(new SimulatorOptions
    {
        DetectorControlPort = 0,
        DetectorImagePort = 0,
        GeneratorPort = 0,
        ImageWidth = ImageSize,
        ImageHeight = ImageSize,
        PrepareDelay = TimeSpan.FromMilliseconds(30),
        ExposureDuration = TimeSpan.FromMilliseconds(30),
    });

    private readonly DeviceSettings _settings = new()
    {
        ResponseTimeout = TimeSpan.FromMilliseconds(250),
        MaxRetries = 1,
        ReadyTimeout = TimeSpan.FromSeconds(3),
        ExposureTimeout = TimeSpan.FromSeconds(3),
        ImageTimeout = TimeSpan.FromSeconds(3),
        ConnectAttempts = 2,
        ReconnectDelay = TimeSpan.FromMilliseconds(50),
    };

    private readonly EventLog _log = new();
    private BridgeImageProcessingService _processing = null!;
    private DetectorClient _detector = null!;
    private GeneratorClient _generator = null!;
    private AcquisitionWorkflow _workflow = null!;
    private LoopbackPacs _pacs = null!;
    private DicomService _dicom = null!;
    private string _outputDirectory = "";

    private static readonly WorklistEntry PacsEntry = new()
    {
        AccessionNumber = "ACC-WL1",
        PatientId = "ID-WL1",
        PatientName = "TEST^WORKLIST",
        PatientBirthDate = "19750505",
        PatientSex = "F",
        StudyInstanceUid = "1.2.826.0.1.3680043.8.498.77",
        ProcedureDescription = "CHEST LAT",
    };

    public Task InitializeAsync()
    {
        _simulator.Start();
        _processing = new BridgeImageProcessingService();
        _detector = new DetectorClient(
            () => new TcpTransport("127.0.0.1", _simulator.DetectorControlPort),
            () => new TcpTransport("127.0.0.1", _simulator.DetectorImagePort),
            _settings);
        _generator = new GeneratorClient(() => new TcpTransport("127.0.0.1", _simulator.GeneratorPort), _settings);
        _outputDirectory = Path.Combine(Path.GetTempPath(), "acqcore-tests", Guid.NewGuid().ToString("N"));
        _pacs = new LoopbackPacs(0, [PacsEntry]);
        _dicom = new DicomService(new DicomSettings
        {
            Port = _pacs.Port,
            CalledAeTitle = _pacs.AeTitle,
            OutputDirectory = _outputDirectory,
        });
        _workflow = new AcquisitionWorkflow(_detector, _generator, _processing, _dicom, _log, _settings);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _workflow.CancelStudy();
        await _detector.DisposeAsync();
        await _generator.DisposeAsync();
        _processing.Dispose();
        await _simulator.DisposeAsync();
        _pacs.Dispose();
        if (Directory.Exists(_outputDirectory))
        {
            Directory.Delete(_outputDirectory, true);
        }
    }

    private async Task ToReadyAsync()
    {
        await _workflow.ConnectAsync();
        Assert.Equal(WorkflowState.Idle, _workflow.State);
        Assert.True(_workflow.SelectStudy(Study));
        await _workflow.PrepareAsync();
        Assert.True(_workflow.State == WorkflowState.Ready, Dump());
    }

    private string Dump() => $"상태 {_workflow.State}, 이유 '{_workflow.FaultReason}'\n" + string.Join("\n", _log.Entries);

    private async Task WaitForStateAsync(WorkflowState expected)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (_workflow.State != expected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.True(_workflow.State == expected, Dump());
    }

    [Fact]
    public async Task One_expose_command_receives_and_processes_an_image()
    {
        await ToReadyAsync();
        Assert.True(_processing.HasDark); // 준비 단계에서 다크 프레임을 받아 둔다

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        IProcessedImage image = _workflow.CurrentImage!;
        Assert.Equal(ImageSize, image.Width);
        Assert.Equal(ImageSize, image.Height);
        // 플랫과 불량 화소 지도가 없으니 게인·불량 화소 단계는 켜져 있어도 건너뛴다.
        Assert.Equal(["offset", "denoise", "enhance"], image.StageTimes.Select(t => t.Name));
        Assert.Equal((110, 10), _simulator.Technique);

        // 처리된 영상을 8비트로 그리면 팬텀의 밝은 곳(공기)이 어두운 곳(척추)보다 밝다.
        var pixels = new byte[ImageSize * ImageSize];
        WindowSetting window = image.AutoWindow();
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            Assert.True(image.RenderTo(pin.AddrOfPinnedObject(), ImageSize, window));
        }
        finally
        {
            pin.Free();
        }
        // 플랫이 없어 게인 보정을 건너뛰므로 가장자리가 어두워지지만, 공기와 척추의 대비는 남는다.
        int corner = pixels[0];
        int center = pixels[(ImageSize / 2) * ImageSize + ImageSize / 2];
        Assert.True(corner > center + 50, $"모서리(공기) {corner}, 가운데(척추) {center}");
    }

    [Fact]
    public async Task Retake_produces_a_second_image()
    {
        await ToReadyAsync();
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        IProcessedImage first = _workflow.CurrentImage!;

        Assert.True(_workflow.Retake());
        await _workflow.ExposeAsync(90, 20);

        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        Assert.NotSame(first, _workflow.CurrentImage);
        Assert.Equal((90, 20), _simulator.Technique);
    }

    [Fact]
    public async Task Injected_interlock_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.InjectInterlockOnNextExposure();

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("인터록", _workflow.FaultReason);
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Injected_image_drop_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.InjectImageDropOnNextTransfer();

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("영상 전송이 중간에 끊겼습니다", _workflow.FaultReason);
        Assert.Null(_workflow.CurrentImage);
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Injected_slow_response_goes_to_Fault_and_recovers()
    {
        await ToReadyAsync();
        _simulator.StallResponses(TimeSpan.FromSeconds(1.5)); // 응답 시간 초과(250 ms × 2회)보다 길다

        await _workflow.ExposeAsync(110, 10);

        Assert.True(_workflow.State == WorkflowState.Fault, Dump());
        Assert.Contains("응답하지 않습니다", _workflow.FaultReason);

        await Task.Delay(TimeSpan.FromSeconds(1.8)); // 지연이 끝나기를 기다린다
        await RecoverAndShootAsync();
    }

    [Fact]
    public async Task Simulator_shutdown_is_detected_as_a_fault()
    {
        await ToReadyAsync();

        await _simulator.DisposeAsync();

        await WaitForStateAsync(WorkflowState.Fault);
        Assert.Contains("끊겼습니다", _workflow.FaultReason);

        // 장비가 없으면 확인해도 Fault에 머문다.
        await _workflow.AcknowledgeFaultAsync();
        Assert.Equal(WorkflowState.Fault, _workflow.State);
    }

    /// <summary>오류를 확인해 Idle로 돌아온 뒤, 처음부터 다시 촬영이 되는지 본다.</summary>
    private async Task RecoverAndShootAsync()
    {
        await _workflow.AcknowledgeFaultAsync();
        Assert.True(_workflow.State == WorkflowState.Idle, Dump());
        Assert.Null(_workflow.CurrentStudy);

        Assert.True(_workflow.SelectStudy(Study));
        await _workflow.PrepareAsync();
        Assert.True(_workflow.State == WorkflowState.Ready, Dump());
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        Assert.NotNull(_workflow.CurrentImage);
    }
    // ---- M3: DICOM 저장·전송, 워크리스트, 보정 ----

    [Fact]
    public async Task Send_saves_a_DX_file_and_the_PACS_receives_it()
    {
        await ToReadyAsync();
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        WindowSetting window = _workflow.CurrentImage!.AutoWindow() with { Invert = true };

        await _workflow.SendAsync(window);

        Assert.True(_workflow.State == WorkflowState.Done, Dump());
        string path = Assert.Single(Directory.GetFiles(_outputDirectory, "*.dcm"));
        FellowOakDicom.DicomDataset received = Assert.Single(_pacs.Received);
        Assert.Equal("ACC-INT", received.GetString(FellowOakDicom.DicomTag.AccessionNumber));
        Assert.Equal("TEST^INTEGRATION", received.GetString(FellowOakDicom.DicomTag.PatientName));
        Assert.Equal(ImageSize, received.GetSingleValue<ushort>(FellowOakDicom.DicomTag.Rows));
        Assert.Equal(110.0, received.GetSingleValue<double>(FellowOakDicom.DicomTag.KVP));
        Assert.Equal(-1, received.GetSingleValue<short>(FellowOakDicom.DicomTag.PixelIntensityRelationshipSign));
        Assert.Equal("offset, denoise, enhance", received.GetString(FellowOakDicom.DicomTag.DerivationDescription));
        Assert.Equal(0, _workflow.PendingSendCount);

        // 반전해서 저장했으므로 공기(모서리)가 척추(가운데)보다 어둡다.
        DicomPixelReader.Gray16Image saved = DicomPixelReader.ReadGray16(path);
        Assert.True(saved.Pixels[0] < saved.Pixels[(ImageSize / 2) * ImageSize + ImageSize / 2]);

        Assert.True(_workflow.NextStudy());
        Assert.Equal(WorkflowState.Idle, _workflow.State);
    }

    [Fact]
    public async Task Rejected_transfer_stays_queued_and_goes_out_on_retry()
    {
        _pacs.RejectStore = true;
        await ToReadyAsync();
        await _workflow.ExposeAsync(110, 10);

        await _workflow.SendAsync(_workflow.CurrentImage!.AutoWindow());

        Assert.True(_workflow.State == WorkflowState.Done, Dump()); // 전송 실패는 Fault가 아니다
        Assert.Equal(1, _workflow.PendingSendCount);
        Assert.Single(Directory.GetFiles(_outputDirectory, "*.dcm"));
        Assert.Empty(_pacs.Received);

        _pacs.RejectStore = false;
        await _workflow.RetryPendingAsync();

        Assert.Equal(0, _workflow.PendingSendCount);
        Assert.Single(_pacs.Received);
    }

    [Fact]
    public async Task Worklist_query_turns_server_entries_into_studies()
    {
        IReadOnlyList<StudyItem> studies = await _dicom.QueryWorklistAsync();

        StudyItem study = Assert.Single(studies);
        Assert.Equal(("ACC-WL1", "TEST^WORKLIST", "CHEST", "LAT"), (study.AccessionNumber, study.PatientName, study.BodyPart, study.ViewPosition));
        Assert.Equal(PacsEntry.StudyInstanceUid, study.StudyInstanceUid);
        Assert.Equal((120, 12.5), (study.Kilovolts, study.MilliampereSeconds));
    }

    [Fact]
    public async Task Calibration_from_the_wizard_is_applied_to_the_next_exposure()
    {
        await _workflow.ConnectAsync();

        // 마법사: 다크 → (피사체를 치우고) 플랫.
        Assert.True(await _workflow.CalibrateDarkAsync(2), Dump());
        _simulator.ObjectPresent = false;
        Assert.True(await _workflow.CalibrateFlatAsync(2, 80, 10), Dump());
        _simulator.ObjectPresent = true;
        Assert.Equal(new CalibrationStatus(true, true, true), _workflow.Calibration);

        // 찾은 불량 화소가 가상 디텍터에 심어 둔 것과 같다.
        byte[] found = _workflow.DefectMap!.Value.Map;
        byte[] planted = _simulator.Phantom.DefectMap;
        Assert.Equal(planted.Select(b => b != 0), found.Select(b => b != 0));

        // 화소 값을 견주기 쉽게 노이즈 저감과 대비 향상은 끈다.
        await _workflow.SetOptionsAsync(new ProcessingOptions(Denoise: false, Enhance: false));
        Assert.True(_workflow.SelectStudy(Study));
        await _workflow.PrepareAsync();
        await _workflow.ExposeAsync(110, 10);
        Assert.True(_workflow.State == WorkflowState.Review, Dump());
        IProcessedImage image = _workflow.CurrentImage!;
        Assert.Equal(["offset", "gain", "defect"], image.StageTimes.Select(t => t.Name));
        ushort[] corrected = image.CopyPixels();

        // 게인: 감도가 다른 두 곳의 공기(왼쪽 위 모서리와 왼쪽 가장자리 가운데)가 같은 밝기가 된다.
        int cornerIndex = 3 * ImageSize + 3;
        int edgeIndex = (ImageSize / 2) * ImageSize + 3;
        double ratio = corrected[cornerIndex] / (double)corrected[edgeIndex];
        Assert.InRange(ratio, 0.97, 1.03);
        // 보정 전에는 감도 차이만큼 달랐다.
        Assert.True(_simulator.Phantom.Gain[cornerIndex] / _simulator.Phantom.Gain[edgeIndex] < 0.85);

        // 불량 화소: 죽은 줄의 화소가 0이 아니라 윗줄과 비슷한 값으로 채워진다.
        int dead = (ImageSize / 3) * ImageSize + ImageSize / 4 + 5;
        Assert.Equal(1, planted[dead]);
        Assert.InRange(corrected[dead], corrected[dead - ImageSize] * 0.5, corrected[dead - ImageSize] * 1.5);

        // 보정 데이터는 파일로 저장했다가 다시 불러올 수 있다.
        string path = Path.Combine(_outputDirectory, "calibration.bin");
        Assert.True(_workflow.CancelStudy());
        Assert.True(_workflow.SaveCalibration(path), Dump());
        _workflow.ClearCalibration();
        Assert.Equal(new CalibrationStatus(false, false, false), _workflow.Calibration);
        Assert.True(_workflow.LoadCalibration(path), Dump());
        Assert.Equal(new CalibrationStatus(true, true, true), _workflow.Calibration);
    }
}
