using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AcqCore.App.Services;
using AcqCore.App.ViewModels;

namespace AcqCore.App.Controls;

/// <summary>
/// 처리된 영상을 WriteableBitmap(Gray8)에 복사 없이 그려 보여 준다.
/// UI 스레드에서 Lock으로 BackBuffer를 잡고, 작업 스레드에서 엔진이 그 자리에 바로 그린 뒤,
/// UI 스레드에서 AddDirtyRect와 Unlock을 부른다. 영상이나 창(W/L)이 바뀌면 다시 그린다.
/// </summary>
public sealed class ProcessedImageView : Image
{
    public static readonly DependencyProperty ImageProperty = DependencyProperty.Register(
        nameof(Image), typeof(IProcessedImage), typeof(ProcessedImageView),
        new PropertyMetadata(null, (d, _) => ((ProcessedImageView)d).RequestRender()));

    /// <summary>표시 창. 너비가 0이면 영상에 맞춘 자동 창을 쓴다.</summary>
    public static readonly DependencyProperty WindowProperty = DependencyProperty.Register(
        nameof(Window), typeof(WindowSetting), typeof(ProcessedImageView),
        new PropertyMetadata(default(WindowSetting), (d, _) => ((ProcessedImageView)d).RequestRender()));

    private WriteableBitmap? _bitmap;
    private bool _rendering;
    private bool _pending;

    public ProcessedImageView()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public IProcessedImage? Image
    {
        get => (IProcessedImage?)GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public WindowSetting Window
    {
        get => (WindowSetting)GetValue(WindowProperty);
        set => SetValue(WindowProperty, value);
    }

    /// <summary>그리는 중에 또 바뀌면 끝난 뒤 한 번 더 그린다. 한 번에 하나만 그린다.</summary>
    private async void RequestRender()
    {
        if (_rendering)
        {
            _pending = true;
            return;
        }
        _rendering = true;
        try
        {
            do
            {
                _pending = false;
                try
                {
                    await RenderOnceAsync();
                }
                catch (ObjectDisposedException)
                {
                    // 그리는 사이에 영상이 버려졌다. 다음 영상이 오면 다시 그린다.
                }
            }
            while (_pending);
        }
        finally
        {
            _rendering = false;
        }
    }

    private async Task RenderOnceAsync()
    {
        IProcessedImage? image = Image;
        if (image is null)
        {
            Source = null;
            _bitmap = null;
            return;
        }
        WindowSetting window = Window;
        if (window.Width <= 0)
        {
            window = image.AutoWindow();
        }
        if (_bitmap is null || _bitmap.PixelWidth != image.Width || _bitmap.PixelHeight != image.Height)
        {
            _bitmap = new WriteableBitmap(image.Width, image.Height, 96, 96, PixelFormats.Gray8, null);
        }
        WriteableBitmap bitmap = _bitmap;
        bitmap.Lock();
        bool rendered;
        try
        {
            IntPtr backBuffer = bitmap.BackBuffer;
            int stride = bitmap.BackBufferStride;
            rendered = await Task.Run(() => image.RenderTo(backBuffer, stride, window));
            if (rendered)
            {
                bitmap.AddDirtyRect(new Int32Rect(0, 0, image.Width, image.Height));
            }
        }
        finally
        {
            bitmap.Unlock();
        }
        if (rendered && !ReferenceEquals(Source, bitmap))
        {
            Source = bitmap;
        }
    }
}

/// <summary>불량 화소 지도를 그림으로 바꾼다. 불량 화소는 흰 점이고, 긴 변이 512화소가 되게 줄인다.</summary>
public sealed class DefectMapToImageConverter : IValueConverter
{
    private const int MaxSize = 512;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DefectMapImage map || map.Width <= 0 || map.Height <= 0)
        {
            return null;
        }
        int scale = Math.Max(1, (Math.Max(map.Width, map.Height) + MaxSize - 1) / MaxSize);
        int width = (map.Width + scale - 1) / scale;
        int height = (map.Height + scale - 1) / scale;
        var pixels = new byte[width * height];
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                if (map.Map[y * map.Width + x] != 0)
                {
                    pixels[y / scale * width + x / scale] = 255;
                }
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
        bitmap.Freeze();
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>뷰모델이 다른 스레드의 이벤트를 WPF UI 스레드로 옮긴다.</summary>
public sealed class WpfUiDispatcher(System.Windows.Threading.Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action) => dispatcher.BeginInvoke(action);
}
