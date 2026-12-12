using AcqCore.App.Workflow;
using AcqCore.Devices;

namespace AcqCore.App.Tests;

public class AcquisitionWorkflowTests
{
    [Fact]
    public async Task One_expose_call_goes_from_Ready_to_Review_with_a_processed_image()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        var states = new List<WorkflowState>();
        rig.Workflow.Machine.Transitioned += t => states.Add(t.To);

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal([WorkflowState.Exposing, WorkflowState.Processing, WorkflowState.Review], states);
        Assert.NotNull(rig.Workflow.CurrentImage);
        Assert.Equal((100, 5), rig.Generator.Technique);
        // 디텍터를 촬영 대기로 둔 뒤에 노출한다.
        Assert.True(rig.Detector.Calls.IndexOf("Arm") >= 0);
        Assert.Equal(["Connect", "SetTechnique", "Prep", "Expose"], rig.Generator.Calls);
    }

    [Fact]
    public async Task Prepare_acquires_a_dark_frame_only_the_first_time()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        Assert.True(rig.Processing.HasDark);

        Assert.True(rig.Workflow.CancelStudy());
        Assert.True(rig.Workflow.SelectStudy(Rig.Study));
        await rig.Workflow.PrepareAsync();

        Assert.Equal(1, rig.Detector.Calls.Count(c => c == "AcquireDark"));
        Assert.Equal(2, rig.Detector.Calls.Count(c => c == "Prepare"));
    }

    [Fact]
    public async Task Retake_keeps_the_study_and_replaces_the_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        var first = rig.Processing.Produced[0];

        Assert.True(rig.Workflow.Retake());
        Assert.Equal(WorkflowState.Ready, rig.Workflow.State);
        Assert.Same(Rig.Study, rig.Workflow.CurrentStudy);
        Assert.False(first.IsDisposed); // 새 영상이 올 때까지는 이전 영상을 보여 준다

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.Same(rig.Processing.Produced[1], rig.Workflow.CurrentImage);
        Assert.True(first.IsDisposed);
    }

    [Fact]
    public async Task Cancel_clears_the_study_and_disposes_the_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();

        Assert.True(rig.Workflow.CancelStudy());

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Null(rig.Workflow.CurrentStudy);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.True(rig.Processing.Produced[0].IsDisposed);
    }

    [Fact]
    public async Task Commands_in_the_wrong_state_do_nothing()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();

        await rig.Workflow.ExposeAsync(100, 5); // Idle에서는 촬영할 수 없다
        await rig.Workflow.PrepareAsync();
        Assert.False(rig.Workflow.Retake());
        Assert.False(rig.Workflow.CancelStudy());

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.DoesNotContain("Expose", rig.Generator.Calls);
        Assert.DoesNotContain("Prepare", rig.Detector.Calls);
    }

    [Fact]
    public async Task Connect_failure_goes_to_Fault()
    {
        var rig = new Rig();
        rig.Detector.FailConnect = true;

        await rig.Workflow.ConnectAsync();

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Contains("연결", rig.Workflow.FaultReason);
    }

    [Fact]
    public async Task Interlock_during_exposure_goes_to_Fault_with_the_reason()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Generator.ExposeError = new DeviceException("제너레이터", DeviceFaultKind.Interlock, "제너레이터 인터록 (코드 3)");

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Equal("제너레이터 인터록 (코드 3)", rig.Workflow.FaultReason);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.Contains(rig.Log.Entries, e => e.Message.Contains("인터록"));
    }

    [Fact]
    public async Task Image_transfer_fault_while_waiting_for_the_image_goes_to_Fault()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Generator.AfterExposure = () =>
            rig.Detector.RaiseFault(DeviceFaultKind.ImageTransferInterrupted, "영상 전송이 중간에 끊겼습니다");

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Contains("끊겼습니다", rig.Workflow.FaultReason);
    }

    [Fact]
    public async Task Missing_image_after_exposure_times_out_into_Fault()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Generator.AfterExposure = null; // 영상이 오지 않는다

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Contains("영상이 오지 않습니다", rig.Workflow.FaultReason);
    }

    [Fact]
    public async Task Command_timeout_goes_to_Fault()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Detector.ArmError = new DeviceException("디텍터", DeviceFaultKind.Timeout, "디텍터: 명령 0x11에 응답하지 않습니다.");

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.DoesNotContain("Expose", rig.Generator.Calls); // 디텍터가 준비되지 않으면 노출하지 않는다
    }

    [Fact]
    public async Task Processing_failure_goes_to_Fault()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Processing.ProcessError = new InvalidOperationException("엔진 오류");

        await rig.Workflow.ExposeAsync(100, 5);

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Contains("엔진 오류", rig.Workflow.FaultReason);
    }

    [Fact]
    public async Task Disconnect_while_idle_goes_to_Fault()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();

        rig.Generator.RaiseFault(DeviceFaultKind.Disconnected, "제너레이터 연결이 끊겼습니다");

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
    }

    [Fact]
    public async Task Fault_in_the_middle_of_an_exposure_discards_the_shot()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        rig.Generator.ExposureGate = new TaskCompletionSource();

        Task exposing = rig.Workflow.ExposeAsync(100, 5);
        Assert.Equal(WorkflowState.Exposing, rig.Workflow.State);
        rig.Detector.RaiseFault(DeviceFaultKind.Disconnected, "디텍터 제어 채널이 끊겼습니다");
        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);

        rig.Generator.ExposureGate.SetResult(); // 노출은 끝나고 영상도 오지만 이미 Fault다
        await exposing;

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.Equal("디텍터 제어 채널이 끊겼습니다", rig.Workflow.FaultReason); // 첫 이유를 남긴다
    }

    [Fact]
    public async Task Acknowledging_a_fault_reconnects_and_returns_to_Idle()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        rig.Detector.RaiseFault(DeviceFaultKind.Disconnected, "끊김");
        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        rig.Detector.Calls.Clear();

        await rig.Workflow.AcknowledgeFaultAsync();

        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
        Assert.Equal(["Disconnect", "Connect"], rig.Detector.Calls);
        Assert.Null(rig.Workflow.CurrentStudy);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.True(rig.Processing.Produced[0].IsDisposed);
        Assert.Equal("", rig.Workflow.FaultReason);

        // 돌아온 뒤에는 다시 촬영할 수 있다.
        await rig.ToReviewAsync();
    }

    [Fact]
    public async Task Fault_stays_when_reconnect_fails()
    {
        var rig = new Rig();
        await rig.Workflow.ConnectAsync();
        rig.Generator.RaiseFault(DeviceFaultKind.Disconnected, "끊김");
        rig.Detector.FailConnect = true;

        await rig.Workflow.AcknowledgeFaultAsync();

        Assert.Equal(WorkflowState.Fault, rig.Workflow.State);
        Assert.Contains("연결하지 못했습니다", rig.Workflow.FaultReason);

        rig.Detector.FailConnect = false;
        await rig.Workflow.AcknowledgeFaultAsync();
        Assert.Equal(WorkflowState.Idle, rig.Workflow.State);
    }

    [Fact]
    public async Task Every_transition_is_written_to_the_event_log()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();

        string[] workflowLines = rig.Log.Entries.Where(e => e.Category == "워크플로우").Select(e => e.Message).ToArray();
        Assert.Equal(5, workflowLines.Length);
        Assert.StartsWith("Idle → PatientSelected", workflowLines[0]);
        Assert.StartsWith("Processing → Review", workflowLines[4]);
    }
}
