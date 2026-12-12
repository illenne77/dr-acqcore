using AcqCore.Devices.Protocol;

namespace AcqCore.Devices;

public enum DeviceFaultKind
{
    ConnectFailed,
    Disconnected,
    Timeout,
    CommandRejected,
    Interlock,
    ImageTransferInterrupted,
    DeviceError,
}

/// <summary>장비 명령이 실패했을 때 던진다.</summary>
public sealed class DeviceException(string device, DeviceFaultKind kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Device { get; } = device;
    public DeviceFaultKind Kind { get; } = kind;
}

/// <summary>명령과 무관하게 장비 쪽에서 생긴 오류(끊김, 인터록, 영상 전송 중단)를 알린다.</summary>
public sealed class DeviceFaultEventArgs(string device, DeviceFaultKind kind, string message) : EventArgs
{
    public string Device { get; } = device;
    public DeviceFaultKind Kind { get; } = kind;
    public string Message { get; } = message;
}

/// <summary>시간 초과, 재시도, 재연결 설정.</summary>
public sealed record DeviceSettings
{
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>응답이 없을 때 같은 요청을 다시 보내는 횟수. 노출처럼 두 번 실행되면 안 되는 명령은 재시도하지 않는다.</summary>
    public int MaxRetries { get; init; } = 2;
    /// <summary>준비 명령 뒤 "준비됨" 이벤트를 기다리는 시간.</summary>
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>노출 명령 뒤 노출 끝 이벤트를 기다리는 시간.</summary>
    public TimeSpan ExposureTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>영상 한 장이 다 오기를 기다리는 시간.</summary>
    public TimeSpan ImageTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public int ConnectAttempts { get; init; } = 3;
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(300);
}

/// <summary>디텍터가 보낸 원시 영상 한 장(16비트, 행 우선).</summary>
public sealed record RawFrame(int Width, int Height, ushort[] Pixels, uint FrameNumber, FrameKind Kind);

public interface IDeviceService : IAsyncDisposable
{
    string Name { get; }
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync();
    /// <summary>수신 스레드에서 올라온다. UI 스레드로 옮기는 것은 받는 쪽의 몫이다.</summary>
    event EventHandler<DeviceFaultEventArgs>? Faulted;
}

public interface IDetectorService : IDeviceService
{
    /// <summary>준비 명령을 보내고 "준비됨"을 기다린다.</summary>
    Task PrepareAsync(CancellationToken cancellationToken = default);
    /// <summary>다음 노출의 영상을 받을 수 있게 촬영 대기로 둔다.</summary>
    Task ArmAsync(CancellationToken cancellationToken = default);
    Task<RawFrame> AcquireDarkAsync(CancellationToken cancellationToken = default);
    /// <summary>노출 영상이 다 도착하면 올라온다.</summary>
    event EventHandler<RawFrame>? ImageReceived;
}

public interface IGeneratorService : IDeviceService
{
    Task SetTechniqueAsync(double kilovolts, double milliampereSeconds, CancellationToken cancellationToken = default);
    /// <summary>준비(Prep) 명령을 보내고 "준비됨"을 기다린다.</summary>
    Task PrepAsync(CancellationToken cancellationToken = default);
    /// <summary>노출하고 노출이 끝날 때까지 기다린다. 인터록이면 DeviceException(Interlock).</summary>
    Task ExposeAsync(CancellationToken cancellationToken = default);
    event EventHandler? ExposureStarted;
    event EventHandler? ExposureEnded;
}
