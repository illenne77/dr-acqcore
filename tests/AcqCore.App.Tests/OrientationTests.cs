using AcqCore.App.Services;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;

namespace AcqCore.App.Tests;

public class OrientationTests
{
    private static readonly ImageOrientation[] Steps =
    [
        ImageOrientation.RotateCw, ImageOrientation.RotateCcw,
        ImageOrientation.MirrorHorizontal, ImageOrientation.MirrorVertical,
    ];

    /// <summary>방향의 뜻을 배열로 그대로 옮긴 것: 먼저 좌우로 뒤집고, 시계 방향으로 90도씩 돌린다.</summary>
    private static (int[] Pixels, int Width, int Height) Apply((int[] Pixels, int Width, int Height) image, ImageOrientation orientation)
    {
        (int[] pixels, int width, int height) = image;
        if (orientation.FlipHorizontal)
        {
            var flipped = new int[pixels.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    flipped[y * width + x] = pixels[y * width + (width - 1 - x)];
                }
            }
            pixels = flipped;
        }
        for (int turn = 0; turn < orientation.QuarterTurnsCw; turn++)
        {
            // 시계 방향 90도: 새 (x, y)에는 돌리기 전의 (y, 높이 - 1 - x)가 온다.
            var turned = new int[pixels.Length];
            for (int y = 0; y < width; y++)
            {
                for (int x = 0; x < height; x++)
                {
                    turned[y * height + x] = pixels[(height - 1 - x) * width + y];
                }
            }
            pixels = turned;
            (width, height) = (height, width);
        }
        return (pixels, width, height);
    }

    private static (int[] Pixels, int Width, int Height) Sample() => ([1, 2, 3, 11, 12, 13], 3, 2);

    [Fact]
    public void The_reference_model_matches_the_engine_examples()
    {
        // orientation_tests.cpp와 같은 기대값이다. 두 쪽의 뜻이 같다는 것을 묶어 둔다.
        Assert.Equal([11, 1, 12, 2, 13, 3], Apply(Sample(), new ImageOrientation(1, false)).Pixels);
        Assert.Equal([13, 3, 12, 2, 11, 1], Apply(Sample(), new ImageOrientation(1, true)).Pixels);
        Assert.Equal([11, 12, 13, 1, 2, 3], Apply(Sample(), ImageOrientation.MirrorVertical).Pixels);
    }

    [Fact]
    public void Combining_steps_gives_the_same_picture_as_applying_them_one_by_one()
    {
        // 네 가지 조작을 세 번까지 이어 붙인 모든 경우(4 + 16 + 64 = 84가지)
        int cases = 0;
        foreach (ImageOrientation a in Steps)
        {
            Check([a]);
            foreach (ImageOrientation b in Steps)
            {
                Check([a, b]);
                foreach (ImageOrientation c in Steps)
                {
                    Check([a, b, c]);
                }
            }
        }
        Assert.Equal(84, cases);

        void Check(ImageOrientation[] sequence)
        {
            cases++;
            (int[] Pixels, int Width, int Height) stepByStep = Sample();
            ImageOrientation combined = ImageOrientation.Identity;
            foreach (ImageOrientation step in sequence)
            {
                stepByStep = Apply(stepByStep, step);
                combined = combined.Then(step);
            }
            (int[] Pixels, int Width, int Height) atOnce = Apply(Sample(), combined);
            Assert.InRange(combined.QuarterTurnsCw, 0, 3);
            Assert.Equal(stepByStep, (atOnce.Pixels, atOnce.Width, atOnce.Height), (x, y) =>
                x.Width == y.Width && x.Height == y.Height && x.Pixels.SequenceEqual(y.Pixels));
        }
    }

    [Fact]
    public void Opposite_steps_cancel()
    {
        Assert.True(ImageOrientation.RotateCw.Then(ImageOrientation.RotateCcw).IsIdentity);
        Assert.True(ImageOrientation.MirrorHorizontal.Then(ImageOrientation.MirrorHorizontal).IsIdentity);
        Assert.True(ImageOrientation.MirrorVertical.Then(ImageOrientation.MirrorVertical).IsIdentity);
        Assert.Equal(new ImageOrientation(2, false), ImageOrientation.MirrorHorizontal.Then(ImageOrientation.MirrorVertical));
    }

    [Fact]
    public async Task Reorienting_replaces_the_reviewed_image_and_disposes_the_old_one()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        var before = (FakeProcessedImage)rig.Workflow.CurrentImage!;

        await rig.Workflow.ReorientAsync(ImageOrientation.RotateCw);

        var after = (FakeProcessedImage)rig.Workflow.CurrentImage!;
        Assert.NotSame(before, after);
        Assert.True(before.IsDisposed);
        Assert.False(after.IsDisposed);
        Assert.Equal((before.Height, before.Width), (after.Width, after.Height));
        Assert.Equal(ImageOrientation.RotateCw, rig.Workflow.Orientation);
        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
    }

    [Fact]
    public async Task Reprocessing_keeps_the_orientation_and_a_new_exposure_resets_it()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        await rig.Workflow.ReorientAsync(ImageOrientation.RotateCw);
        await rig.Workflow.ReorientAsync(ImageOrientation.MirrorHorizontal);
        ImageOrientation expected = ImageOrientation.RotateCw.Then(ImageOrientation.MirrorHorizontal);

        await rig.Workflow.SetOptionsAsync(new ProcessingOptions(Denoise: false));

        var reprocessed = (FakeProcessedImage)rig.Workflow.CurrentImage!;
        Assert.False(reprocessed.Options.Denoise);
        Assert.Equal(expected, reprocessed.Orientation); // 다시 처리한 영상에 같은 방향이 한 번에 적용됐다
        Assert.Equal(expected, rig.Workflow.Orientation);
        // 처리 서비스가 만든 영상(돌리기 전)은 모두 해제됐다. 살아 있는 것은 돌린 뒤의 한 장뿐이다.
        Assert.All(rig.Processing.Produced, image => Assert.True(image.IsDisposed));

        Assert.True(rig.Workflow.Retake());
        await rig.Workflow.ExposeAsync(100, 5);
        Assert.Equal(WorkflowState.Review, rig.Workflow.State);
        Assert.True(rig.Workflow.Orientation.IsIdentity);
        Assert.True(((FakeProcessedImage)rig.Workflow.CurrentImage!).Orientation.IsIdentity);
    }

    [Fact]
    public async Task The_saved_file_is_told_the_orientation()
    {
        var rig = new Rig();
        await rig.ToReviewAsync();
        await rig.Workflow.ReorientAsync(ImageOrientation.RotateCcw);

        await rig.Workflow.SendAsync(new WindowSetting(2000, 4000));

        DxSaveRequest saved = Assert.Single(rig.Dicom.Saved);
        Assert.Equal(ImageOrientation.RotateCcw, saved.Orientation);
        Assert.Same(rig.Workflow.CurrentImage, saved.Image);
    }

    [Fact]
    public async Task Reorienting_outside_review_does_nothing()
    {
        var rig = new Rig();
        await rig.ToReadyAsync();
        await rig.Workflow.ReorientAsync(ImageOrientation.RotateCw);
        Assert.Null(rig.Workflow.CurrentImage);
        Assert.True(rig.Workflow.Orientation.IsIdentity);
    }

    [Fact]
    public async Task Rotation_buttons_work_only_in_review_and_a_rotation_fits_the_view_again()
    {
        var rig = new Rig();
        ShellViewModel shell = ViewModelTests.CreateShell(rig);
        ReviewViewModel review = shell.Review;
        Assert.False(review.RotateRightCommand.CanExecute(null));
        Assert.Equal("", review.OrientationText);

        await shell.ConnectCommand.ExecuteAsync(null);
        shell.Worklist.SelectedItem = shell.Worklist.Items[0];
        shell.Worklist.SelectCommand.Execute(null);
        await shell.Acquisition.PrepareCommand.ExecuteAsync(null);
        await shell.Acquisition.ExposeCommand.ExecuteAsync(null);
        Assert.True(review.RotateLeftCommand.CanExecute(null));
        Assert.True(review.FlipVerticalCommand.CanExecute(null));

        int token = review.ViewResetToken;
        await review.FlipHorizontalCommand.ExecuteAsync(null);
        Assert.Equal(token, review.ViewResetToken); // 뒤집기는 크기가 같아 보던 자리를 둔다
        Assert.Equal("방향: 좌우 뒤집음", review.OrientationText);

        await review.RotateRightCommand.ExecuteAsync(null);
        Assert.Equal(token + 1, review.ViewResetToken);
        Assert.Equal("방향: 좌우 뒤집고 시계 방향 90도", review.OrientationText);

        await review.SendCommand.ExecuteAsync(null);
        Assert.False(review.RotateRightCommand.CanExecute(null));
    }
}
