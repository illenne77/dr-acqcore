using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AcqCore.Devices.Protocol;

namespace AcqCore.Simulators.Virtual;

public sealed record SimulatorOptions
{
    /// <summary>포트. 0이면 비어 있는 포트를 잡는다(시험용).</summary>
    public int DetectorControlPort { get; init; } = 47001;
    public int DetectorImagePort { get; init; } = 47002;
    public int GeneratorPort { get; init; } = 47003;
    public int ImageWidth { get; init; } = 1024;
    public int ImageHeight { get; init; } = 1024;
    public int Seed { get; init; } = 1;
    /// <summary>
    /// 바탕으로 쓸 공개 영상(비압축 16비트 흑백 DICOM)의 경로. 있으면 그 영상의 원래 크기를 쓰고
    /// ImageWidth·ImageHeight는 무시한다. 없거나 읽지 못하면 합성 팬텀을 쓴다.
    /// </summary>
    public string? SourceImagePath { get; init; }
    /// <summary>준비 명령부터 "준비됨"까지 걸리는 시간.</summary>
    public TimeSpan PrepareDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    public TimeSpan ExposureDuration { get; init; } = TimeSpan.FromMilliseconds(200);
}

public enum VirtualDeviceState : byte
{
    Idle = 0,
    Preparing = 1,
    Ready = 2,
    Armed = 3,
    Exposing = 4,
}

/// <summary>
/// 가상 디텍터와 가상 제너레이터. 한 프로세스 안에 있어 제너레이터의 노출이 디텍터의 영상 전송을 일으킨다.
/// 창과 무관하게 돌아, 통합 시험이 프로세스 안에서 그대로 띄운다.
/// </summary>
public sealed class SimulatorHost : IAsyncDisposable
{
    private readonly SimulatorOptions _options;
    private readonly FrameServer _detector;
    private readonly FrameServer _generator;
    private readonly TcpListener _imageListener;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private TcpClient? _imageClient;
    private Task _imageAcceptLoop = Task.CompletedTask;
    private VirtualDeviceState _detectorState;
    private VirtualDeviceState _generatorState;
    private double _milliampereSeconds = 10;
    private double _kilovolts = 80;
    private uint _frameNumber;
    private bool _interlockOnNextExposure;
    private bool _dropNextImage;
    private bool _objectPresent = true;
    private DateTime _stallUntilUtc = DateTime.MinValue;

    public SimulatorHost(SimulatorOptions? options = null)
    {
        _options = options ?? new SimulatorOptions();
        Phantom = CreatePhantom(_options, out string source);
        ImageSource = source;
        _detector = new FrameServer("디텍터", _options.DetectorControlPort, HandleDetectorAsync,
            () => SetDetectorState(VirtualDeviceState.Idle), Write);
        _generator = new FrameServer("제너레이터", _options.GeneratorPort, HandleGeneratorAsync,
            () => SetGeneratorState(VirtualDeviceState.Idle), Write);
        _imageListener = new TcpListener(IPAddress.Loopback, _options.DetectorImagePort);
    }

    public PhantomSource Phantom { get; }
    /// <summary>영상의 바탕이 무엇인지 사람이 읽게 적은 것.</summary>
    public string ImageSource { get; }
    /// <summary>false면 디텍터 앞에 아무것도 없다: 노출하면 플랫 프레임이 나온다(보정용).</summary>
    public bool ObjectPresent
    {
        get { lock (_gate) { return _objectPresent; } }
        set
        {
            lock (_gate) { _objectPresent = value; }
            Write(value ? "피사체를 놓음" : "피사체를 치움(플랫 촬영용)");
        }
    }
    public int DetectorControlPort => _detector.Port;
    public int DetectorImagePort { get; private set; }
    public int GeneratorPort => _generator.Port;
    public VirtualDeviceState DetectorState { get { lock (_gate) { return _detectorState; } } }
    public VirtualDeviceState GeneratorState { get { lock (_gate) { return _generatorState; } } }
    public (double Kilovolts, double MilliampereSeconds) Technique { get { lock (_gate) { return (_kilovolts, _milliampereSeconds); } } }

    /// <summary>사람이 읽는 기록. 아무 스레드에서나 올라온다.</summary>
    public event Action<string>? Log;
    /// <summary>장비 상태가 바뀌면 올라온다. 아무 스레드에서나 올라온다.</summary>
    public event Action? StateChanged;

    public void Start()
    {
        _detector.Start();
        _generator.Start();
        _imageListener.Start();
        DetectorImagePort = ((IPEndPoint)_imageListener.LocalEndpoint).Port;
        _imageAcceptLoop = Task.Run(AcceptImageClientsAsync);
        Write($"시뮬레이터 시작: 디텍터 {DetectorControlPort}/{DetectorImagePort}, 제너레이터 {GeneratorPort}");
        Write($"영상 바탕: {ImageSource} ({Phantom.Width}×{Phantom.Height})");
    }

    // ---- 오류 주입 ----

    /// <summary>다음 노출에서 인터록 오류를 낸다.</summary>
    public void InjectInterlockOnNextExposure()
    {
        lock (_gate) { _interlockOnNextExposure = true; }
        Write("오류 주입: 다음 노출에서 인터록");
    }

    /// <summary>다음 노출 영상을 절반만 보내고 영상 채널을 끊는다.</summary>
    public void InjectImageDropOnNextTransfer()
    {
        lock (_gate) { _dropNextImage = true; }
        Write("오류 주입: 다음 영상 전송 중 끊김");
    }

    /// <summary>주어진 시간 동안 모든 명령의 응답을 늦춘다.</summary>
    public void StallResponses(TimeSpan duration)
    {
        lock (_gate) { _stallUntilUtc = DateTime.UtcNow + duration; }
        Write($"오류 주입: {duration.TotalSeconds:0.#}초 동안 응답 지연");
    }

    // ---- 디텍터 ----

    private async Task<Frame?> HandleDetectorAsync(Frame request)
    {
        await StallIfInjectedAsync().ConfigureAwait(false);
        switch (request.Code)
        {
            case MessageCodes.GetStatus:
                return Respond(request, ResultCode.Ok, (byte)DetectorState);
            case MessageCodes.DetectorPrepare:
                SetDetectorState(VirtualDeviceState.Preparing);
                _ = AfterAsync(_options.PrepareDelay, async () =>
                {
                    SetDetectorState(VirtualDeviceState.Ready);
                    await _detector.SendAsync(new Frame(MessageCodes.DetectorReady)).ConfigureAwait(false);
                });
                return Respond(request, ResultCode.Ok);
            case MessageCodes.DetectorArm:
                lock (_gate)
                {
                    if (_detectorState != VirtualDeviceState.Ready)
                    {
                        return Respond(request, ResultCode.InvalidState);
                    }
                }
                SetDetectorState(VirtualDeviceState.Armed);
                return Respond(request, ResultCode.Ok);
            case MessageCodes.DetectorAcquireDark:
                if (DetectorState is not (VirtualDeviceState.Ready or VirtualDeviceState.Armed))
                {
                    return Respond(request, ResultCode.InvalidState);
                }
                _ = AfterAsync(TimeSpan.Zero, () => SendImageAsync(FrameKind.Dark, Phantom.CreateDark(), allowDrop: false));
                return Respond(request, ResultCode.Ok);
            default:
                return Respond(request, ResultCode.UnknownCommand);
        }
    }

    private async Task SendImageAsync(FrameKind kind, ushort[] pixels, bool allowDrop)
    {
        uint frameNumber;
        bool drop;
        TcpClient? client;
        lock (_gate)
        {
            frameNumber = ++_frameNumber;
            drop = allowDrop && _dropNextImage;
            if (drop)
            {
                _dropNextImage = false;
            }
            client = _imageClient;
        }
        if (client is null)
        {
            Write("디텍터: 영상 채널에 연결된 클라이언트가 없어 영상을 버림");
            return;
        }

        var start = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(start, frameNumber);
        start[4] = (byte)kind;
        await _detector.SendAsync(new Frame(MessageCodes.DetectorImageStart, start)).ConfigureAwait(false);

        var header = new byte[ImageHeader.Size];
        new ImageHeader(Phantom.Width, Phantom.Height, 16, kind, frameNumber, (uint)(pixels.Length * 2)).Write(header);
        byte[] body = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        try
        {
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(header).ConfigureAwait(false);
            if (drop)
            {
                await stream.WriteAsync(body.AsMemory(0, body.Length / 2)).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                lock (_gate)
                {
                    _imageClient = null;
                }
                client.Dispose();
                SetDetectorState(VirtualDeviceState.Idle);
                Write($"디텍터: 영상 {frameNumber} 전송 중 끊음(주입)");
                return;
            }
            await stream.WriteAsync(body).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            Write($"디텍터: 영상 전송 실패 ({e.Message})");
            return;
        }

        var end = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(end, frameNumber);
        await _detector.SendAsync(new Frame(MessageCodes.DetectorImageEnd, end)).ConfigureAwait(false);
        if (kind == FrameKind.Exposure)
        {
            SetDetectorState(VirtualDeviceState.Ready);
        }
        Write($"디텍터: {(kind == FrameKind.Dark ? "다크" : "노출")} 영상 {frameNumber} 전송");
    }

    private async Task AcceptImageClientsAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client = await _imageListener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                client.NoDelay = true;
                TcpClient? previous;
                lock (_gate)
                {
                    previous = _imageClient;
                    _imageClient = client;
                }
                previous?.Dispose();
                Write("디텍터: 영상 채널 연결됨");
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    // ---- 제너레이터 ----

    private async Task<Frame?> HandleGeneratorAsync(Frame request)
    {
        await StallIfInjectedAsync().ConfigureAwait(false);
        switch (request.Code)
        {
            case MessageCodes.GetStatus:
                return Respond(request, ResultCode.Ok, (byte)GeneratorState);
            case MessageCodes.GeneratorSetTechnique:
                if (request.Payload.Length < 4)
                {
                    return Respond(request, ResultCode.BadArgument);
                }
                double kilovolts = BinaryPrimitives.ReadUInt16LittleEndian(request.Payload.Span) / 10.0;
                double mAs = BinaryPrimitives.ReadUInt16LittleEndian(request.Payload.Span[2..]) / 10.0;
                if (kilovolts is < 40 or > 150 || mAs is < 0.1 or > 500)
                {
                    return Respond(request, ResultCode.BadArgument);
                }
                lock (_gate)
                {
                    _kilovolts = kilovolts;
                    _milliampereSeconds = mAs;
                }
                Write($"제너레이터: {kilovolts:0.#} kV, {mAs:0.#} mAs");
                StateChanged?.Invoke();
                return Respond(request, ResultCode.Ok);
            case MessageCodes.GeneratorPrep:
                SetGeneratorState(VirtualDeviceState.Preparing);
                _ = AfterAsync(_options.PrepareDelay, async () =>
                {
                    SetGeneratorState(VirtualDeviceState.Ready);
                    await _generator.SendAsync(new Frame(MessageCodes.GeneratorReady)).ConfigureAwait(false);
                });
                return Respond(request, ResultCode.Ok);
            case MessageCodes.GeneratorExpose:
                lock (_gate)
                {
                    if (_generatorState != VirtualDeviceState.Ready)
                    {
                        return Respond(request, ResultCode.InvalidState);
                    }
                }
                SetGeneratorState(VirtualDeviceState.Exposing);
                _ = AfterAsync(TimeSpan.Zero, ExposeAsync);
                return Respond(request, ResultCode.Ok);
            default:
                return Respond(request, ResultCode.UnknownCommand);
        }
    }

    private async Task ExposeAsync()
    {
        bool interlock;
        double mAs;
        lock (_gate)
        {
            interlock = _interlockOnNextExposure;
            _interlockOnNextExposure = false;
            mAs = _milliampereSeconds;
        }
        if (interlock)
        {
            SetGeneratorState(VirtualDeviceState.Idle);
            await _generator.SendAsync(new Frame(MessageCodes.GeneratorInterlock, new byte[] { 3 })).ConfigureAwait(false);
            Write("제너레이터: 인터록(주입)으로 노출 중단");
            return;
        }
        await _generator.SendAsync(new Frame(MessageCodes.GeneratorExposureStart)).ConfigureAwait(false);
        await Task.Delay(_options.ExposureDuration, _stop.Token).ConfigureAwait(false);
        SetGeneratorState(VirtualDeviceState.Idle);
        await _generator.SendAsync(new Frame(MessageCodes.GeneratorExposureEnd)).ConfigureAwait(false);
        Write("제너레이터: 노출 끝");

        // 같은 프로세스 안의 디텍터가 촬영 대기 중이면 영상을 읽어 보낸다.
        if (DetectorState == VirtualDeviceState.Armed)
        {
            ushort[] pixels = ObjectPresent ? Phantom.CreateExposure(mAs) : Phantom.CreateFlat();
            await SendImageAsync(FrameKind.Exposure, pixels, allowDrop: true).ConfigureAwait(false);
        }
        else
        {
            Write("디텍터: 촬영 대기 상태가 아니라 영상을 만들지 않음");
        }
    }

    // ---- 공통 ----

    private static Frame Respond(Frame request, ResultCode result, params byte[] extra)
    {
        var payload = new byte[1 + extra.Length];
        payload[0] = (byte)result;
        extra.CopyTo(payload, 1);
        return new Frame(MessageCodes.ResponseTo(request.Code), payload);
    }

    private async Task StallIfInjectedAsync()
    {
        TimeSpan wait;
        lock (_gate)
        {
            wait = _stallUntilUtc - DateTime.UtcNow;
        }
        if (wait > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(wait, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task AfterAsync(TimeSpan delay, Func<Task> action)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _stop.Token).ConfigureAwait(false);
            }
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Write($"시뮬레이터 내부 오류: {e.Message}");
        }
    }

    private void SetDetectorState(VirtualDeviceState state)
    {
        lock (_gate) { _detectorState = state; }
        StateChanged?.Invoke();
    }

    private void SetGeneratorState(VirtualDeviceState state)
    {
        lock (_gate) { _generatorState = state; }
        StateChanged?.Invoke();
    }

    private void Write(string message) => Log?.Invoke(message);

    private static PhantomSource CreatePhantom(SimulatorOptions options, out string source)
    {
        if (!string.IsNullOrEmpty(options.SourceImagePath) && File.Exists(options.SourceImagePath))
        {
            try
            {
                AcqCore.Dicom.DicomPixelReader.Gray16Image image = AcqCore.Dicom.DicomPixelReader.ReadGray16(options.SourceImagePath);
                source = $"공개 영상 {Path.GetFileName(options.SourceImagePath)}";
                // MONOCHROME1은 값이 클수록 어둡게 보인다(공기 쪽).
                return PhantomSource.FromDisplayImage(image.Pixels, image.Width, image.Height, image.IsMonochrome1, options.Seed);
            }
            catch (Exception e) when (e is IOException or NotSupportedException or FellowOakDicom.DicomDataException or FellowOakDicom.DicomFileException)
            {
                source = $"합성 팬텀(공개 영상을 읽지 못함: {e.Message})";
                return new PhantomSource(options.ImageWidth, options.ImageHeight, options.Seed);
            }
        }
        source = "합성 팬텀";
        return new PhantomSource(options.ImageWidth, options.ImageHeight, options.Seed);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _imageListener.Stop();
        lock (_gate)
        {
            _imageClient?.Dispose();
            _imageClient = null;
        }
        await _detector.DisposeAsync().ConfigureAwait(false);
        await _generator.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _imageAcceptLoop.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }
}
