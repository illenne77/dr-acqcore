using AcqCore.App.Services;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;
using AcqCore.Devices;

namespace AcqCore.App.Tests;

// 뷰모델은 모의 서비스만으로, 창 없이 시험한다.
public class ViewModelTests
{
    private static (Rig Rig, ShellViewModel Shell) Create()
    {
        var rig = new Rig();
        return (rig, CreateShell(rig));
    }

    internal static ShellViewModel CreateShell(Rig rig)
    {
        var dispatcher = new ImmediateDispatcher();
        var worklist = new WorklistViewModel(rig.Workflow, new SampleWorklistSource(), rig.Dicom, rig.Log);
        var acquisition = new AcquisitionViewModel(rig.Workflow);
        var review = new ReviewViewModel(rig.Workflow);
        var calibration = new CalibrationViewModel(rig.Workflow, Path.Combine(Path.GetTempPath(), "acqcore-none", "calibration.bin"));
        var eventLog = new EventLogViewModel(rig.Log, dispatcher);
        var aiPreview = new AiPreviewViewModel(rig.Workflow, rig.Ai, rig.Log, dispatcher);
        return new ShellViewModel(rig.Workflow, rig.Log, dispatcher, worklist, acquisition, review, calibration, eventLog, aiPreview);
    }

    [Fact]
    public async Task Commands_are_enabled_only_in_the_matching_state()
    {
        (Rig rig, ShellViewModel shell) = Create();
        WorklistViewModel worklist = shell.Worklist;
        AcquisitionViewModel acquisition = shell.Acquisition;

        // 처음: 연결만 할 수 있다
        Assert.True(shell.ConnectCommand.CanExecute(null));
        Assert.False(worklist.SelectCommand.CanExecute(null));
        Assert.False(acquisition.PrepareCommand.CanExecute(null));
        Assert.False(acquisition.ExposeCommand.CanExecute(null));
        Assert.False(shell.AcknowledgeFaultCommand.CanExecute(null));

        await shell.ConnectCommand.ExecuteAsync(null);
        Assert.False(shell.ConnectCommand.CanExecute(null));
        Assert.True(shell.IsDetectorConnected && shell.IsGeneratorConnected);

        worklist.SelectedItem = worklist.Items[1];
        Assert.True(worklist.SelectCommand.CanExecute(null));
        worklist.SelectCommand.Execute(null);
        Assert.Equal(WorkflowState.PatientSelected, shell.State);
        Assert.Equal("검사 선택됨", shell.StateText);
        Assert.True(acquisition.PrepareCommand.CanExecute(null));
        Assert.False(acquisition.ExposeCommand.CanExecute(null));

        await acquisition.PrepareCommand.ExecuteAsync(null);
        Assert.True(acquisition.ExposeCommand.CanExecute(null));
        Assert.False(acquisition.RetakeCommand.CanExecute(null));

        await acquisition.ExposeCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Review, shell.State);
        Assert.False(acquisition.ExposeCommand.CanExecute(null));
        Assert.True(acquisition.RetakeCommand.CanExecute(null));
        Assert.NotNull(acquisition.CurrentImage);
        Assert.Equal("denoise 12 ms   enhance 5 ms", acquisition.StageTimesText);
        _ = rig;
    }

    [Fact]
    public async Task Prepare_is_disabled_until_the_devices_are_connected()
    {
        (_, ShellViewModel shell) = Create();
        shell.Worklist.SelectedItem = shell.Worklist.Items[0];
        shell.Worklist.SelectCommand.Execute(null);
        Assert.Equal(WorkflowState.PatientSelected, shell.State);

        Assert.False(shell.Acquisition.PrepareCommand.CanExecute(null));

        await shell.ConnectCommand.ExecuteAsync(null);
        Assert.True(shell.Acquisition.PrepareCommand.CanExecute(null));
    }

    [Fact]
    public async Task Connect_is_disabled_in_Fault_so_only_acknowledge_reconnects()
    {
        (Rig rig, ShellViewModel shell) = Create();
        rig.Detector.FailConnect = true;
        await shell.ConnectCommand.ExecuteAsync(null);

        Assert.True(shell.IsFault);
        Assert.False(shell.IsDetectorConnected);
        Assert.False(shell.ConnectCommand.CanExecute(null));
        Assert.True(shell.AcknowledgeFaultCommand.CanExecute(null));
    }

    [Fact]
    public void Selecting_a_study_loads_its_protocol_technique()
    {
        (_, ShellViewModel shell) = Create();
        shell.Worklist.SelectedItem = shell.Worklist.Items[2]; // 120 kV, 12.5 mAs
        shell.Worklist.SelectCommand.Execute(null);

        Assert.Equal(120, shell.Acquisition.Kilovolts);
        Assert.Equal(12.5, shell.Acquisition.MilliampereSeconds);
        Assert.Same(shell.Worklist.Items[2], shell.Worklist.CurrentStudy);
    }

    [Fact]
    public async Task Expose_sends_the_edited_technique_and_refuses_out_of_range_values()
    {
        (Rig rig, ShellViewModel shell) = Create();
        await rig.ToReadyAsync();
        AcquisitionViewModel acquisition = shell.Acquisition;

        acquisition.Kilovolts = 20; // 범위 밖
        Assert.False(acquisition.ExposeCommand.CanExecute(null));

        acquisition.Kilovolts = 85;
        acquisition.MilliampereSeconds = 8;
        Assert.True(acquisition.ExposeCommand.CanExecute(null));
        await acquisition.ExposeCommand.ExecuteAsync(null);

        Assert.Equal((85, 8), rig.Generator.Technique);
    }

    [Fact]
    public async Task Fault_shows_the_reason_and_acknowledge_brings_the_shell_back()
    {
        (Rig rig, ShellViewModel shell) = Create();
        await rig.ToReadyAsync();
        var changed = new List<string?>();
        shell.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        rig.Generator.RaiseFault(DeviceFaultKind.Interlock, "제너레이터 인터록 (코드 3)");

        Assert.True(shell.IsFault);
        Assert.Equal("오류", shell.StateText);
        Assert.Equal("제너레이터 인터록 (코드 3)", shell.FaultReason);
        Assert.Contains(nameof(ShellViewModel.IsFault), changed);
        Assert.True(shell.AcknowledgeFaultCommand.CanExecute(null));
        Assert.False(shell.Acquisition.ExposeCommand.CanExecute(null));

        await shell.AcknowledgeFaultCommand.ExecuteAsync(null);

        Assert.False(shell.IsFault);
        Assert.Equal(WorkflowState.Idle, shell.State);
        Assert.False(shell.AcknowledgeFaultCommand.CanExecute(null));
    }

    [Fact]
    public async Task Log_lines_follow_the_event_log()
    {
        (Rig rig, ShellViewModel shell) = Create();
        await rig.ToReadyAsync();

        Assert.Contains(shell.LogLines, line => line.Contains("Idle → PatientSelected"));
        Assert.Contains(shell.LogLines, line => line.Contains("다크 프레임"));
        Assert.Equal(rig.Log.Entries.Count, shell.LogLines.Count);
    }
}
