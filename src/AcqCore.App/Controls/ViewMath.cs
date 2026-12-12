using AcqCore.App.Services;

namespace AcqCore.App.Controls;

/// <summary>
/// 영상 보기 상태. Zoom은 화면 맞춤 대비 배율(1이 화면 맞춤)이고,
/// Pan은 영상 중심이 보기 영역 중심에서 벗어난 거리(화면 단위)다.
/// </summary>
internal readonly record struct ViewState(double Zoom, double PanX, double PanY)
{
    public static readonly ViewState Fit = new(1, 0, 0);
}

/// <summary>줌·팬과 좌표 변환 계산. 화면 요소를 모르는 순수 계산이라 단위 시험으로 확인한다.</summary>
internal static class ViewMath
{
    /// <summary>화면 맞춤보다 작게는 줄이지 않는다.</summary>
    public const double MinZoom = 1;
    public const double MaxZoom = 16;

    /// <summary>영상 전체가 보기 영역에 들어가는 배율(영상 화소 → 화면 단위). 크기가 없으면 0.</summary>
    public static double FitScale(double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || viewWidth <= 0 || viewHeight <= 0)
        {
            return 0;
        }
        return Math.Min(viewWidth / imageWidth, viewHeight / imageHeight);
    }

    /// <summary>(x, y) 자리의 영상 점이 그 자리에 머물도록 배율을 factor배 한다.</summary>
    public static ViewState ZoomAt(ViewState state, double factor, double x, double y,
        double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        double zoom = Math.Clamp(state.Zoom * factor, MinZoom, MaxZoom);
        double ratio = zoom / state.Zoom;
        double dx = x - viewWidth / 2;
        double dy = y - viewHeight / 2;
        var next = new ViewState(zoom, dx - (dx - state.PanX) * ratio, dy - (dy - state.PanY) * ratio);
        return Clamp(next, imageWidth, imageHeight, viewWidth, viewHeight);
    }

    public static ViewState Pan(ViewState state, double dx, double dy,
        double imageWidth, double imageHeight, double viewWidth, double viewHeight) =>
        Clamp(state with { PanX = state.PanX + dx, PanY = state.PanY + dy }, imageWidth, imageHeight, viewWidth, viewHeight);

    /// <summary>
    /// 빈 곳이 생기지 않게 팬을 제한한다. 영상이 보기 영역보다 작은 방향은 가운데에 둔다.
    /// </summary>
    public static ViewState Clamp(ViewState state, double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        double zoom = Math.Clamp(state.Zoom, MinZoom, MaxZoom);
        double scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * zoom;
        double limitX = Math.Max(0, (imageWidth * scale - viewWidth) / 2);
        double limitY = Math.Max(0, (imageHeight * scale - viewHeight) / 2);
        return new ViewState(zoom, Math.Clamp(state.PanX, -limitX, limitX), Math.Clamp(state.PanY, -limitY, limitY));
    }

    /// <summary>영상 화소 좌표 → 보기 영역 좌표.</summary>
    public static (double X, double Y) ImageToView(ViewState state, double imageX, double imageY,
        double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        double scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * state.Zoom;
        return (viewWidth / 2 + state.PanX + (imageX - imageWidth / 2) * scale,
                viewHeight / 2 + state.PanY + (imageY - imageHeight / 2) * scale);
    }

    /// <summary>보기 영역 좌표 → 영상 화소 좌표. 영상 밖이면 범위를 벗어난 값이 나온다.</summary>
    public static (double X, double Y) ViewToImage(ViewState state, double viewX, double viewY,
        double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        double scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * state.Zoom;
        if (scale <= 0)
        {
            return (0, 0);
        }
        return ((viewX - viewWidth / 2 - state.PanX) / scale + imageWidth / 2,
                (viewY - viewHeight / 2 - state.PanY) / scale + imageHeight / 2);
    }

    /// <summary>
    /// 마우스로 끈 거리만큼 창을 바꾼다. 오른쪽으로 끌면 너비가 넓어지고, 아래로 끌면 중심이 올라간다.
    /// 한 화소당 바뀌는 양은 끌기 시작할 때 너비의 1/256이라, 좁은 창에서는 곱게 넓은 창에서는 크게 움직인다.
    /// </summary>
    public static WindowSetting DragWindow(WindowSetting start, double dx, double dy)
    {
        double step = Math.Max(1, start.Width / 256);
        return start with
        {
            Center = Math.Clamp(start.Center + dy * step, 0, 65535),
            Width = Math.Clamp(start.Width + dx * step, 1, 65535),
        };
    }
}
