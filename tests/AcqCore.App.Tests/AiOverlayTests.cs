using AcqCore.App.Controls;
using AcqCore.App.ViewModels;
using AcqCore.App.Workflow;

namespace AcqCore.App.Tests;

// M6 4단계: 활성 지도를 영상 위에 그리기 위한 계산과, 무엇을 그릴지 고르는 ViewModel.
public class AiOverlayTests
{
    [Fact]
    public void Only_positive_evidence_is_kept_and_weak_maps_stay_weak()
    {
        Assert.Equal([0f, 1f / 3f, 0f, 1f], CamMath.PositiveEvidence([-1f, 1f, 0f, 3f]));
        Assert.Equal([0f, 0.5f, 1f], CamMath.PositiveEvidence([-2f, 3f, 6f]));       // 바닥보다 크면 가장 높은 칸이 1
        Assert.Equal([0f, 0.5f], CamMath.PositiveEvidence([-9f, 1.5f]));             // 약한 지도는 1까지 가지 않는다
        Assert.Equal([0f, 0f, 0f], CamMath.PositiveEvidence([-5f, -0.5f, 0f]));      // 양수가 없으면 그릴 것이 없다
        Assert.Equal([0f, 1f], CamMath.PositiveEvidence([float.NaN, 3f]));
    }

    [Fact]
    public void Upsample_keeps_cell_centres_and_blends_between_them()
    {
        // 2×1 격자 [0, 1]을 가로 4칸으로: 칸 가운데는 x = 0.25, 0.75. 그 밖은 가장자리 값.
        float[] row = CamMath.Upsample([0f, 1f, 0f, 1f], 2, 2, 4);
        Assert.Equal([0f, 0.25f, 0.75f, 1f], row[..4]);
        Assert.Equal(row[..4], row[12..]); // 세로로는 값이 같다

        // 같은 크기로 늘리면 그대로다.
        float[] same = [1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f];
        Assert.Equal(same, CamMath.Upsample(same, 3, 3, 3));
        Assert.Throws<ArgumentException>(() => CamMath.Upsample([1f, 2f], 3, 3, 8));
    }

    [Fact]
    public void Contour_of_a_left_to_right_ramp_is_a_vertical_line()
    {
        // 왼쪽 0, 오른쪽 1로 고르게 오르는 격자에서 0.5인 선은 가운데 세로선이다.
        const int size = 9;
        var grid = new float[size * size];
        for (int i = 0; i < grid.Length; i++)
        {
            grid[i] = (i % size) / (float)(size - 1);
        }
        // 격자점 (u, v)는 ((u + 0.5) / size, (v + 0.5) / size)에 있다. 0.4인 선은 u = 3.2.
        List<(double X0, double Y0, double X1, double Y1)> segments = CamMath.Contours(grid, size, 0.4);

        Assert.Equal(size - 1, segments.Count); // 줄 사이마다 하나
        Assert.All(segments, s =>
        {
            Assert.Equal(3.7 / size, s.X0, 6);
            Assert.Equal(3.7 / size, s.X1, 6);
            Assert.Equal(1.0 / size, Math.Abs(s.Y1 - s.Y0), 6);
        });
        Assert.Empty(CamMath.Contours(grid, size, 2.0)); // 닿지 않는 값
    }

    [Fact]
    public void Contour_around_a_single_peak_is_closed()
    {
        // 가운데만 높은 5×5: 선분의 끝점마다 다른 선분이 하나씩 이어진다.
        var grid = new float[25];
        grid[12] = 1f;
        List<(double X0, double Y0, double X1, double Y1)> segments = CamMath.Contours(grid, 5, 0.5);

        Assert.Equal(4, segments.Count);
        var ends = segments.SelectMany(s => new[] { (Math.Round(s.X0, 6), Math.Round(s.Y0, 6)), (Math.Round(s.X1, 6), Math.Round(s.Y1, 6)) });
        Assert.All(ends.GroupBy(p => p), g => Assert.Equal(2, g.Count()));
    }

    [Fact]
    public void Heat_colour_follows_jet_and_grows_more_opaque_with_the_value()
    {
        // Jet의 마디: 남색, 파랑, 청록, 초록(가운데), 노랑, 빨강, 검붉은색
        Assert.Equal((0, 0, 128), CamMath.Jet(0));
        Assert.Equal((0, 0, 255), CamMath.Jet(0.125));
        Assert.Equal((0, 255, 255), CamMath.Jet(0.375));
        Assert.Equal((128, 255, 128), CamMath.Jet(0.5));
        Assert.Equal((255, 255, 0), CamMath.Jet(0.625));
        Assert.Equal((255, 0, 0), CamMath.Jet(0.875));
        Assert.Equal((128, 0, 0), CamMath.Jet(1));
        Assert.Equal(CamMath.Jet(0), CamMath.Jet(double.NaN));

        // 0은 칠하지 않는다. 0에서 1까지가 Jet 전체다.
        Assert.Equal((0, 0, 0, 0), CamMath.HeatColor(0));

        Assert.Equal((0, 0, 0, 0), CamMath.HeatColor(double.NaN));
        (byte a1, byte r1, byte g1, byte b1) = CamMath.HeatColor(0.5);
        (byte a2, byte r2, byte g2, byte b2) = CamMath.HeatColor(1.0);
        Assert.True(a1 > 0 && a2 > a1);
        Assert.Equal(CamMath.Jet(0.5), (r1, g1, b1));
        Assert.Equal(CamMath.Jet(1), (r2, g2, b2));
        Assert.Equal(CamMath.HeatColor(1.0), CamMath.HeatColor(7.0)); // 범위 밖은 끝값
        Assert.Equal(CamMath.MaxHeatAlpha, a2);

        // 점수에 비례한 진하기: 기준점 이상은 그대로, 0.02는 거의 안 보인다. 색은 바뀌지 않는다.
        Assert.Equal(1.0, CamMath.Strength(0.57));
        Assert.Equal(0.5, CamMath.Strength(0.25), 6);
        Assert.Equal(0.0, CamMath.Strength(double.NaN));
        (byte faint, byte fr, byte fg, byte fb) = CamMath.HeatColor(1.0, CamMath.Strength(0.02));
        Assert.InRange(faint, 0, 4);
        Assert.Equal(CamMath.HeatColor(1.0) with { A = faint }, (faint, fr, fg, fb));
        Assert.True(CamMath.MaxHeatAlpha <= 102, "가장 진한 곳도 영상이 60% 넘게 비쳐야 한다");
    }

    [Theory]
    [InlineData(2140, 1760, 190, 0, 1760)]
    [InlineData(1760, 2140, 0, 190, 1760)]
    [InlineData(5, 4, 0, 0, 4)]   // 5 / 2 - 4 / 2 = 0: 엔진과 같은 정수 나눗셈
    [InlineData(7, 4, 1, 0, 4)]
    public void Analyzed_square_is_the_centre_square_the_engine_crops(int width, int height, int x, int y, int side)
    {
        Assert.Equal((x, y, side), AiPreviewViewModel.AnalyzedSquare(width, height));
    }

    private static async Task<(Rig Rig, ShellViewModel Shell)> ReviewAsync(Action<FakeAi>? setup = null)
    {
        var rig = new Rig();
        setup?.Invoke(rig.Ai);
        ShellViewModel shell = ViewModelTests.CreateShell(rig);
        await rig.ToReviewAsync();
        await shell.AiPreview.LastAnalysis;
        return (rig, shell);
    }

    [Fact]
    public async Task The_overlay_is_off_until_the_user_turns_it_on()
    {
        (Rig rig, ShellViewModel shell) = await ReviewAsync();
        AiPreviewViewModel ai = shell.AiPreview;

        Assert.Equal("Infiltration", ai.SelectedFinding?.Label);
        Assert.Equal(AiOverlayMode.Off, ai.OverlayMode);
        Assert.Null(ai.Overlay);
        Assert.Equal("", ai.OverlayText);
        ai.OverlayMode = AiOverlayMode.Heatmap;
        AiOverlayVisual overlay = Assert.IsType<AiOverlayVisual>(ai.Overlay);
        Assert.Equal((AiOverlayMode.Heatmap, "Infiltration", 2, 2), (overlay.Mode, overlay.Label, overlay.Width, overlay.Height));
        Assert.Equal([0f, 1f / 3f, 0f, 1f], overlay.Values); // 양수인 칸만
        (int x, int y, int side) = AiPreviewViewModel.AnalyzedSquare(rig.Workflow.CurrentImage!.Width, rig.Workflow.CurrentImage.Height);
        Assert.Equal((x, y, side), (overlay.CropX, overlay.CropY, overlay.CropSide));
        Assert.Contains("Infiltration", ai.OverlayText);
        Assert.Contains("병변 위치가 아닙니다", ai.OverlayText);
    }

    [Fact]
    public async Task Choosing_another_finding_or_mode_changes_what_is_drawn()
    {
        (_, ShellViewModel shell) = await ReviewAsync();
        AiPreviewViewModel ai = shell.AiPreview;
        ai.OverlayMode = AiOverlayMode.Heatmap;

        ai.SelectedFinding = ai.Findings.Single(f => f.Label == "Cardiomegaly");
        Assert.Equal("Cardiomegaly", ai.Overlay?.Label);
        Assert.Equal([0f, 0f, 0f, 1f], ai.Overlay!.Values);

        Assert.True(ai.ShowHeatLegend && !ai.ShowContourLegend, "히트맵일 때는 색 범례만");
        Assert.Equal(0.82, ai.Overlay!.Strength, 3); // Cardiomegaly 0.41: 기준점 아래라 조금 옅게
        Assert.Contains("옅게", ai.OverlayText);
        ai.SelectedFinding = ai.Findings.Single(f => f.Label == "Infiltration"); // 0.57
        Assert.Equal(1.0, ai.Overlay!.Strength);
        Assert.DoesNotContain("옅게", ai.OverlayText);
        ai.SelectedFinding = ai.Findings.Single(f => f.Label == "Mass"); // 0.17
        Assert.Equal(0.34, ai.Overlay!.Strength, 3);
        Assert.Equal([0f, 0f, 0f, 0f], ai.Overlay!.Values); // 지도가 모두 음수: 그릴 것이 없다
        Assert.Contains("그릴 것이 없습니다", ai.OverlayText);
        ai.SelectedFinding = ai.Findings.Single(f => f.Label == "Cardiomegaly");
        ai.OverlayModeIndex = 2;
        Assert.Equal(AiOverlayMode.Contour, ai.Overlay?.Mode);
        Assert.True(ai.ShowContourLegend && !ai.ShowHeatLegend, "윤곽선일 때는 선 범례만");

        ai.OverlayModeIndex = 0;
        Assert.Null(ai.Overlay);
        Assert.Equal("", ai.OverlayText);

        Assert.False(ai.ShowHeatLegend || ai.ShowContourLegend, "끄면 범례도 없다");
        ai.OverlayModeIndex = 9; // 없는 값은 무시한다
        Assert.Equal(AiOverlayMode.Off, ai.OverlayMode);

        ai.OverlayMode = AiOverlayMode.Heatmap;
        ai.SelectedFinding = null;
        Assert.Null(ai.Overlay);
        Assert.Contains("소견을 누르면", ai.OverlayText);
    }

    [Fact]
    public async Task A_model_file_without_maps_keeps_the_scores_and_only_the_overlay_is_off()
    {
        (Rig rig, ShellViewModel shell) = await ReviewAsync(ai => ai.WithCams = false);
        AiPreviewViewModel ai = shell.AiPreview;

        Assert.Equal(3, ai.Findings.Count);
        Assert.Null(ai.Overlay);
        Assert.Contains("히트맵 출력이 없습니다", ai.OverlayText);

        await shell.Review.SendCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Done, rig.Workflow.State);
    }

    [Fact]
    public async Task The_overlay_goes_away_with_the_image_and_comes_back_for_the_next_one()
    {
        (Rig rig, ShellViewModel shell) = await ReviewAsync();
        AiPreviewViewModel ai = shell.AiPreview;
        ai.OverlayMode = AiOverlayMode.Contour;
        AiOverlayVisual first = ai.Overlay!;

        // 돌리면 새 영상이라 다시 분석한다. 고른 표시 방법은 남는다.
        await shell.Review.RotateRightCommand.ExecuteAsync(null);
        await ai.LastAnalysis;
        Assert.NotSame(first, ai.Overlay);
        Assert.Equal(AiOverlayMode.Contour, ai.Overlay?.Mode);
        (int x, int y, int side) = AiPreviewViewModel.AnalyzedSquare(rig.Workflow.CurrentImage!.Width, rig.Workflow.CurrentImage.Height);
        Assert.Equal((x, y, side), (ai.Overlay!.CropX, ai.Overlay.CropY, ai.Overlay.CropSide));

        await shell.Review.SendCommand.ExecuteAsync(null);
        shell.Review.NextStudyCommand.Execute(null);
        Assert.Null(ai.Overlay);
        Assert.Equal("", ai.OverlayText);
        Assert.Null(ai.SelectedFinding);
    }

    [Fact]
    public async Task Missing_model_or_failed_inference_leaves_no_overlay()
    {
        (_, ShellViewModel without) = await ReviewAsync(ai => ai.IsAvailable = false);
        Assert.Null(without.AiPreview.Overlay);
        Assert.Equal("", without.AiPreview.OverlayText);

        (_, ShellViewModel failed) = await ReviewAsync(ai => ai.Error = new AcqCore.Ai.AiException("깨짐"));
        Assert.Null(failed.AiPreview.Overlay);
        Assert.Equal("", failed.AiPreview.OverlayText);
    }

    [Fact]
    public async Task Saving_does_not_put_the_overlay_into_the_file()
    {
        // 히트맵은 화면에만 그린다. 저장 요청에 가는 영상은 검토한 영상 그대로다.
        (Rig rig, ShellViewModel shell) = await ReviewAsync();
        shell.AiPreview.OverlayMode = AiOverlayMode.Heatmap;
        Assert.NotNull(shell.AiPreview.Overlay);
        var reviewed = rig.Workflow.CurrentImage;

        await shell.Review.SendCommand.ExecuteAsync(null);

        Assert.Same(reviewed, Assert.Single(rig.Dicom.Saved).Image);
    }
}
