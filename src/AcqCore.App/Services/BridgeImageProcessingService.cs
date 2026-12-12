using AcqBridge;
using AcqCore.Devices;

namespace AcqCore.App.Services;

/// <summary>
/// 브리지(AcqBridge)를 감싼 처리 서비스. 네이티브를 소유하는 관리 객체는 이 파일 밖으로 나가지 않는다.
/// </summary>
public sealed class BridgeImageProcessingService : IImageProcessingService, IDisposable
{
    private readonly object _gate = new(); // 파이프라인과 보정 데이터는 한 번에 한 스레드만 쓴다
    private readonly ProcessingPipeline _pipeline = new();
    private readonly CalibrationStore _calibration = new();
    private bool _disposed;

    public bool HasDark
    {
        get { lock (_gate) { return !_disposed && _calibration.HasDark; } }
    }

    public CalibrationStatus Calibration
    {
        get
        {
            lock (_gate)
            {
                return _disposed
                    ? new CalibrationStatus(false, false, false)
                    : new CalibrationStatus(_calibration.HasDark, _calibration.HasFlat, _calibration.HasDefectMap);
            }
        }
    }

    public void SetDark(RawFrame dark)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using ManagedImage image = ManagedImage.FromPixels(dark.Pixels, dark.Width, dark.Height);
            _calibration.SetDark(image); // 복사해서 보관하므로 image는 바로 해제한다
        }
    }

    public void SetFlat(RawFrame flat)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using ManagedImage image = ManagedImage.FromPixels(flat.Pixels, flat.Width, flat.Height);
            _calibration.SetFlat(image);
        }
    }

    public void SetDefectMap(byte[] map, int width, int height)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calibration.SetDefectMap(map, width, height);
        }
    }

    public void ClearCalibration()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calibration.Clear();
        }
    }

    public void SaveCalibration(string path)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calibration.Save(path);
        }
    }

    public void LoadCalibration(string path)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calibration.Load(path);
        }
    }

    public Task<IProcessedImage> ProcessAsync(RawFrame raw, ProcessingOptions options, CancellationToken cancellationToken = default)
    {
        // 엔진 호출은 작업 스레드에서 동기로 한다.
        return Task.Run<IProcessedImage>(() =>
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                using ManagedImage input = ManagedImage.FromPixels(raw.Pixels, raw.Width, raw.Height);
                PipelineOptions pipelineOptions = _pipeline.Options;
                // 보정 데이터가 없는 단계는 끈다(없으면 엔진이 오류를 낸다).
                pipelineOptions.OffsetEnabled = options.Offset && _calibration.HasDark;
                pipelineOptions.GainEnabled = options.Gain && _calibration.HasFlat;
                pipelineOptions.DefectEnabled = options.Defect && _calibration.HasDefectMap;
                pipelineOptions.DenoiseEnabled = options.Denoise;
                pipelineOptions.EnhanceEnabled = options.Enhance;
                ManagedImage output = _pipeline.Process(input, _calibration, cancellationToken);
                StageTime[] times = _pipeline.LastTimings.Select(t => new StageTime(t.Name, t.Milliseconds)).ToArray();
                return new BridgeProcessedImage(output, times);
            }
        }, cancellationToken);
    }

    public MarkerShapeInfo GetMarkerShape(MarkerKind kind)
    {
        char letter = kind == MarkerKind.Left ? 'L' : 'R';
        double[] flat = MarkerShape.Outline(letter);
        var outline = new (double X, double Y)[flat.Length / 2];
        for (int i = 0; i < outline.Length; i++)
        {
            outline[i] = (flat[2 * i], flat[2 * i + 1]);
        }
        return new MarkerShapeInfo(outline, MarkerShape.Aspect(letter), MarkerShape.StrokeRatio, MarkerShape.OutlineRatio);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _pipeline.Dispose();
            _calibration.Dispose();
        }
    }

    private sealed class BridgeProcessedImage(ManagedImage image, IReadOnlyList<StageTime> stageTimes) : IProcessedImage
    {
        private readonly object _gate = new(); // 렌더 도중에 해제되지 않게 한다
        private bool _disposed;

        public int Width { get; } = image.Width;
        public int Height { get; } = image.Height;
        public IReadOnlyList<StageTime> StageTimes { get; } = stageTimes;

        public WindowSetting AutoWindow()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                WindowLevel level = image.AutoWindowLevel();
                return new WindowSetting(level.Center, level.Width);
            }
        }

        public ushort[] CopyPixels()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return image.ToArray();
            }
        }

        public float[] ToAiInput(int size, double low, double high, bool invert)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return image.ToAiInput(size, low, high, invert);
            }
        }

        public IProcessedImage Reorient(ImageOrientation orientation)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return new BridgeProcessedImage(image.Reorient(orientation.QuarterTurnsCw, orientation.FlipHorizontal), StageTimes);
            }
        }

        public IProcessedImage WithMarkers(IReadOnlyList<ImageMarker> markers, ushort value)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ManagedImage copy = image.Clone();
                try
                {
                    double height = MarkerRules.HeightFor(Width, Height);
                    foreach (ImageMarker marker in markers)
                    {
                        copy.DrawMarker(marker.Letter, marker.X, marker.Y, height, value);
                    }
                    return new BridgeProcessedImage(copy, StageTimes);
                }
                catch
                {
                    copy.Dispose();
                    throw;
                }
            }
        }

        public bool RenderTo(IntPtr buffer, int stride, WindowSetting window)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }
                image.RenderTo(buffer, stride, new WindowLevel(window.Center, window.Width) { Invert = window.Invert });
                return true;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    image.Dispose();
                }
            }
        }
    }
}
