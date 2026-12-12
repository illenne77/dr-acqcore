using AcqCore.Ai;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;

namespace AcqCore.App.Tests;

// AI 미리보기는 촬영 흐름 옆에서 따로 돈다. 늦거나 실패해도 워크플로우는 그대로여야 한다.
public class AiPreviewTests
{
    private static (Rig Rig, ShellViewModel Shell) Create(Action<FakeAi>? setup = null)
    {
        var rig = new Rig();
        setup?.Invoke(rig.Ai);
        return (rig, ViewModelTests.CreateShell(rig));
    }

    [Fact]
    public async Task New_image_is_analyzed_and_scores_are_listed_highest_first()
    {
        (Rig rig, ShellViewModel shell) = Create();

        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;

        Assert.Equal(1, rig.Ai.Calls);
        Assert.Equal(["Infiltration", "Cardiomegaly", "Mass"], shell.AiPreview.Findings.Select(f => f.Label));
        Assert.Equal("0.57", shell.AiPreview.Findings[0].ScoreText);
        Assert.True(shell.AiPreview.Findings[0].AboveOperatingPoint);
        Assert.False(shell.AiPreview.Findings[1].AboveOperatingPoint);
        Assert.Equal("TEST MODEL", shell.AiPreview.ModelText);
        Assert.Equal("추론 12 ms · CPU", shell.AiPreview.StatusText);
        Assert.False(shell.AiPreview.IsBusy);
        Assert.Contains(rig.Log.Entries, e => e.Category == "AI" && e.Message.Contains("추론 12 ms (CPU)"));
    }

    [Fact]
    public void Disclaimer_is_always_shown()
    {
        (_, ShellViewModel shell) = Create();
        Assert.Contains("참고용", shell.AiPreview.Disclaimer);
        Assert.Contains("진단용이 아닙니다", shell.AiPreview.Disclaimer);

        (_, ShellViewModel without) = Create(ai => ai.IsAvailable = false);
        Assert.Contains("참고용", without.AiPreview.Disclaimer);
    }

    [Fact]
    public async Task Inference_failure_is_shown_and_logged_but_does_not_stop_send()
    {
        (Rig rig, ShellViewModel shell) = Create(ai => ai.Error = new AiException("모델이 깨졌습니다"));

        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.False(shell.IsFault);
        Assert.Empty(shell.AiPreview.Findings);
        Assert.Contains("분석하지 못했습니다", shell.AiPreview.StatusText);
        Assert.Contains(rig.Log.Entries, e => e.Category == "AI" && e.Message.Contains("추론 실패"));

        Assert.True(shell.Review.SendCommand.CanExecute(null));
        await shell.Review.SendCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
    }

    [Fact]
    public async Task Unexpected_exception_from_the_service_is_also_contained()
    {
        (Rig rig, ShellViewModel shell) = Create(ai => ai.Error = new InvalidOperationException("뜻밖의 오류"));

        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;

        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.Contains("뜻밖의 오류", shell.AiPreview.StatusText);
    }

    [Fact]
    public async Task Missing_model_shows_the_reason_and_never_calls_the_service()
    {
        (Rig rig, ShellViewModel shell) = Create(ai => ai.IsAvailable = false);

        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;

        Assert.Equal(0, rig.Ai.Calls);
        Assert.False(shell.AiPreview.IsAvailable);
        Assert.Contains("모델 파일이 없습니다", shell.AiPreview.StatusText);
        Assert.Empty(shell.AiPreview.Findings);
        Assert.Contains(rig.Log.Entries, e => e.Category == "AI" && e.Message.Contains("미리보기 꺼짐"));

        await shell.Review.SendCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
    }

    [Fact]
    public async Task Slow_inference_does_not_hold_up_send_and_its_late_result_is_dropped()
    {
        var gate = new TaskCompletionSource();
        (Rig rig, ShellViewModel shell) = Create(ai => ai.Gate = gate);

        await rig.ToReviewAsync();
        Task analysis = shell.AiPreview.LastAnalysis;
        Assert.True(shell.AiPreview.IsBusy);
        Assert.Equal("분석 중…", shell.AiPreview.StatusText);

        // 추론이 끝나지 않았는데도 전송하고 다음 검사로 넘어간다.
        await shell.Review.SendCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
        shell.Review.NextStudyCommand.Execute(null);
        Assert.Null(rig.Workflow.CurrentImage);

        gate.SetResult();
        await analysis;

        Assert.Empty(shell.AiPreview.Findings);
        Assert.False(shell.AiPreview.IsBusy);
        Assert.Equal("촬영하면 분석합니다.", shell.AiPreview.StatusText);
    }

    [Fact]
    public async Task Reprocessing_gives_a_new_image_and_a_new_analysis()
    {
        (Rig rig, ShellViewModel shell) = Create();
        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;

        shell.Review.DenoiseEnabled = false;
        await shell.Review.LastReprocess;
        await shell.AiPreview.LastAnalysis;

        Assert.Equal(2, rig.Ai.Calls);
        Assert.Equal(3, shell.AiPreview.Findings.Count);
    }
}