using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using AcqCore.Devices.Protocol;
using AcqCore.Devices.Transport;

namespace AcqCore.Devices;

/// <summary>가상 디텍터 클라이언트. 제어 채널과 영상 채널을 따로 연결한다.</summary>
public sealed class DetectorClient : IDetectorService
{
    private readonly DeviceConnection _control;
    private readonly Func<ITransport> _imageTransportFactory;
    private readonly DeviceSettings _settings;
    private readonly object _gate = new();
    private ITransport? _imageTransport;
    private CancellationTokenSource? _imageCancellation;
    private Task _imageLoop = Task.CompletedTask;
    private TaskCompletionSource? _ready;
    private TaskCompletionSource<RawFrame>? _dark;

    public DetectorClient(Func<ITransport> controlTransportFactory, Func<ITransport> imageTransportFactory, DeviceSettings settings)
    {
        _settings = settings;
        _imageTransportFactory = imageTransportFactory;
        _control = new DeviceConnection(Name, controlTransportFactory, settings);
        _control.EventReceived += OnEvent;
        _control.ConnectionLost += reason => RaiseFault(DeviceFaultKind.Disconnected, $"디텍터 제어 채널이 끊겼습니다: {reason}");
    }

    public string Name => "디텍터";
    public bool IsConnected => _control.IsConnected && _imageTransport is not null;

    public event EventHandler<DeviceFaultEventArgs>? Faulted;
    public event EventHandler<RawFrame>? ImageReceived;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectAsync().ConfigureAwait(false);
        await _control.ConnectAsync(cancellationToken).ConfigureAwait(false);
        ITransport image = _imageTransportFactory();
        try
        {
            await image.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await image.DisposeAsync().ConfigureAwait(false);
            await _control.DisconnectAsync().ConfigureAwait(false);
            throw new DeviceException(Name, DeviceFaultKind.ConnectFailed, "디텍터 영상 채널에 연결하지 못했습니다.", e);
        }
        var cancellation = new CancellationTokenSource();
        lock (_gate)
        {
            _imageTransport = image;
            _imageCancellation = cancellation;
        }
        _imageLoop = Task.Run(() => ImageLoopAsync(image, cancellation.Token), CancellationToken.None);
    }

    public async Task DisconnectAsync()
    {
        ITransport? image;
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            image = _imageTransport;
            cancellation = _imageCancellation;
            _imageTransport = null;
            _imageCancellation = null;
        }
        if (image is not null)
        {
            cancellation?.Cancel();
            await image.DisposeAsync().ConfigureAwait(false);
            try
            {
                await _imageLoop.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 끊는 중의 읽기 오류는 무시한다.
            }
            cancellation?.Dispose();
        }
        await _control.DisconnectAsync().ConfigureAwait(false);
    }

    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _ready = ready;
        }
        await _control.CommandAsync(MessageCodes.DetectorPrepare, cancellationToken: cancellationToken).ConfigureAwait(false);
        await WaitAsync(ready.Task, _settings.ReadyTimeout, "디텍터가 준비되지 않습니다.", cancellationToken).ConfigureAwait(false);
    }

    public async Task ArmAsync(CancellationToken cancellationToken = default)
    {
        await _control.CommandAsync(MessageCodes.DetectorArm, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<RawFrame> AcquireDarkAsync(CancellationToken cancellationToken = default)
    {
        var dark = new TaskCompletionSource<RawFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _dark = dark;
        }
        await _control.CommandAsync(MessageCodes.DetectorAcquireDark, cancellationToken: cancellationToken).ConfigureAwait(false);
        await WaitAsync(dark.Task, _settings.ImageTimeout, "다크 프레임이 오지 않습니다.", cancellationToken).ConfigureAwait(false);
        return await dark.Task.ConfigureAwait(false);
    }

    private async Task WaitAsync(Task task, TimeSpan timeout, string timeoutMessage, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new DeviceException(Name, DeviceFaultKind.Timeout, timeoutMessage, e);
        }
    }

    private void OnEvent(Frame frame)
    {
        switch (frame.Code)
        {
            case MessageCodes.DetectorReady:
                TaskCompletionSource? ready;
                lock (_gate)
                {
                    ready = _ready;
                    _ready = null;
                }
                ready?.TrySetResult();
                break;
            case MessageCodes.DetectorError:
                byte code = frame.Payload.Length > 0 ? frame.Payload.Span[0] : (byte)0;
                RaiseFault(DeviceFaultKind.DeviceError, $"디텍터 오류 (코드 {code})");
                break;
        }
    }

    private async Task ImageLoopAsync(ITransport transport, CancellationToken cancellationToken)
    {
        bool insideFrame = false;
        string reason = "디텍터가 영상 채널을 닫았습니다.";
        try
        {
            PipeReader reader = transport.Input;
            while (true)
            {
                insideFrame = false;
                ReadResult headerResult = await reader.ReadAtLeastAsync(ImageHeader.Size, cancellationToken).ConfigureAwait(false);
                if (headerResult.Buffer.Length < ImageHeader.Size)
                {
                    insideFrame = headerResult.Buffer.Length > 0;
                    break;
                }
                var headerBytes = new byte[ImageHeader.Size];
                headerResult.Buffer.Slice(0, ImageHeader.Size).CopyTo(headerBytes);
                reader.AdvanceTo(headerResult.Buffer.GetPosition(ImageHeader.Size));
                if (!ImageHeader.TryParse(headerBytes, out ImageHeader header))
                {
                    insideFrame = true;
                    reason = "영상 머리가 잘못됐습니다.";
                    break;
                }

                insideFrame = true;
                int byteCount = (int)header.PayloadBytes;
                ReadResult pixelResult = await reader.ReadAtLeastAsync(byteCount, cancellationToken).ConfigureAwait(false);
                if (pixelResult.Buffer.Length < byteCount)
                {
                    break;
                }
                var pixels = new ushort[header.Width * header.Height];
                pixelResult.Buffer.Slice(0, byteCount).CopyTo(MemoryMarshal.AsBytes(pixels.AsSpan())); // 리틀 엔디언 그대로
                reader.AdvanceTo(pixelResult.Buffer.GetPosition(byteCount));

                var frame = new RawFrame(header.Width, header.Height, pixels, header.FrameNumber, header.Kind);
                if (header.Kind == FrameKind.Dark)
                {
                    TaskCompletionSource<RawFrame>? dark;
                    lock (_gate)
                    {
                        dark = _dark;
                        _dark = null;
                    }
                    dark?.TrySetResult(frame);
                }
                else
                {
                    ImageReceived?.Invoke(this, frame);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            reason = e.Message;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        lock (_gate)
        {
            if (ReferenceEquals(_imageTransport, transport))
            {
                _imageTransport = null;
            }
        }
        RaiseFault(insideFrame ? DeviceFaultKind.ImageTransferInterrupted : DeviceFaultKind.Disconnected,
            insideFrame ? $"영상 전송이 중간에 끊겼습니다: {reason}" : $"디텍터 영상 채널이 끊겼습니다: {reason}");
    }

    private void RaiseFault(DeviceFaultKind kind, string message)
    {
        Faulted?.Invoke(this, new DeviceFaultEventArgs(Name, kind, message));
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
    }
}
