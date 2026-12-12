using AcqCore.App.Controls;
using AcqCore.App.Services;
using AcqCore.App.ViewModels;

namespace AcqCore.App.Tests;

// 줌·팬 계산은 화면 없이 숫자로 확인한다. 영상 2000×1000, 보기 영역 800×600을 기본으로 쓴다.
public class ViewMathTests
{
    private const double ImageW = 2000;
    private const double ImageH = 1000;
    private const double ViewW = 800;
    private const double ViewH = 600;

    [Fact]
    public void Fit_scale_uses_the_tighter_direction()
    {
        Assert.Equal(0.4, ViewMath.FitScale(ImageW, ImageH, ViewW, ViewH), 9);
        Assert.Equal(0.3, ViewMath.FitScale(1000, 2000, ViewW, ViewH), 9);
        Assert.Equal(0, ViewMath.FitScale(0, ImageH, ViewW, ViewH));
        Assert.Equal(0, ViewMath.FitScale(ImageW, ImageH, ViewW, 0));
    }

    [Fact]
    public void Fit_places_the_image_centre_at_the_view_centre()
    {
        (double x, double y) = ViewMath.ImageToView(ViewState.Fit, ImageW / 2, ImageH / 2, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(400, x, 9);
        Assert.Equal(300, y, 9);

        // 왼쪽 위 화소는 위아래로 남는 띠만큼 내려온 곳에 온다: (600 - 1000×0.4) / 2 = 100
        (x, y) = ViewMath.ImageToView(ViewState.Fit, 0, 0, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(0, x, 9);
        Assert.Equal(100, y, 9);
    }

    [Theory]
    [InlineData(100, 150)]
    [InlineData(400, 300)]
    [InlineData(700, 450)]
    public void Zooming_keeps_the_image_point_under_the_cursor(double cursorX, double cursorY)
    {
        (double beforeX, double beforeY) = ViewMath.ViewToImage(ViewState.Fit, cursorX, cursorY, ImageW, ImageH, ViewW, ViewH);

        // 4배까지 키우면 양쪽 방향 모두 영상이 보기 영역보다 커서 팬 제한에 걸리지 않는다.
        ViewState zoomed = ViewMath.ZoomAt(ViewState.Fit, 4, cursorX, cursorY, ImageW, ImageH, ViewW, ViewH);
        (double afterX, double afterY) = ViewMath.ViewToImage(zoomed, cursorX, cursorY, ImageW, ImageH, ViewW, ViewH);

        Assert.Equal(4, zoomed.Zoom, 9);
        Assert.Equal(beforeX, afterX, 6);
        Assert.Equal(beforeY, afterY, 6);
    }

    [Fact]
    public void Zoom_is_limited_to_fit_and_to_the_maximum()
    {
        ViewState smaller = ViewMath.ZoomAt(ViewState.Fit, 0.5, 400, 300, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(ViewState.Fit, smaller);

        ViewState huge = ViewMath.ZoomAt(ViewState.Fit, 1000, 400, 300, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(ViewMath.MaxZoom, huge.Zoom);
    }

    [Fact]
    public void Zooming_back_out_to_fit_recentres_the_image()
    {
        ViewState zoomed = ViewMath.ZoomAt(ViewState.Fit, 4, 100, 150, ImageW, ImageH, ViewW, ViewH);
        Assert.NotEqual(0, zoomed.PanX);

        ViewState back = ViewMath.ZoomAt(zoomed, 0.25, 700, 500, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(1, back.Zoom, 9);
        Assert.Equal(0, back.PanX, 9);
        Assert.Equal(0, back.PanY, 9);
    }

    [Fact]
    public void Pan_cannot_leave_an_empty_gap()
    {
        // 2배: 영상은 1600×800으로 그려진다. 가로는 (1600-800)/2 = 400, 세로는 (800-600)/2 = 100까지만 움직인다.
        var zoomed = new ViewState(2, 0, 0);
        ViewState far = ViewMath.Pan(zoomed, 5000, -5000, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(400, far.PanX, 9);
        Assert.Equal(-100, far.PanY, 9);

        ViewState small = ViewMath.Pan(zoomed, 30, 20, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(30, small.PanX, 9);
        Assert.Equal(20, small.PanY, 9);
    }

    [Fact]
    public void Pan_does_nothing_in_a_direction_where_the_image_is_smaller_than_the_view()
    {
        // 화면 맞춤에서는 가로가 꽉 차고 세로는 남는다. 어느 쪽으로도 움직이지 않는다.
        ViewState moved = ViewMath.Pan(ViewState.Fit, 50, 50, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(ViewState.Fit, moved);

        // 1.2배: 가로만 보기 영역보다 크다(960 > 800, 480 < 600).
        ViewState wide = ViewMath.Pan(new ViewState(1.2, 0, 0), 50, 50, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(50, wide.PanX, 9);
        Assert.Equal(0, wide.PanY, 9);
    }

    [Fact]
    public void A_smaller_view_pulls_the_pan_back_inside_the_limit()
    {
        var state = new ViewState(2, 400, 100);
        ViewState clamped = ViewMath.Clamp(state, ImageW, ImageH, 1600, 600);
        // 보기 영역 1600×600: 맞춤 배율 0.6, 2배면 2400×1200. 제한은 가로 400, 세로 300.
        Assert.Equal(400, clamped.PanX, 9);
        Assert.Equal(100, clamped.PanY, 9);

        clamped = ViewMath.Clamp(state, ImageW, ImageH, 2000, 1000);
        // 보기 영역 2000×1000: 맞춤 배율 1, 2배면 4000×2000. 제한은 가로 1000, 세로 500이라 그대로다.
        Assert.Equal(state, clamped);
    }

    [Fact]
    public void View_and_image_coordinates_round_trip()
    {
        var state = new ViewState(3, -120, 45);
        (double vx, double vy) = ViewMath.ImageToView(state, 1234, 321, ImageW, ImageH, ViewW, ViewH);
        (double ix, double iy) = ViewMath.ViewToImage(state, vx, vy, ImageW, ImageH, ViewW, ViewH);
        Assert.Equal(1234, ix, 6);
        Assert.Equal(321, iy, 6);
    }

    [Fact]
    public void Dragging_right_widens_the_window_and_dragging_down_raises_the_centre()
    {
        var start = new WindowSetting(20000, 2560, Invert: true);

        WindowSetting next = ViewMath.DragWindow(start, 10, 5);
        // 한 화소에 너비의 1/256 = 10
        Assert.Equal(2660, next.Width, 9);
        Assert.Equal(20050, next.Center, 9);
        Assert.True(next.Invert);

        WindowSetting same = ViewMath.DragWindow(start, 0, 0);
        Assert.Equal(start, same);
    }

    [Fact]
    public void Window_drag_stays_inside_the_16_bit_range_and_never_stalls_on_a_narrow_window()
    {
        WindowSetting low = ViewMath.DragWindow(new WindowSetting(100, 2560), -100000, -100000);
        Assert.Equal(1, low.Width);
        Assert.Equal(0, low.Center);

        WindowSetting high = ViewMath.DragWindow(new WindowSetting(65000, 60000), 100000, 100000);
        Assert.Equal(65535, high.Width);
        Assert.Equal(65535, high.Center);

        // 너비가 아주 좁아도 한 화소에 1은 움직인다.
        WindowSetting narrow = ViewMath.DragWindow(new WindowSetting(100, 1), 7, 0);
        Assert.Equal(8, narrow.Width, 9);
    }

    [Fact]
    public async Task A_new_exposure_resets_the_view_but_reprocessing_keeps_it()
    {
        var rig = new Rig();
        ShellViewModel shell = ViewModelTests.CreateShell(rig);
        ReviewViewModel review = shell.Review;
        Assert.False(review.FitViewCommand.CanExecute(null));

        await shell.ConnectCommand.ExecuteAsync(null);
        shell.Worklist.SelectedItem = shell.Worklist.Items[0];
        shell.Worklist.SelectCommand.Execute(null);
        await shell.Acquisition.PrepareCommand.ExecuteAsync(null);
        int before = review.ViewResetToken;
        await shell.Acquisition.ExposeCommand.ExecuteAsync(null);
        int afterExposure = review.ViewResetToken;
        Assert.Equal(before + 1, afterExposure);

        // 처리 단계만 바꾸면 보던 자리를 그대로 둔다.
        review.DenoiseEnabled = false;
        await review.LastReprocess;
        Assert.Equal(afterExposure, review.ViewResetToken);

        // "화면 맞춤" 단추
        Assert.True(review.FitViewCommand.CanExecute(null));
        review.FitViewCommand.Execute(null);
        Assert.Equal(afterExposure + 1, review.ViewResetToken);

        // 재촬영
        shell.Acquisition.RetakeCommand.Execute(null);
        await shell.Acquisition.ExposeCommand.ExecuteAsync(null);
        Assert.Equal(afterExposure + 2, review.ViewResetToken);
    }
}
