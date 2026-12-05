using TCC.Core.Color;

namespace TCC.Core.Devices;

public enum DeviceConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Faulted,
}

/// <summary>Identity of a connected device, established from USB descriptors and (for LED devices) the handshake.</summary>
public sealed record DeviceIdentity(
    string Key,
    UsbId UsbId,
    DeviceFamily Family,
    string DisplayName,
    string? ModelCode,
    string? SerialNumber,
    string? LocationPath,
    bool IsSimulated)
{
    public string Describe() => IsSimulated ? $"{DisplayName} (simulated)" : DisplayName;
}

/// <summary>Common surface of every controllable Thermalright device.</summary>
public interface IThermalrightDevice : IAsyncDisposable
{
    DeviceIdentity Identity { get; }
    DeviceCapabilities Capabilities { get; }
    DeviceConnectionState State { get; }
    string? LastError { get; }

    event EventHandler<DeviceConnectionState>? StateChanged;

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();
}

/// <summary>A device with addressable LEDs and optionally a segment display.</summary>
public interface ILedDevice : IThermalrightDevice
{
    /// <summary>Resolved LED layout, available after a successful connect.</summary>
    LedDeviceLayout? Layout { get; }

    /// <summary>
    /// Queues one frame of LED colors in LOGICAL order (UI / segment order). Brightness must already be applied.
    /// Frames are coalesced: if the device is busy, only the newest frame is sent.
    /// </summary>
    void SubmitFrame(IReadOnlyList<Rgb> logicalColors);

    /// <summary>Sends a frame and waits until it has been written to the device.</summary>
    Task SendFrameAsync(IReadOnlyList<Rgb> logicalColors, CancellationToken ct = default);
}

/// <summary>Describes an LED device's logical layout once its model has been identified.</summary>
public sealed record LedDeviceLayout(
    string ModelCode,
    string DisplayName,
    int StyleId,
    int StyleSub,
    int LedCount,
    int ZoneCount,
    byte PmByte,
    byte SubByte,
    bool FromCache);

/// <summary>A device with a pixel LCD panel.</summary>
public interface ILcdDevice : IThermalrightDevice
{
    int Width { get; }
    int Height { get; }

    /// <summary>Queues a frame (BGRA32, Width*Height*4 bytes). Newest frame wins if the device is busy.</summary>
    void SubmitFrame(ReadOnlyMemory<byte> bgra, int width, int height);
}
