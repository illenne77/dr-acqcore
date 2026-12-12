using System.IO.Pipelines;
using System.Net.Sockets;

namespace AcqCore.Devices.Transport;

/// <summary>바이트를 주고받는 통로. TCP와 시리얼이 같은 프레임 파서를 쓰게 하는 경계다.</summary>
public interface ITransport : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken cancellationToken);

    /// <summary>받은 바이트. ConnectAsync가 끝난 뒤에 쓴다.</summary>
    PipeReader Input { get; }

    ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

public sealed class TcpTransport(string host, int port) : ITransport
{
    private TcpClient? _client;
    private NetworkStream? _stream;
    private PipeReader? _input;

    public PipeReader Input => _input ?? throw new InvalidOperationException("연결되지 않았습니다.");

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
        _stream = client.GetStream();
        _input = PipeReader.Create(_stream, new StreamPipeReaderOptions(leaveOpen: true));
    }

    public async ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        NetworkStream stream = _stream ?? throw new InvalidOperationException("연결되지 않았습니다.");
        await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        return ValueTask.CompletedTask;
    }
}
