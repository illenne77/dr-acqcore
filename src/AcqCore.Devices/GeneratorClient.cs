using System.Buffers.Binary;
using AcqCore.Devices.Protocol;
using AcqCore.Devices.Transport;

namespace AcqCore.Devices;

/// <summary>가상 제너레이터 클라이언트.</summary>
public sealed class GeneratorClient : IGeneratorService
{
    private readonly DeviceConnection _control;
    private readonly DeviceSettings _settings;
    private readonly object _gate = new();
    private TaskCompletionSource? _ready;
    private TaskCompletionSource? _exposure;

    public GeneratorClient(Func<ITransport> transportFactory, DeviceSettings settings)
    {
        _settings = settings;
        _control = new DeviceConnection(Name, transportFactory, settings);
        _control.EventReceived += OnEvent;
        _control.ConnectionLost += reason =>
        {
            FailExposure(new DeviceException(Name, DeviceFaultKind.Disconnected, $"제너레이터 연결이 끊겼습니다: {reason}"));
            Faulted?.Invoke(this, new DeviceFaultEventArgs(Name, DeviceFaultKind.Disconnected, $"제너레이터 연결이 끊겼습니다: {reason}"));
        };
    }

    public string Name => "제너레이터";
    public bool IsConnected => _control.IsConnected;

    public event EventHandler<DeviceFaultEventArgs>? Faulted;
    public event EventHandler? ExposureStarted;
    public event EventHandler? ExposureEnded;

    public Task ConnectAsync(CancellationToken cancellationToken = default) => _control.ConnectAsync(cancellationToken);

    public Task DisconnectAsync() => _control.DisconnectAsync();

    public async Task SetTechniqueAsync(double kilovolts, double milliampereSeconds, CancellationToken cancellationToken = default)
    {
        if (!(kilovolts > 0 && kilovolts < 6000) || !(milliampereSeconds > 0 && milliampereSeconds < 6000))
        {
            throw new ArgumentOutOfRangeException(nameof(kilovolts), "kV와 mAs는 0보다 커야 합니다.");
        }
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)Math.Round(kilovolts * 10));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)Math.Round(milliampereSeconds * 10));
        await _control.CommandAsync(MessageCodes.GeneratorSetTechnique, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task PrepAsync(CancellationToken cancellationToken = default)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _ready = ready;
        }
        await _control.CommandAsync(MessageCodes.GeneratorPrep, cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            await ready.Task.WaitAsync(_settings.ReadyTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new DeviceException(Name, DeviceFaultKind.Timeout, "제너레이터가 준비되지 않습니다.", e);
        }
    }

    public async Task ExposeAsync(CancellationToken cancellationToken = default)
    {
        var exposure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _exposure = exposure;
        }
        // 노출은 두 번 실행되면 안 되므로 응답이 없어도 다시 보내지 않는다.
        await _control.CommandAsync(MessageCodes.GeneratorExpose, allowRetry: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            await exposure.Task.WaitAsync(_settings.ExposureTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new DeviceException(Name, DeviceFaultKind.Timeout, "노출이 끝나지 않습니다.", e);
        }
    }

    private void OnEvent(Frame frame)
    {
        switch (frame.Code)
        {
            case MessageCodes.GeneratorReady:
                TaskCompletionSource? ready;
                lock (_gate)
                {
                    ready = _ready;
                    _ready = null;
                }
                ready?.TrySetResult();
                break;
            case MessageCodes.GeneratorExposureStart:
                ExposureStarted?.Invoke(this, EventArgs.Empty);
                break;
            case MessageCodes.GeneratorExposureEnd:
                ExposureEnded?.Invoke(this, EventArgs.Empty);
                TaskCompletionSource? exposure;
                lock (_gate)
                {
                    exposure = _exposure;
                    _exposure = null;
                }
                exposure?.TrySetResult();
                break;
            case MessageCodes.GeneratorInterlock:
                byte code = frame.Payload.Length > 0 ? frame.Payload.Span[0] : (byte)0;
                string message = $"제너레이터 인터록 (코드 {code})";
                FailExposure(new DeviceException(Name, DeviceFaultKind.Interlock, message));
                Faulted?.Invoke(this, new DeviceFaultEventArgs(Name, DeviceFaultKind.Interlock, message));
                break;
        }
    }

    private void FailExposure(Exception error)
    {
        TaskCompletionSource? exposure;
        lock (_gate)
        {
            exposure = _exposure;
            _exposure = null;
        }
        exposure?.TrySetException(error);
    }

    public ValueTask DisposeAsync() => _control.DisposeAsync();
}
