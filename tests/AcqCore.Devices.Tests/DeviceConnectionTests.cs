using System.Buffers;
using System.IO.Pipelines;
using AcqCore.Devices.Protocol;
using AcqCore.Devices.Transport;

namespace AcqCore.Devices.Tests;

/// <summary>메모리 안에서 장비 쪽을 흉내 내는 전송 계층. 시험이 받은 프레임을 보고 응답을 넣는다.</summary>
internal sealed class FakeTransport : ITransport
{
    private readonly Pipe _toClient = new();
    private readonly FrameParser _parser = new();
    private byte[] _partial = [];

    public List<Frame> Sent { get; } = [];
    public bool FailConnect { get; set; }
    /// <summary>클라이언트가 프레임을 보낼 때마다 불린다. 응답할지는 시험이 정한다.</summary>
    public Action<FakeTransport, Frame>? OnFrame { get; set; }

    public PipeReader Input => _toClient.Reader;

    public Task ConnectAsync(CancellationToken cancellationToken) =>
        FailConnect ? Task.FromException(new IOException("연결 거부")) : Task.CompletedTask;

    public ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var buffer = new ReadOnlySequence<byte>(_partial.Concat(data.ToArray()).ToArray());
        while (_parser.TryRead(ref buffer, out Frame frame))
        {
            lock (Sent)
            {
                Sent.Add(frame);
            }
            OnFrame?.Invoke(this, frame);
        }
        _partial = buffer.ToArray();
        return ValueTask.CompletedTask;
    }

    /// <summary>장비가 클라이언트에게 보내는 바이트.</summary>
    public void Push(byte[] bytes)
    {
        _toClient.Writer.Write(bytes);
        _toClient.Writer.FlushAsync().AsTask().GetAwaiter().GetResult();
    }

    public void Push(Frame frame) => Push(FrameCodec.Encode(frame));

    public void Respond(Frame request, ResultCode result = ResultCode.Ok, params byte[] extra) =>
        Push(new Frame(MessageCodes.ResponseTo(request.Code), new[] { (byte)result }.Concat(extra).ToArray()));

    /// <summary>장비가 연결을 닫는다.</summary>
    public void Close() => _toClient.Writer.Complete();

    public ValueTask DisposeAsync()
    {
        _toClient.Writer.Complete();
        return ValueTask.CompletedTask;
    }
}

public class DeviceConnectionTests
{
    private static readonly DeviceSettings Fast = new()
    {
        ResponseTimeout = TimeSpan.FromMilliseconds(80),
        MaxRetries = 2,
        ConnectAttempts = 3,
        ReconnectDelay = TimeSpan.FromMilliseconds(10),
    };

    [Fact]
    public async Task Command_returns_the_response_payload_after_the_result_byte()
    {
        var transport = new FakeTransport { OnFrame = (t, f) => t.Respond(f, ResultCode.Ok, 0x02) };
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        ReadOnlyMemory<byte> payload = await connection.CommandAsync(MessageCodes.GetStatus);

        Assert.Equal(new byte[] { 0x02 }, payload.ToArray());
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task Rejected_command_throws_CommandRejected()
    {
        var transport = new FakeTransport { OnFrame = (t, f) => t.Respond(f, ResultCode.InvalidState) };
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.CommandAsync(MessageCodes.DetectorArm));
        Assert.Equal(DeviceFaultKind.CommandRejected, error.Kind);
    }

    [Fact]
    public async Task No_response_retries_then_throws_Timeout()
    {
        var transport = new FakeTransport();
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.CommandAsync(MessageCodes.DetectorPrepare));

        Assert.Equal(DeviceFaultKind.Timeout, error.Kind);
        Assert.Equal(3, transport.Sent.Count); // 처음 1번 + 재시도 2번
    }

    [Fact]
    public async Task Retry_succeeds_when_a_later_attempt_is_answered()
    {
        int seen = 0;
        var transport = new FakeTransport
        {
            OnFrame = (t, f) =>
            {
                if (++seen == 2)
                {
                    t.Respond(f);
                }
            },
        };
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        await connection.CommandAsync(MessageCodes.DetectorPrepare);
        Assert.Equal(2, transport.Sent.Count);
    }

    [Fact]
    public async Task Commands_that_must_not_repeat_are_sent_once()
    {
        var transport = new FakeTransport();
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        var error = await Assert.ThrowsAsync<DeviceException>(
            () => connection.CommandAsync(MessageCodes.GeneratorExpose, allowRetry: false));

        Assert.Equal(DeviceFaultKind.Timeout, error.Kind);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task Corrupted_response_counts_as_no_response()
    {
        var transport = new FakeTransport
        {
            OnFrame = (t, f) =>
            {
                byte[] bytes = FrameCodec.Encode(new Frame(MessageCodes.ResponseTo(f.Code), new byte[] { 0 }));
                bytes[^1] ^= 0x55; // 체크섬을 깨뜨린다
                t.Push(bytes);
            },
        };
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        await connection.ConnectAsync();

        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.CommandAsync(MessageCodes.GetStatus));

        Assert.Equal(DeviceFaultKind.Timeout, error.Kind);
        Assert.Equal(3, connection.Parser.ChecksumErrors);
    }

    [Fact]
    public async Task Events_are_delivered_and_do_not_complete_requests()
    {
        var transport = new FakeTransport
        {
            OnFrame = (t, f) =>
            {
                t.Push(new Frame(MessageCodes.DetectorReady)); // 응답보다 이벤트가 먼저 와도 된다
                t.Respond(f);
            },
        };
        await using var connection = new DeviceConnection("장비", () => transport, Fast);
        var events = new List<byte>();
        var gotEvent = new TaskCompletionSource();
        connection.EventReceived += frame =>
        {
            events.Add(frame.Code);
            gotEvent.TrySetResult();
        };
        await connection.ConnectAsync();

        await connection.CommandAsync(MessageCodes.DetectorPrepare);
        await gotEvent.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal([MessageCodes.DetectorReady], events);
    }

    [Fact]
    public async Task Remote_close_fails_the_pending_command_and_raises_ConnectionLost()
    {
        var transport = new FakeTransport { OnFrame = (t, _) => t.Close() };
        await using var connection = new DeviceConnection("장비", () => transport, Fast with { ResponseTimeout = TimeSpan.FromSeconds(5) });
        var lost = new TaskCompletionSource<string>();
        connection.ConnectionLost += reason => lost.TrySetResult(reason);
        await connection.ConnectAsync();

        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.CommandAsync(MessageCodes.GetStatus));

        Assert.Equal(DeviceFaultKind.Disconnected, error.Kind);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public async Task Deliberate_disconnect_does_not_raise_ConnectionLost()
    {
        var transport = new FakeTransport();
        var connection = new DeviceConnection("장비", () => transport, Fast);
        bool lost = false;
        connection.ConnectionLost += _ => lost = true;
        await connection.ConnectAsync();

        await connection.DisconnectAsync();
        await Task.Delay(50);

        Assert.False(lost);
        Assert.False(connection.IsConnected);
        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.CommandAsync(MessageCodes.GetStatus));
        Assert.Equal(DeviceFaultKind.Disconnected, error.Kind);
    }

    [Fact]
    public async Task Connect_retries_and_then_reports_ConnectFailed()
    {
        int created = 0;
        await using var connection = new DeviceConnection("장비", () =>
        {
            created++;
            return new FakeTransport { FailConnect = true };
        }, Fast);

        var error = await Assert.ThrowsAsync<DeviceException>(() => connection.ConnectAsync());

        Assert.Equal(DeviceFaultKind.ConnectFailed, error.Kind);
        Assert.Equal(3, created);
    }

    [Fact]
    public async Task Reconnects_with_a_fresh_transport_after_the_link_drops()
    {
        var transports = new List<FakeTransport>();
        await using var connection = new DeviceConnection("장비", () =>
        {
            // 두 번째 연결 시도는 실패하고 세 번째에 붙는다
            var transport = new FakeTransport { FailConnect = transports.Count == 1, OnFrame = (t, f) => t.Respond(f) };
            transports.Add(transport);
            return transport;
        }, Fast);
        var lost = new TaskCompletionSource();
        connection.ConnectionLost += _ => lost.TrySetResult();

        await connection.ConnectAsync();
        transports[0].Close();
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await connection.ConnectAsync();
        await connection.CommandAsync(MessageCodes.GetStatus);

        Assert.True(connection.IsConnected);
        Assert.Equal(3, transports.Count);
        Assert.Single(transports[2].Sent);
    }
}
