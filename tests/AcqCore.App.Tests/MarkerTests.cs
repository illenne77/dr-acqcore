using AcqCore.App.Services;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;

namespace AcqCore.App.Tests;

public class MarkerTests
{
    // 시험용 가짜 영상은 작다. 표시 좌표는 그 안에 들어가는 값으로 쓴다(밖이면 가장자리로 당겨진다).
    private static async Task<(Rig Rig, ShellViewModel Shell)> ReviewAsync()
    {
        var rig = new Rig();
        ShellViewModel shell = ViewModelTests.CreateShell(rig);
        await shell.ConnectCommand.ExecuteAsync(null);
        shell.Worklist.SelectedItem = shell.Worklist.Items[0];
        shell.Worklist.SelectCommand.Execute(null);
        await shell.Acquisition.PrepareCommand.ExecuteAsync(null);
        await shell.Acquisition.ExposeCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Review, shell.State);
        return (rig, shell);
    }

    [Theory]
    // 가로 6, 세로 4인 영상에서 화소 (1, 0)의 중심 (1.5, 0.5)에 놓은 표시가 가는 곳
    [InlineData(1, false, 3.5, 1.5)] // 시계 방향 90도: 4×6이 되고, 위쪽 줄이 오른쪽 열이 된다
    [InlineData(2, false, 4.5, 3.5)]
    [InlineData(3, false, 0.5, 4.5)]
    [InlineData(0, true, 4.5, 0.5)]
    [InlineData(2, true, 1.5, 3.5)] // 상하 뒤집기
    public void A_marker_follows_the_same_spot_when_the_image_is_turned(int quarterTurns, bool flip, double x, double y)
    {
        var marker = new ImageMarker(MarkerKind.Left, 1.5, 0.5);
        ImageMarker moved = marker.Reoriented(new ImageOrientation(quarterTurns, flip), 6, 4);
        Assert.Equal(x, moved.X, 9);
        Assert.Equal(y, moved.Y, 9);
        Assert.Equal(MarkerKind.Left, moved.Kind);
    }

    [Fact]
    public void Turning_step_by_step_and_all_at_once_move_a_marker_to_the_same_place()
    {
        var marker = new ImageMarker(MarkerKind.Right, 1.25, 3.5);
        ImageOrientation[] steps = [ImageOrientation.RotateCw, ImageOrientation.MirrorHorizontal, ImageOrientation.RotateCw, ImageOrientation.MirrorVertical];
        (int w, int h) = (6, 4);
        ImageMarker stepByStep = marker;
        ImageOrientation combined = ImageOrientation.Identity;
        foreach (ImageOrientation step in steps)
        {
            stepByStep = stepByStep.Reoriented(step, w, h);
            if (step.QuarterTurnsCw % 2 == 1)
            {
                (w, h) = (h, w);
            }
            combined = combined.Then(step);
        }
        ImageMarker atOnce = marker.Reoriented(combined, 6, 4);
        Assert.Equal(stepByStep.X, atOnce.X, 9);
        Assert.Equal(stepByStep.Y, atOnce.Y, 9);
    }

    [Fact]
    public async Task There_is_one_marker_per_kind_and_it_stays_inside_the_image()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        IProcessedImage image = rig.Workflow.CurrentImage!;

        Assert.True(rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Left, 10, 20)));
        Assert.True(rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Right, 30, 40)));
        Assert.True(rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Left, -50, 1e9))); // 옮기기 + 영상 밖

        Assert.Equal(2, rig.Workflow.Markers.Count);
        ImageMarker left = Assert.Single(rig.Workflow.Markers, m => m.Kind == MarkerKind.Left);
        Assert.Equal((0, image.Height), (left.X, left.Y));
        Assert.False(rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Left, double.NaN, 0)));

        rig.Workflow.ClearMarkers();
        Assert.Empty(rig.Workflow.Markers);
    }

    [Fact]
    public async Task Markers_cannot_be_placed_outside_review()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        Assert.False(rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Left, 1, 1)));
        Assert.Empty(rig.Workflow.Markers);
    }

    [Fact]
    public async Task Markers_turn_with_the_image_survive_reprocessing_and_go_away_on_a_new_exposure()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        IProcessedImage image = rig.Workflow.CurrentImage!;
        (int width, int height) = (image.Width, image.Height);
        rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Right, 1, 2));

        await rig.Workflow.ReorientAsync(ImageOrientation.RotateCw);
        ImageMarker turned = Assert.Single(rig.Workflow.Markers);
        Assert.Equal((height - 2, 1), (turned.X, turned.Y));
        _ = width;

        await rig.Workflow.SetOptionsAsync(new ProcessingOptions(Enhance: false));
        Assert.Equal(turned, Assert.Single(rig.Workflow.Markers));

        Assert.True(rig.Workflow.Retake());
        await rig.Workflow.ExposeAsync(100, 5);
        Assert.Empty(rig.Workflow.Markers);
    }

    [Theory]
    [InlineData(true, 0)]       // 흑백 반전으로 저장하면 화소가 뒤집히므로 그 전에는 0으로 새겨야 밝게 나온다
    [InlineData(false, 65535)]
    public async Task Saving_burns_the_markers_into_a_copy_and_leaves_the_reviewed_image_alone(bool invert, int value)
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        var reviewed = (FakeProcessedImage)rig.Workflow.CurrentImage!;
        rig.Workflow.SetMarker(new ImageMarker(MarkerKind.Left, 1, 2));

        await rig.Workflow.SendAsync(new WindowSetting(2000, 4000, invert));

        DxSaveRequest saved = Assert.Single(rig.Dicom.Saved);
        var burned = (FakeProcessedImage)saved.Image;
        Assert.NotSame(reviewed, burned);
        Assert.Equal([new ImageMarker(MarkerKind.Left, 1, 2)], burned.BurnedMarkers);
        Assert.Equal(value, burned.BurnedValue);
        Assert.True(burned.IsDisposed);    // 저장이 끝나면 사본은 버린다
        Assert.False(reviewed.IsDisposed);
        Assert.Empty(reviewed.BurnedMarkers);
        Assert.Contains(rig.Log.Entries, e => e.Message.Contains("좌우 표시 1개"));
    }

    [Fact]
    public async Task Without_markers_the_reviewed_image_itself_is_saved()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        IProcessedImage reviewed = rig.Workflow.CurrentImage!;
        await rig.Workflow.SendAsync(new WindowSetting(2000, 4000));
        Assert.Same(reviewed, Assert.Single(rig.Dicom.Saved).Image);
    }

    [Fact]
    public async Task Choosing_a_marker_then_clicking_the_image_places_it()
    {
        (Rig rig, ShellViewModel shell) = await ReviewAsync();
        ReviewViewModel review = shell.Review;
        Assert.Empty(review.MarkerVisuals);
        Assert.False(review.ClearMarkersCommand.CanExecute(null));

        review.PlaceLeftMarkerCommand.Execute(null);
        Assert.Equal(MarkerKind.Left, review.PendingMarker);
        Assert.Contains("L", review.MarkerHintText);
        Assert.True(review.ClearMarkersCommand.CanExecute(null)); // 고른 것을 취소할 수 있다

        review.SetMarkerCommand.Execute(new ImageMarker(MarkerKind.Left, 1.5, 2.5)); // 영상 영역이 누른 자리를 알려 준다

        Assert.Null(review.PendingMarker);
        MarkerVisual visual = Assert.Single(review.MarkerVisuals);
        Assert.Equal((MarkerKind.Left, 1.5, 2.5), (visual.Kind, visual.X, visual.Y));
        IProcessedImage image = rig.Workflow.CurrentImage!;
        Assert.Equal(MarkerRules.HeightFor(image.Width, image.Height), visual.Height);
        Assert.Equal("표시는 끌어서 옮길 수 있습니다.", review.MarkerHintText);

        review.ClearMarkersCommand.Execute(null);
        Assert.Empty(review.MarkerVisuals);
        Assert.Equal("", review.MarkerHintText);
    }

    [Fact]
    public async Task Pressing_the_same_marker_button_again_cancels_and_leaving_review_drops_the_choice()
    {
        (_, ShellViewModel shell) = await ReviewAsync();
        ReviewViewModel review = shell.Review;

        review.PlaceRightMarkerCommand.Execute(null);
        review.PlaceRightMarkerCommand.Execute(null);
        Assert.Null(review.PendingMarker);

        review.PlaceRightMarkerCommand.Execute(null);
        shell.Acquisition.RetakeCommand.Execute(null);
        Assert.Null(review.PendingMarker);
        Assert.False(review.PlaceLeftMarkerCommand.CanExecute(null));
    }

    [Fact]
    public void Marker_height_is_six_percent_of_the_short_side_with_a_floor()
    {
        Assert.Equal(105.6, MarkerRules.HeightFor(2140, 1760), 9);
        Assert.Equal(8, MarkerRules.HeightFor(100, 50));
    }
}
