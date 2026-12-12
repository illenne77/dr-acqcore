using AcqCore.App.Services;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;
using AcqCore.Devices;
using AcqCore.Devices.Protocol;
using AcqCore.Dicom;

namespace AcqCore.App.Tests;

public class SendWorkflowTests
{
    private static readonly WindowSetting Window = new(2000, 4000, true);

    [Fact]
    public async Task Send_saves_the_reviewed_image_and_goes_to_Done()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        IProcessedImage image = rig.Workflow.CurrentImage!;

        await rig.Workflow.SendAsync(Window);

        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
        DxSaveRequest saved = Assert.Single(rig.Dicom.Saved);
        Assert.Same(image, saved.Image);
        Assert.Equal(Rig.Study, saved.Study);
        Assert.Equal(Window, saved.Window);
        Assert.Equal((100, 5), (saved.Kilovolts, saved.MilliampereSeconds)); // 촬영에 쓴 조건
        Assert.Equal(["file1.dcm"], rig.Dicom.Sent);
        Assert.Equal(0, rig.Workflow.PendingSendCount);
    }

    [Fact]
    public async Task Failed_transfer_is_not_a_fault_and_leaves_the_file_in_the_queue()
    {
        var rig = new Rig();
        rig.Dicom.ServerAccepts = false;
        await rig.ToReviewAsync();

        await rig.Workflow.SendAsync(Window);

        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
        Assert.Single(rig.Dicom.Saved);
        Assert.Equal(1, rig.Workflow.PendingSendCount);
        Assert.Contains(rig.Log.Entries, e => e.Category == "DICOM" && e.Message.Contains("대기열"));
    }

    [Fact]
    public async Task Queued_files_go_out_with_the_next_successful_send()
    {
        var rig = new Rig();
        rig.Dicom.ServerAccepts = false;
        await rig.ToReviewAsync();
        await rig.Workflow.SendAsync(Window);
        Assert.True(rig.Workflow.NextStudy());

        rig.Dicom.ServerAccepts = true;
        Assert.True(rig.Workflow.SelectStudy(Rig.Study));
        await rig.Workflow.PrepareAsync();
        await rig.Workflow.ExposeAsync(100, 5);
        await rig.Workflow.SendAsync(Window);

        Assert.Equal(0, rig.Workflow.PendingSendCount);
        Assert.Equal(["file2.dcm", "file1.dcm"], rig.Dicom.Sent);
    }

    [Fact]
    public async Task Retry_sends_what_is_left_in_the_queue()
    {
        var rig = new Rig();
        rig.Dicom.ServerAccepts = false;
        await rig.ToReviewAsync();
        await rig.Workflow.SendAsync(Window);

        rig.Dicom.ServerAccepts = true;
        await rig.Workflow.RetryPendingAsync();

        Assert.Equal(0, rig.Workflow.PendingSendCount);
        Assert.Equal(["file1.dcm"], rig.Dicom.Sent);
    }

    [Fact]
    public async Task Save_failure_returns_to_Review_so_the_user_can_try_again()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        rig.Dicom.SaveError = new IOException("디스크가 가득 참");

        await rig.Workflow.SendAsync(Window);

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.NotNull(rig.Workflow.CurrentImage);
        Assert.Empty(rig.Dicom.Sent);

        rig.Dicom.SaveError = null;
        await rig.Workflow.SendAsync(Window);
        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
    }

    [Fact]
    public async Task Next_study_closes_the_study_and_releases_the_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        await rig.Workflow.SendAsync(Window);
        FakeProcessedImage image = rig.Processing.Produced[0];

        Assert.True(rig.Workflow.NextStudy());

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Null(rig.Workflow.CurrentStudy);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.True(image.IsDisposed);
    }

    [Fact]
    public async Task Send_is_refused_outside_Review()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();

        await rig.Workflow.SendAsync(Window);

        Assert.Equal(WorkflowState.Ready, rig.Workflow.State);
        Assert.Empty(rig.Dicom.Saved);
    }
}

public class ReprocessTests
{
    [Fact]
    public async Task Changing_options_in_Review_reprocesses_the_same_raw_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        FakeProcessedImage first = rig.Processing.Produced[0];
        var options = new ProcessingOptions(Denoise: false);

        await rig.Workflow.SetOptionsAsync(options);

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.Equal(2, rig.Processing.Produced.Count);
        Assert.Same(rig.Processing.Produced[1], rig.Workflow.CurrentImage);
        Assert.Equal(options, rig.Processing.Produced[1].Options);
        Assert.True(first.IsDisposed);
    }

    [Fact]
    public async Task Options_set_before_the_exposure_are_used_for_it()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        await rig.Workflow.SetOptionsAsync(ProcessingOptions.None);
        Assert.Empty(rig.Processing.Produced); // 검토 중이 아니면 다시 처리하지 않는다

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(ProcessingOptions.None, Assert.Single(rig.Processing.Produced).Options);
    }

    [Fact]
    public async Task Failed_reprocess_keeps_the_current_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        IProcessedImage image = rig.Workflow.CurrentImage!;
        rig.Processing.ProcessError = new InvalidOperationException("엔진 오류");

        await rig.Workflow.SetOptionsAsync(new ProcessingOptions(Enhance: false));

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.Same(image, rig.Workflow.CurrentImage);
        Assert.False(((FakeProcessedImage)image).IsDisposed);
    }
}

public class CalibrationWorkflowTests
{
    [Fact]
    public async Task Dark_calibration_averages_the_frames_and_registers_the_result()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();

        Assert.True(await rig.Workflow.CalibrateDarkAsync(3));

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Equal(3, rig.Detector.Calls.Count(c => c == "AcquireDark"));
        Assert.All(rig.Processing.Dark!.Pixels, p => Assert.Equal(100, p));
        Assert.True(rig.Workflow.HasDarkFrame);
        Assert.Contains(rig.Log.Entries, e => e.Message.Contains("Idle → Calibrating"));
    }

    [Fact]
    public async Task Flat_calibration_needs_a_dark_first()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();

        Assert.False(await rig.Workflow.CalibrateFlatAsync(2, 80, 10));

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Null(rig.Processing.Flat);
    }

    [Fact]
    public async Task Flat_calibration_exposes_registers_the_flat_and_builds_the_defect_map()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();
        await rig.Workflow.CalibrateDarkAsync(2);

        Assert.True(await rig.Workflow.CalibrateFlatAsync(2, 80, 10));

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Equal(2, rig.Generator.Calls.Count(c => c == "Expose"));
        Assert.Equal((80, 10), rig.Generator.Technique);
        Assert.All(rig.Processing.Flat!.Pixels, p => Assert.Equal(1000, p));
        Assert.Equal(new CalibrationStatus(true, true, true), rig.Workflow.Calibration);
        Assert.NotNull(rig.Workflow.DefectMap);
        Assert.All(rig.Workflow.DefectMap!.Value.Map, b => Assert.Equal(0, b)); // 고른 플랫에는 불량 화소가 없다
        Assert.Null(rig.Workflow.CurrentImage); // 보정 영상은 검사 영상이 아니다
    }

    [Fact]
    public async Task Calibration_is_refused_while_a_study_is_open()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();

        Assert.False(await rig.Workflow.CalibrateDarkAsync(2));
        Assert.Equal(WorkflowState.Ready, rig.Workflow.State);
    }

    [Fact]
    public async Task Device_error_during_calibration_goes_to_Fault()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();
        await rig.Workflow.CalibrateDarkAsync(1);
        rig.Generator.ExposeError = new DeviceException("제너레이터", DeviceFaultKind.Interlock, "인터록");

        Assert.False(await rig.Workflow.CalibrateFlatAsync(2, 80, 10));

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Null(rig.Processing.Flat);
    }

    [Fact]
    public async Task Clear_removes_the_calibration_and_the_next_prepare_takes_a_new_dark()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();
        await rig.Workflow.CalibrateDarkAsync(2);
        await rig.Workflow.CalibrateFlatAsync(2, 80, 10);

        rig.Workflow.ClearCalibration();
        Assert.Equal(new CalibrationStatus(false, false, false), rig.Workflow.Calibration);
        Assert.False(rig.Workflow.HasDarkFrame);
        Assert.Null(rig.Workflow.DefectMap);

        rig.Workflow.SelectStudy(Rig.Study);
        await rig.Workflow.PrepareAsync();
        Assert.True(rig.Processing.HasDark);
    }

    [Fact]
    public async Task Save_and_load_go_through_the_processing_service()
    {
        var rig = new Rig();
        string path = Path.Combine(Path.GetTempPath(), "acqcore-tests", Guid.NewGuid().ToString("N"), "calibration.bin");
        try
        {
            Assert.True(rig.Workflow.SaveCalibration(path));
            Assert.True(rig.Workflow.LoadCalibration(path));

            Assert.Equal(["save:" + path, "load:" + path], rig.Processing.Files);
            Assert.Equal(new CalibrationStatus(true, true, true), rig.Workflow.Calibration);
            Assert.False(rig.Workflow.HasDarkFrame); // 파일에서 온 다크로는 플랫을 이어 찍지 않는다
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}

public class CalibrationMathTests
{
    private static RawFrame Frame(int size, Func<int, int, ushort> value)
    {
        var pixels = new ushort[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                pixels[y * size + x] = value(x, y);
            }
        }
        return new RawFrame(size, size, pixels, 1, FrameKind.Exposure);
    }

    [Fact]
    public void Average_is_the_rounded_mean_per_pixel()
    {
        RawFrame a = Frame(2, (_, _) => 10);
        RawFrame b = Frame(2, (_, _) => 13);
        RawFrame c = Frame(2, (x, _) => (ushort)(x == 0 ? 10 : 65535));

        Assert.All(CalibrationMath.Average([a, b]).Pixels, p => Assert.Equal(12, p)); // 11.5 → 12
        Assert.Equal([11, 21853, 11, 21853], CalibrationMath.Average([a, b, c]).Pixels);
    }

    [Fact]
    public void Average_rejects_frames_of_different_sizes()
    {
        Assert.Throws<ArgumentException>(() => CalibrationMath.Average([Frame(2, (_, _) => 1), Frame(3, (_, _) => 1)]));
        Assert.Throws<ArgumentException>(() => CalibrationMath.Average([]));
    }

    [Fact]
    public void Defects_are_the_dead_and_hot_pixels_but_not_the_smooth_shading()
    {
        const int size = 64;
        // 다크: 바닥 200. 뜨거운 화소는 다크에서도 포화다.
        RawFrame dark = Frame(size, (x, y) => (x, y) == (40, 20) ? ushort.MaxValue : (ushort)200);
        // 플랫: 가운데가 밝고 가장자리가 절반까지 어두워지는 완만한 음영 + 오른쪽 절반 5% 높음.
        RawFrame flat = Frame(size, (x, y) =>
        {
            if ((x, y) == (10, 10))
            {
                return 0; // 죽은 화소
            }
            if ((x, y) == (40, 20))
            {
                return ushort.MaxValue; // 뜨거운 화소
            }
            if (y == 50 && x is >= 5 and < 25)
            {
                return 0; // 죽은 줄
            }
            double u = (x + 0.5) / size - 0.5;
            double v = (y + 0.5) / size - 0.5;
            double shading = 1.0 - (u * u + v * v);
            return (ushort)(200 + 20000 * shading * (x >= size / 2 ? 1.05 : 1.0));
        });

        byte[] map = CalibrationMath.FindDefects(dark, flat);

        var found = new HashSet<(int, int)>();
        for (int i = 0; i < map.Length; i++)
        {
            if (map[i] != 0)
            {
                found.Add((i % size, i / size));
            }
        }
        var expected = new HashSet<(int, int)> { (10, 10), (40, 20) };
        for (int x = 5; x < 25; x++)
        {
            expected.Add((x, 50));
        }
        Assert.Equal(expected, found);
    }

    [Fact]
    public void Defect_search_rejects_mismatched_sizes()
    {
        Assert.Throws<ArgumentException>(() => CalibrationMath.FindDefects(Frame(4, (_, _) => 0), Frame(8, (_, _) => 0)));
    }
}

public class ProtocolTableTests
{
    [Theory]
    [InlineData("CHEST PA", "CHEST", "PA", 110, 4)]
    [InlineData("chest ap", "CHEST", "AP", 90, 6.3)]
    [InlineData("CHEST LAT", "CHEST", "LAT", 120, 12.5)]
    [InlineData("", "CHEST", "PA", 110, 4)]
    public void Worklist_entry_becomes_a_study_with_protocol_defaults(string description, string bodyPart, string view, double kv, double mAs)
    {
        var entry = new WorklistEntry
        {
            AccessionNumber = "A1",
            PatientId = "P1",
            PatientName = "TEST^X",
            PatientBirthDate = "19800101",
            PatientSex = "M",
            StudyInstanceUid = "1.2.3",
            ProcedureDescription = description,
        };

        StudyItem study = ProtocolTable.ToStudy(entry);

        Assert.Equal((bodyPart, view, kv, mAs), (study.BodyPart, study.ViewPosition, study.Kilovolts, study.MilliampereSeconds));
        Assert.Equal(("A1", "P1", "TEST^X", "1.2.3", "19800101", "M"),
            (study.AccessionNumber, study.PatientId, study.PatientName, study.StudyInstanceUid, study.PatientBirthDate, study.PatientSex));
        Assert.Equal("1.2.3", ProtocolTable.ToEntry(study).StudyInstanceUid);
    }
}

public class M3ViewModelTests
{
    private static (Rig Rig, ShellViewModel Shell) Create()
    {
        var rig = new Rig();
        return (rig, ViewModelTests.CreateShell(rig));
    }

    [Fact]
    public async Task Review_starts_with_the_auto_window_of_each_new_image()
    {
        (Rig rig, ShellViewModel shell) = Create();
        ReviewViewModel review = shell.Review;
        Assert.False(review.AutoWindowCommand.CanExecute(null));

        await rig.ToReviewAsync();

        Assert.Equal(new WindowSetting(2000, 4000, true), review.Window); // 반전이 기본
        review.WindowCenter = 3000;
        review.WindowWidth = 500;
        review.Invert = false;
        Assert.Equal(new WindowSetting(3000, 500, false), review.Window);

        review.AutoWindowCommand.Execute(null);
        Assert.Equal(new WindowSetting(2000, 4000, false), review.Window);
    }

    [Fact]
    public async Task Stage_toggles_reprocess_and_show_raw_turns_every_stage_off()
    {
        (Rig rig, ShellViewModel shell) = Create();
        ReviewViewModel review = shell.Review;
        await rig.ToReviewAsync();

        review.DenoiseEnabled = false;
        await review.LastReprocess;
        Assert.Equal(new ProcessingOptions(Denoise: false), rig.Processing.Produced[^1].Options);
        Assert.Same(rig.Processing.Produced[^1], review.CurrentImage);

        review.ShowRaw = true;
        await review.LastReprocess;
        Assert.Equal(ProcessingOptions.None, rig.Processing.Produced[^1].Options);
        Assert.Equal("처리 전 영상", review.StageTimesText);
        Assert.False(review.SendCommand.CanExecute(null)); // 처리 전 영상은 보내지 않는다

        review.ShowRaw = false;
        await review.LastReprocess;
        Assert.Equal(new ProcessingOptions(Denoise: false), rig.Processing.Produced[^1].Options);
        Assert.True(review.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task Send_and_next_study_commands_follow_the_state_and_show_the_pending_count()
    {
        (Rig rig, ShellViewModel shell) = Create();
        ReviewViewModel review = shell.Review;
        rig.Dicom.ServerAccepts = false;
        Assert.False(review.SendCommand.CanExecute(null));
        await rig.ToReviewAsync();
        Assert.True(review.SendCommand.CanExecute(null));
        Assert.False(review.NextStudyCommand.CanExecute(null));

        await review.SendCommand.ExecuteAsync(null);

        Assert.Equal("완료", shell.StateText);
        Assert.Equal(review.Window, rig.Dicom.Saved[0].Window);
        Assert.Equal("미전송 1건", shell.PendingSendText);
        Assert.Equal("미전송 1건", review.PendingText);
        Assert.True(review.RetrySendCommand.CanExecute(null));
        Assert.True(review.NextStudyCommand.CanExecute(null));

        rig.Dicom.ServerAccepts = true;
        await review.RetrySendCommand.ExecuteAsync(null);
        Assert.Equal("", shell.PendingSendText);
        Assert.False(review.RetrySendCommand.CanExecute(null));

        review.NextStudyCommand.Execute(null);
        Assert.Equal("대기", shell.StateText);
        Assert.Null(review.CurrentImage);
    }

    [Fact]
    public async Task Worklist_query_shows_the_server_list_and_falls_back_to_samples()
    {
        (Rig rig, ShellViewModel shell) = Create();
        WorklistViewModel worklist = shell.Worklist;
        Assert.Equal("견본", worklist.SourceText);
        Assert.Equal(3, worklist.Items.Count);

        rig.Dicom.Worklist = [new StudyItem("ACC-W1", "P1", "TEST^W", "CHEST", "PA", 110, 4)];
        await worklist.QueryCommand.ExecuteAsync(null);
        Assert.Equal("DICOM 워크리스트", worklist.SourceText);
        Assert.Equal("ACC-W1", Assert.Single(worklist.Items).AccessionNumber);

        rig.Dicom.Worklist = null; // 서버가 사라짐
        await worklist.QueryCommand.ExecuteAsync(null);
        Assert.Equal("견본", worklist.SourceText);
        Assert.Equal(3, worklist.Items.Count);
        Assert.Contains(rig.Log.Entries, e => e.Message.Contains("내장 견본 목록"));
    }

    [Fact]
    public async Task Calibration_wizard_walks_from_dark_to_flat()
    {
        (Rig rig, ShellViewModel shell) = Create();
        CalibrationViewModel calibration = shell.Calibration;
        Assert.Contains("장비에 연결", calibration.StepText);
        Assert.False(calibration.AcquireDarkCommand.CanExecute(null));

        await shell.ConnectCommand.ExecuteAsync(null);
        Assert.StartsWith("1단계", calibration.StepText);
        Assert.True(calibration.AcquireDarkCommand.CanExecute(null));
        Assert.False(calibration.AcquireFlatCommand.CanExecute(null));
        Assert.False(calibration.SaveCommand.CanExecute(null));

        calibration.Frames = 2;
        await calibration.AcquireDarkCommand.ExecuteAsync(null);
        Assert.True(calibration.HasDark);
        Assert.StartsWith("2단계", calibration.StepText);
        Assert.True(calibration.AcquireFlatCommand.CanExecute(null));

        await calibration.AcquireFlatCommand.ExecuteAsync(null);
        Assert.True(calibration.HasFlat && calibration.HasDefectMap);
        Assert.StartsWith("보정을 마쳤습니다", calibration.StepText);
        Assert.Equal("불량 화소 0개 (4×4)", calibration.DefectText);
        Assert.NotNull(calibration.DefectMap);
        Assert.True(calibration.SaveCommand.CanExecute(null));

        // 검사를 고르면 보정을 시작할 수 없다.
        rig.Workflow.SelectStudy(Rig.Study);
        Assert.False(calibration.AcquireDarkCommand.CanExecute(null));
        Assert.Contains("대기 상태", calibration.StepText);

        rig.Workflow.CancelStudy();
        calibration.ClearCommand.Execute(null);
        Assert.False(calibration.HasDark || calibration.HasFlat || calibration.HasDefectMap);
        Assert.Equal("불량 화소 지도 없음", calibration.DefectText);
    }

    [Fact]
    public void Calibration_frame_count_and_technique_are_clamped()
    {
        (_, ShellViewModel shell) = Create();
        CalibrationViewModel calibration = shell.Calibration;

        calibration.Frames = 0;
        Assert.Equal(1, calibration.Frames);
        calibration.Frames = 99;
        Assert.Equal(16, calibration.Frames);
        calibration.Kilovolts = 10;
        Assert.Equal(40, calibration.Kilovolts);
    }

    [Fact]
    public async Task Event_log_screen_shows_the_transitions_and_filters_by_category()
    {
        (Rig rig, ShellViewModel shell) = Create();
        EventLogViewModel log = shell.EventLog;
        await rig.ToReviewAsync();

        Assert.Contains("워크플로우", log.Categories);
        Assert.Contains("제너레이터", log.Categories);
        Assert.Equal(EventLogViewModel.AllCategories, log.Categories[0]);
        Assert.Equal(rig.Log.Entries.Count, log.Entries.Count);

        log.SelectedCategory = "워크플로우";
        Assert.All(log.Entries, e => Assert.Equal("워크플로우", e.Category));
        Assert.Equal(
            ["Idle → PatientSelected", "PatientSelected → Ready", "Ready → Exposing", "Exposing → Processing", "Processing → Review"],
            log.Entries.Select(e => e.Message[..e.Message.IndexOf(" (", StringComparison.Ordinal)]));

        // 거른 채로 새 기록이 오면 맞는 것만 더해진다.
        rig.Log.Write("장비", "다른 분류");
        rig.Workflow.Retake();
        Assert.Equal(6, log.Entries.Count);
        Assert.EndsWith("(Retake)", log.Entries[^1].Message);

        log.SelectedCategory = EventLogViewModel.AllCategories;
        Assert.Equal(rig.Log.Entries.Count, log.Entries.Count);

        log.ClearCommand.Execute(null);
        Assert.Empty(log.Entries);
    }
}
