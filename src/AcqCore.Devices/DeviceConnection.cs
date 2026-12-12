using System.Buffers;
using System.IO.Pipelines;
using AcqCore.Devices.Protocol;
using AcqCore.Devices.Transport;

namespace AcqCore.Devices;

/// <summary>
/// 제어 채널 하나. 요청을 보내고 응답을 기다리며(시간 초과, 재시도), 이벤트와 끊김을 알린다.
/// 요청은 한 번에 하나씩 보낸다.
/// </summary>
public sealed class DeviceConnection(string name, Func<ITransport> transportFactory, DeviceSettings settings) : IAsyncDisposable
{
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly object _gate = new();
    private ITransport? _transport;
    private CancellationTokenSource? _readCancellation;
    private Task _readLoop = Task.CompletedTask;
    private TaskCompletionSource<Frame>? _pending;
    private byte _pendingCode;
    private volatile bool _connected;

    public string Name { get; } = name;
    public bool IsConnected => _connected;
    public FrameParser Parser { get; private set; } = new();

    /// <summary>장비가 스스로 보낸 프레임. 수신 스레드에서 올라온다.</summary>
    public event Action<Frame>? EventReceived;

    /// <summary>우리가 끊지 않았는데 연결이 끊겼을 때 올라온다.</summary>
    public event Action<string>? ConnectionLost;

    /// <summary>연결한다. 실패하면 설정한 횟수만큼 다시 시도한다.</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectAsync().ConfigureAwait(false);
        Exception? last = null;
        for (int attempt = 0; attempt < Math.Max(1, settings.ConnectAttempts); attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(settings.ReconnectDelay, cancellationToken).ConfigureAwait(false);
            }
            ITransport transport = transportFactory();
            try
            {
                await transport.ConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                last = e;
                await transport.DisposeAsync().ConfigureAwait(false);
                continue;
            }
            var readCancellation = new CancellationTokenSource();
            lock (_gate)
            {
                _transport = transport;
                _readCancellation = readCancellation;
                Parser = new FrameParser();
                _connected = true;
            }
            _readLoop = Task.Run(() => ReadLoopAsync(transport, readCancellation.Token), CancellationToken.None);
            return;
        }
        throw new DeviceException(Name, DeviceFaultKind.ConnectFailed, $"{Name}에 연결하지 못했습니다.", last);
    }

    public async Task DisconnectAsync()
    {
        ITransport? transport;
        CancellationTokenSource? readCancellation;
        lock (_gate)
        {
            transport = _transport;
            readCancellation = _readCancellation;
            _transport = null;
            _readCancellation = null;
            _connected = false;
        }
        if (transport is null)
        {
            return;
        }
        readCancellation?.Cancel();
        await transport.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _readLoop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 끊는 중의 읽기 오류는 무시한다.
        }
        readCancellation?.Dispose();
        FailPending(new DeviceException(Name, DeviceFaultKind.Disconnected, $"{Name} 연결을 끊었습니다."));
    }

    /// <summary>
    /// 명령을 보내고 응답을 받는다. 장비가 거절하면 DeviceException(CommandRejected),
    /// 응답이 없으면 DeviceException(Timeout), 끊기면 DeviceException(Disconnected).
    /// </summary>
    public async Task<ReadOnlyMemory<byte>> CommandAsync(byte code, ReadOnlyMemory<byte> payload = default,
        bool allowRetry = true, CancellationToken cancellationToken = default)
    {
        await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[] bytes = FrameCodec.Encode(new Frame(code, payload));
            int attempts = allowRetry ? settings.MaxRetries + 1 : 1;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                ITransport transport;
                var completion = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    transport = _transport ?? throw new DeviceException(Name, DeviceFaultKind.Disconnected, $"{Name}이(가) 연결되어 있지 않습니다.");
                    _pending = completion;
                    _pendingCode = MessageCodes.ResponseTo(code);
                }
                try
                {
                    await transport.SendAsync(bytes, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException and not DeviceException)
                {
                    throw new DeviceException(Name, DeviceFaultKind.Disconnected, $"{Name}에 명령을 보내지 못했습니다.", e);
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task finished = await Task.WhenAny(completion.Task, Task.Delay(settings.ResponseTimeout, timeout.Token)).ConfigureAwait(false);
                timeout.Cancel();
                if (finished == completion.Task)
                {
                    Frame response = await completion.Task.ConfigureAwait(false);
                    var result = response.Payload.Length > 0 ? (ResultCode)response.Payload.Span[0] : ResultCode.Ok;
                    if (result != ResultCode.Ok)
                    {
                        throw new DeviceException(Name, DeviceFaultKind.CommandRejected, $"{Name}이(가) 명령 0x{code:X2}를 거절했습니다: {result}");
                    }
                    return response.Payload.Length > 1 ? response.Payload[1..] : ReadOnlyMemory<byte>.Empty;
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
            throw new DeviceException(Name, DeviceFaultKind.Timeout, $"{Name}이(가) 명령 0x{code:X2}에 응답하지 않습니다.");
        }
        finally
        {
            lock (_gate)
            {
                _pending = null;
            }
            _requestLock.Release();
        }
    }

    private async Task ReadLoopAsync(ITransport transport, CancellationToken cancellationToken)
    {
        string reason = "장비가 연결을 닫았습니다.";
        try
        {
            PipeReader reader = transport.Input;
            FrameParser parser = Parser;
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;
                while (parser.TryRead(ref buffer, out Frame frame))
                {
                    Dispatch(frame);
                }
                reader.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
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
        bool wasCurrent;
        lock (_gate)
        {
            wasCurrent = ReferenceEquals(_transport, transport);
            if (wasCurrent)
            {
                _connected = false;
            }
        }
        if (wasCurrent)
        {
            FailPending(new DeviceException(Name, DeviceFaultKind.Disconnected, $"{Name} 연결이 끊겼습니다: {reason}"));
            ConnectionLost?.Invoke(reason);
        }
    }

    private void Dispatch(Frame frame)
    {
        if (frame.IsEvent)
        {
            EventReceived?.Invoke(frame);
            return;
        }
        TaskCompletionSource<Frame>? pending;
        lock (_gate)
        {
            pending = frame.Code == _pendingCode ? _pending : null;
        }
        pending?.TrySetResult(frame); // 기다리는 요청이 없는 늦은 응답은 버린다
    }

    private void FailPending(Exception error)
    {
        TaskCompletionSource<Frame>? pending;
        lock (_gate)
        {
            pending = _pending;
        }
        pending?.TrySetException(error);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
    }
}
