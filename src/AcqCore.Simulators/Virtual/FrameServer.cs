using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using AcqCore.Devices.Protocol;

namespace AcqCore.Simulators.Virtual;

/// <summary>
/// 제어 채널 서버. 클라이언트 하나를 받아 프레임을 처리기에 넘기고, 처리기가 돌려준 응답을 보낸다.
/// 새 클라이언트가 오면 이전 연결은 닫는다.
/// </summary>
internal sealed class FrameServer(string name, int port, Func<Frame, Task<Frame?>> handler, Action onClientConnected, Action<string> log)
    : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, port);
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _gate = new();
    private TcpClient? _client;
    private Task _acceptLoop = Task.CompletedTask;

    public int Port { get; private set; }

    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                client.NoDelay = true;
                TcpClient? previous;
                lock (_gate)
                {
                    previous = _client;
                    _client = client;
                }
                previous?.Dispose();
                log($"{name}: 클라이언트 연결됨");
                onClientConnected();
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            PipeReader reader = PipeReader.Create(client.GetStream(), new StreamPipeReaderOptions(leaveOpen: true));
            var parser = new FrameParser();
            while (true)
            {
                ReadResult result = await reader.ReadAsync(_stop.Token).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;
                var frames = new List<Frame>();
                while (parser.TryRead(ref buffer, out Frame frame))
                {
                    frames.Add(frame);
                }
                reader.AdvanceTo(buffer.Start, buffer.End);
                foreach (Frame frame in frames)
                {
                    Frame? response = await handler(frame).ConfigureAwait(false);
                    if (response is { } reply)
                    {
                        await SendAsync(reply).ConfigureAwait(false);
                    }
                }
                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
        log($"{name}: 클라이언트 연결 끝");
    }

    /// <summary>지금 연결된 클라이언트에게 프레임을 보낸다. 연결이 없으면 버린다.</summary>
    public async Task SendAsync(Frame frame)
    {
        TcpClient? client;
        lock (_gate)
        {
            client = _client;
        }
        if (client is null)
        {
            return;
        }
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await client.GetStream().WriteAsync(FrameCodec.Encode(frame)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        lock (_gate)
        {
            _client?.Dispose();
            _client = null;
        }
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }
}
