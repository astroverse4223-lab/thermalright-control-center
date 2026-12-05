namespace TCC.Core.Devices;

/// <summary>Protocol family a Thermalright USB device belongs to.</summary>
public enum DeviceFamily
{
    Unknown = 0,
    /// <summary>LCD over USB mass-storage SCSI pass-through (87CD:70DB, 0402:3922).</summary>
    ScsiLcd,
    /// <summary>HID LCD with DA/DB/DC/DD handshake, RGB565 frames (0416:5302).</summary>
    HidLcdType2,
    /// <summary>HID/bulk LCD with 0xF5 headers and ACK (0416:5406, 0418:5303, 0418:5304).</summary>
    HidLcdType3,
    /// <summary>Raw USB bulk LCD (87AD:70DB).</summary>
    BulkLcd,
    /// <summary>LY chunked bulk LCD (0416:5408, 0416:5409).</summary>
    LyBulkLcd,
    /// <summary>HID 64-byte report LED / segment-display controller (0416:8001).</summary>
    HidLed,
}

/// <summary>How the physical transport is reached on Windows.</summary>
public enum TransportKind
{
    Unknown = 0,
    Hid,
    Scsi,
    WinUsb,
}

/// <summary>
/// How well a protocol is supported. Never upgrade an entry to <see cref="HardwareVerified"/>
/// without testing on a real device.
/// </summary>
public enum SupportLevel
{
    /// <summary>No implementation exists.</summary>
    NotImplemented = 0,
    /// <summary>Implemented from public reverse-engineering documentation; only tested against simulated firmware.</summary>
    ImplementedUnverified,
    /// <summary>Validated against physical hardware by this project.</summary>
    HardwareVerified,
}

[Flags]
public enum DeviceCapabilities
{
    None = 0,
    /// <summary>Addressable RGB LEDs.</summary>
    RgbLeds = 1 << 0,
    /// <summary>Firmware-independent effect animation computed by the host.</summary>
    LedEffects = 1 << 1,
    /// <summary>Numeric 7/13-segment readout driven by host metrics.</summary>
    SegmentDisplay = 1 << 2,
    /// <summary>Independent lighting zones.</summary>
    LedZones = 1 << 3,
    /// <summary>Pixel LCD panel.</summary>
    PixelDisplay = 1 << 4,
    /// <summary>Host-side brightness scaling.</summary>
    Brightness = 1 << 5,
    /// <summary>Panel rotation.</summary>
    Rotation = 1 << 6,
    /// <summary>Continuous frame streaming (video / animation).</summary>
    FrameStreaming = 1 << 7,
}
