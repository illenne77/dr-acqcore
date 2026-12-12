using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AcqCore.App.Services;

namespace AcqCore.App.Controls;

/// <summary>
/// 처리된 영상을 WriteableBitmap(Gray8)에 복사 없이 그려 보여 준다.
/// UI 스레드에서 Lock으로 BackBuffer를 잡고, 작업 스레드에서 엔진이 그 자리에 바로 그린 뒤,
/// UI 스레드에서 AddDirtyRect와 Unlock을 부른다.
/// </summary>
public sealed class ProcessedImageView : Image
{
    public static readonly DependencyProperty ImageProperty = DependencyProperty.Register(
        nameof(Image), typeof(IProcessedImage), typeof(ProcessedImageView),
        new PropertyMetadata(null, (d, _) => ((ProcessedImageView)d).OnImageChanged()));

    private int _generation;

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

    private async void OnImageChanged()
    {
        int generation = ++_generation;
        IProcessedImage? image = Image;
        if (image is null)
        {
            Source = null;
            return;
        }
        try
        {
            WindowSetting window = image.AutoWindow();
            var bitmap = new WriteableBitmap(image.Width, image.Height, 96, 96, PixelFormats.Gray8, null);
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
            if (rendered && generation == _generation)
            {
                Source = bitmap;
            }
        }
        catch (ObjectDisposedException)
        {
            // 그리는 사이에 영상이 버려졌다. 다음 영상이 오면 다시 그린다.
        }
    }
}

/// <summary>뷰모델이 다른 스레드의 이벤트를 WPF UI 스레드로 옮긴다.</summary>
public sealed class WpfUiDispatcher(System.Windows.Threading.Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action) => dispatcher.BeginInvoke(action);
}
