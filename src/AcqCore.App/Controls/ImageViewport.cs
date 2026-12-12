using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AcqCore.App.Services;
using AcqCore.App.ViewModels;

namespace AcqCore.App.Controls;

/// <summary>
/// 영상 하나를 담고 마우스로 보는 방법을 바꾸게 한다. 영상 데이터는 건드리지 않는다.
/// 휠: 마우스 자리를 중심으로 확대·축소. 왼쪽 끌기: 이동. 오른쪽 끌기: 창 조절(가로 = 너비, 세로 = 중심).
/// 왼쪽 두 번 누르기: 화면 맞춤. 계산은 <see cref="ViewMath"/>가 한다.
/// </summary>
public sealed class ImageViewport : Border
{
    private const double WheelStep = 1.2;

    /// <summary>값이 바뀌면 화면 맞춤으로 돌아간다(새 촬영, "화면 맞춤" 단추).</summary>
    public static readonly DependencyProperty ResetTokenProperty = DependencyProperty.Register(
        nameof(ResetToken), typeof(int), typeof(ImageViewport),
        new PropertyMetadata(0, (d, _) => ((ImageViewport)d).Fit()));

    public static readonly DependencyProperty WindowCenterProperty = DependencyProperty.Register(
        nameof(WindowCenter), typeof(double), typeof(ImageViewport),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty WindowWidthProperty = DependencyProperty.Register(
        nameof(WindowWidth), typeof(double), typeof(ImageViewport),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>화면에 보일 배율 글자(영상 화소 대비). 영상이 없으면 빈 글자.</summary>
    public static readonly DependencyProperty ZoomTextProperty = DependencyProperty.Register(
        nameof(ZoomText), typeof(string), typeof(ImageViewport), new PropertyMetadata(""));

    /// <summary>영상 위에 그릴 좌우 표시.</summary>
    public static readonly DependencyProperty MarkersProperty = DependencyProperty.Register(
        nameof(Markers), typeof(IReadOnlyList<MarkerVisual>), typeof(ImageViewport),
        new PropertyMetadata(null, (d, _) => ((ImageViewport)d).DrawMarkers()));

    /// <summary>값이 있으면 다음에 누른 자리에 그 표시를 놓는다.</summary>
    public static readonly DependencyProperty PendingMarkerProperty = DependencyProperty.Register(
        nameof(PendingMarker), typeof(MarkerKind?), typeof(ImageViewport),
        new PropertyMetadata(null, (d, e) => ((ImageViewport)d).Cursor = e.NewValue is null ? null : Cursors.Cross));

    /// <summary>표시를 놓거나 옮길 때 부른다. 인자는 새 자리의 <see cref="ImageMarker"/>.</summary>
    public static readonly DependencyProperty SetMarkerCommandProperty = DependencyProperty.Register(
        nameof(SetMarkerCommand), typeof(ICommand), typeof(ImageViewport));

    /// <summary>영상 위에 그릴 AI 활성 지도(히트맵이나 윤곽선). 화면에만 그리고 영상 데이터는 건드리지 않는다.</summary>
    public static readonly DependencyProperty AiOverlayProperty = DependencyProperty.Register(
        nameof(AiOverlay), typeof(AiOverlayVisual), typeof(ImageViewport),
        new PropertyMetadata(null, (d, _) => ((ImageViewport)d).DrawAiOverlay()));

    private const int HeatmapSize = 128;   // 히트맵 그림의 한 변. 화면에서 다시 부드럽게 늘어난다
    private const int ContourGridSize = 96; // 윤곽선을 찾는 격자의 한 변
    private static readonly Pen ContourOuterPen = FrozenPen(Color.FromRgb(0xFF, 0xC8, 0x3C), 1.5); // 가장 높은 값의 50%
    private static readonly Pen ContourInnerPen = FrozenPen(Color.FromRgb(0xFF, 0x50, 0x30), 2.5); // 80%
    private static readonly Pen ContourShadowPen = FrozenPen(Color.FromArgb(0xA0, 0, 0, 0), 4.5);

    private readonly DrawingVisual _aiLayer = new();
    private AiOverlayVisual? _aiCacheFor;
    private ImageSource? _aiHeatmap;
    private Geometry? _aiContourOuter;
    private Geometry? _aiContourInner;

    private static readonly Brush MarkerFill = Brushes.White;
    private static readonly Brush MarkerEdge = Brushes.Black;

    private readonly DrawingVisual _overlay = new();
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _translate = new();
    private ViewState _state = ViewState.Fit;
    private FrameworkElement? _content;
    private Point _dragStart;
    private ViewState _panStart;
    private WindowSetting _windowStart;
    private DragMode _drag;

    private enum DragMode
    {
        None,
        Pan,
        Window,
        Marker,
    }

    private MarkerKind _draggedMarker;

    public ImageViewport()
    {
        ClipToBounds = true;
        Focusable = false;
        SizeChanged += (_, _) => Apply(_state);
        AddVisualChild(_aiLayer); // 영상 위, 좌우 표시 아래
        AddVisualChild(_overlay); // 표시는 영상 요소 위에 그린다
    }

    public IReadOnlyList<MarkerVisual>? Markers
    {
        get => (IReadOnlyList<MarkerVisual>?)GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public MarkerKind? PendingMarker
    {
        get => (MarkerKind?)GetValue(PendingMarkerProperty);
        set => SetValue(PendingMarkerProperty, value);
    }

    public ICommand? SetMarkerCommand
    {
        get => (ICommand?)GetValue(SetMarkerCommandProperty);
        set => SetValue(SetMarkerCommandProperty, value);
    }

    public AiOverlayVisual? AiOverlay
    {
        get => (AiOverlayVisual?)GetValue(AiOverlayProperty);
        set => SetValue(AiOverlayProperty, value);
    }

    protected override int VisualChildrenCount => base.VisualChildrenCount + 2;

    protected override Visual GetVisualChild(int index)
    {
        int own = index - base.VisualChildrenCount;
        return own == 0 ? _aiLayer : own == 1 ? _overlay : base.GetVisualChild(index);
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>
    /// 활성 지도를 모델이 본 정사각형 위에 그린다. 그림과 윤곽선은 지도가 바뀔 때만 다시 만들고,
    /// 줌·팬 때는 놓을 자리만 다시 계산한다.
    /// </summary>
    private void DrawAiOverlay()
    {
        using DrawingContext dc = _aiLayer.RenderOpen();
        if (AiOverlay is not { } overlay || overlay.Mode == AiOverlayMode.Off || overlay.CropSide <= 0
            || !TryGetPixelScale(out double w, out double h, out double fitPerPixel))
        {
            return;
        }
        if (!ReferenceEquals(_aiCacheFor, overlay))
        {
            _aiCacheFor = overlay;
            _aiHeatmap = null;
            _aiContourOuter = _aiContourInner = null;
            if (overlay.Mode == AiOverlayMode.Heatmap)
            {
                _aiHeatmap = BuildHeatmap(overlay);
            }
            else
            {
                float[] grid = CamMath.Upsample(overlay.Values, overlay.Width, overlay.Height, ContourGridSize);
                _aiContourOuter = BuildContour(grid, CamMath.ContourOuterLevel);
                _aiContourInner = BuildContour(grid, CamMath.ContourInnerLevel);
            }
        }
        Point topLeft = ToView(overlay.CropX, overlay.CropY, w, h, fitPerPixel);
        Point bottomRight = ToView(overlay.CropX + overlay.CropSide, overlay.CropY + overlay.CropSide, w, h, fitPerPixel);
        var rect = new Rect(topLeft, bottomRight);
        if (_aiHeatmap is not null)
        {
            dc.DrawImage(_aiHeatmap, rect);
            return;
        }
        // 윤곽선은 단위 정사각형 좌표로 만들어 두었다. 굵기가 줌에 따라 변하지 않게 점만 옮긴다.
        var toView = new MatrixTransform(rect.Width, 0, 0, rect.Height, rect.X, rect.Y);
        dc.PushOpacity(overlay.Strength); // 점수가 낮은 소견은 선도 옅게
        foreach ((Geometry? geometry, Pen pen) in new[] { (_aiContourOuter, ContourOuterPen), (_aiContourInner, ContourInnerPen) })
        {
            if (geometry is null)
            {
                continue;
            }
            Geometry placed = geometry.Clone();
            placed.Transform = toView;
            dc.DrawGeometry(null, ContourShadowPen, placed);
            dc.DrawGeometry(null, pen, placed);
        }
        dc.Pop();
    }

    private static BitmapSource BuildHeatmap(AiOverlayVisual overlay)
    {
        float[] grid = CamMath.Upsample(overlay.Values, overlay.Width, overlay.Height, HeatmapSize);
        var pixels = new byte[HeatmapSize * HeatmapSize * 4];
        for (int i = 0; i < grid.Length; i++)
        {
            (byte a, byte r, byte g, byte b) = CamMath.HeatColor(grid[i], overlay.Strength);
            // Pbgra32: 색에 불투명도를 미리 곱해 둔다.
            pixels[4 * i] = (byte)(b * a / 255);
            pixels[4 * i + 1] = (byte)(g * a / 255);
            pixels[4 * i + 2] = (byte)(r * a / 255);
            pixels[4 * i + 3] = a;
        }
        BitmapSource bitmap = BitmapSource.Create(HeatmapSize, HeatmapSize, 96, 96, PixelFormats.Pbgra32, null, pixels, HeatmapSize * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static Geometry? BuildContour(float[] grid, double level)
    {
        List<(double X0, double Y0, double X1, double Y1)> segments = CamMath.Contours(grid, ContourGridSize, level);
        if (segments.Count == 0)
        {
            return null;
        }
        var geometry = new StreamGeometry();
        using (StreamGeometryContext g = geometry.Open())
        {
            foreach ((double x0, double y0, double x1, double y1) in segments)
            {
                g.BeginFigure(new Point(x0, y0), isFilled: false, isClosed: false);
                g.LineTo(new Point(x1, y1), isStroked: true, isSmoothJoin: false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>영상 화소 좌표 ↔ 보기 영역 좌표에 쓰는 값: 영상 화소 하나가 화면 맞춤에서 차지하는 길이.</summary>
    private bool TryGetPixelScale(out double w, out double h, out double fitPerPixel)
    {
        fitPerPixel = 0;
        if (!TryGetSizes(out w, out h) || (_content as Image)?.Source is not BitmapSource bitmap || bitmap.PixelWidth <= 0)
        {
            return false;
        }
        fitPerPixel = w / bitmap.PixelWidth;
        return true;
    }

    private Point ToView(double imageX, double imageY, double w, double h, double fitPerPixel)
    {
        (double x, double y) = ViewMath.ImageToView(_state, imageX * fitPerPixel, imageY * fitPerPixel, w, h, ActualWidth, ActualHeight);
        return new Point(x, y);
    }

    private Point ToImage(Point view, double w, double h, double fitPerPixel)
    {
        (double x, double y) = ViewMath.ViewToImage(_state, view.X, view.Y, w, h, ActualWidth, ActualHeight);
        return new Point(x / fitPerPixel, y / fitPerPixel);
    }

    /// <summary>표시를 엔진이 파일에 새기는 것과 같은 꺾은선으로 그린다: 검은 테두리 위에 흰 글자.</summary>
    private void DrawMarkers()
    {
        using DrawingContext dc = _overlay.RenderOpen();
        if (Markers is not { Count: > 0 } markers || !TryGetPixelScale(out double w, out double h, out double fitPerPixel))
        {
            return;
        }
        foreach (MarkerVisual marker in markers)
        {
            double height = marker.Height * fitPerPixel * _state.Zoom;
            Point centre = ToView(marker.X, marker.Y, w, h, fitPerPixel);
            double left = centre.X - marker.Shape.Aspect * height / 2;
            double top = centre.Y - height / 2;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext g = geometry.Open())
            {
                for (int i = 0; i < marker.Shape.Outline.Count; i++)
                {
                    var point = new Point(left + marker.Shape.Outline[i].X * height, top + marker.Shape.Outline[i].Y * height);
                    if (i == 0)
                    {
                        g.BeginFigure(point, isFilled: false, isClosed: false);
                    }
                    else
                    {
                        g.LineTo(point, isStroked: true, isSmoothJoin: false);
                    }
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, MarkerPen(MarkerEdge, height * marker.Shape.OutlineRatio), geometry);
            dc.DrawGeometry(null, MarkerPen(MarkerFill, height * marker.Shape.StrokeRatio), geometry);
        }
    }

    private static Pen MarkerPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, Math.Max(1, thickness))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    /// <summary>누른 자리에 있는 표시. 글자 높이의 0.6배(화면에서 최소 12) 안이면 잡힌 것으로 본다.</summary>
    private MarkerVisual? MarkerAt(Point view)
    {
        if (Markers is not { Count: > 0 } markers || !TryGetPixelScale(out double w, out double h, out double fitPerPixel))
        {
            return null;
        }
        foreach (MarkerVisual marker in markers.Reverse())
        {
            double reach = Math.Max(12, marker.Height * fitPerPixel * _state.Zoom * 0.6);
            if ((ToView(marker.X, marker.Y, w, h, fitPerPixel) - view).Length <= reach)
            {
                return marker;
            }
        }
        return null;
    }

    private void SendMarker(MarkerKind kind, Point view)
    {
        if (SetMarkerCommand is { } command && TryGetPixelScale(out double w, out double h, out double fitPerPixel))
        {
            Point image = ToImage(view, w, h, fitPerPixel);
            command.Execute(new ImageMarker(kind, image.X, image.Y));
        }
    }

    public int ResetToken
    {
        get => (int)GetValue(ResetTokenProperty);
        set => SetValue(ResetTokenProperty, value);
    }

    public double WindowCenter
    {
        get => (double)GetValue(WindowCenterProperty);
        set => SetValue(WindowCenterProperty, value);
    }

    public double WindowWidth
    {
        get => (double)GetValue(WindowWidthProperty);
        set => SetValue(WindowWidthProperty, value);
    }

    public string ZoomText
    {
        get => (string)GetValue(ZoomTextProperty);
        private set => SetValue(ZoomTextProperty, value);
    }

    public void Fit() => Apply(ViewState.Fit);

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (_content is not null)
        {
            _content.SizeChanged -= OnContentSizeChanged;
        }
        _content = visualAdded as FrameworkElement ?? Child as FrameworkElement;
        if (_content is not null)
        {
            // 영상 요소는 화면 맞춤 크기로 가운데에 놓인다. 그 위에 배율과 이동만 더한다.
            _content.RenderTransformOrigin = new Point(0.5, 0.5);
            _content.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
            _content.SizeChanged += OnContentSizeChanged;
        }
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e) => Apply(_state);

    /// <summary>영상 요소의 놓인 크기가 곧 "화면 맞춤 크기"다. 아직 놓이지 않았으면 false.</summary>
    private bool TryGetSizes(out double contentWidth, out double contentHeight)
    {
        contentWidth = _content?.ActualWidth ?? 0;
        contentHeight = _content?.ActualHeight ?? 0;
        return contentWidth > 0 && contentHeight > 0 && ActualWidth > 0 && ActualHeight > 0;
    }

    private void Apply(ViewState state)
    {
        if (!TryGetSizes(out double w, out double h))
        {
            _state = ViewState.Fit;
            ZoomText = "";
        }
        else
        {
            _state = ViewMath.Clamp(state, w, h, ActualWidth, ActualHeight);
            double pixelWidth = (_content as Image)?.Source is BitmapSource bitmap ? bitmap.PixelWidth : 0;
            ZoomText = pixelWidth > 0 ? $"{w * _state.Zoom / pixelWidth * 100:0}%" : "";
        }
        _scale.ScaleX = _state.Zoom;
        _scale.ScaleY = _state.Zoom;
        _translate.X = _state.PanX;
        _translate.Y = _state.PanY;
        DrawAiOverlay();
        DrawMarkers();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!TryGetSizes(out double w, out double h))
        {
            return;
        }
        Point at = e.GetPosition(this);
        double factor = e.Delta > 0 ? WheelStep : 1 / WheelStep;
        Apply(ViewMath.ZoomAt(_state, factor, at.X, at.Y, w, h, ActualWidth, ActualHeight));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point at = e.GetPosition(this);
        if (PendingMarker is { } pending)
        {
            SendMarker(pending, at);
            e.Handled = true;
            return;
        }
        if (MarkerAt(at) is { } grabbed)
        {
            _draggedMarker = grabbed.Kind;
            BeginDrag(DragMode.Marker, e);
            return;
        }
        if (e.ClickCount == 2)
        {
            Fit();
            e.Handled = true;
            return;
        }
        BeginDrag(DragMode.Pan, e);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        BeginDrag(DragMode.Window, e);
    }

    private void BeginDrag(DragMode mode, MouseButtonEventArgs e)
    {
        if (_drag != DragMode.None || !TryGetSizes(out _, out _))
        {
            return;
        }
        _drag = mode;
        _dragStart = e.GetPosition(this);
        _panStart = _state;
        _windowStart = new WindowSetting(WindowCenter, WindowWidth);
        Cursor = mode == DragMode.Window ? Cursors.Cross : Cursors.SizeAll;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == DragMode.None || !TryGetSizes(out double w, out double h))
        {
            return;
        }
        Vector moved = e.GetPosition(this) - _dragStart;
        if (_drag == DragMode.Marker)
        {
            SendMarker(_draggedMarker, e.GetPosition(this));
        }
        else if (_drag == DragMode.Pan)
        {
            Apply(ViewMath.Pan(_panStart, moved.X, moved.Y, w, h, ActualWidth, ActualHeight));
        }
        else
        {
            WindowSetting next = ViewMath.DragWindow(_windowStart, moved.X, moved.Y);
            SetCurrentValue(WindowCenterProperty, next.Center);
            SetCurrentValue(WindowWidthProperty, next.Width);
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        bool ends = (_drag is DragMode.Pan or DragMode.Marker && e.ChangedButton == MouseButton.Left)
            || (_drag == DragMode.Window && e.ChangedButton == MouseButton.Right);
        if (ends)
        {
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = DragMode.None;
        Cursor = PendingMarker is null ? null : Cursors.Cross;
    }
}
