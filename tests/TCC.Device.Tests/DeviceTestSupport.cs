using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.DeviceDiscovery;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using TCC.Usb;

namespace TCC.Device.Tests;

internal static class DeviceTestSupport
{
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    public static readonly HidLedDeviceOptions Fast = new() { HandshakeAttempts = 1, HandshakeReadTimeoutMs = 200 };

    public static DeviceIdentity Identity(string key = "sim-led") =>
        new(key, new UsbId(0x0416, 0x8001), DeviceFamily.HidLed, "Simulated LED controller", null, null, "test", true);

    /// <summary>
    /// A discovered device record built entirely in memory. The device path deliberately points nowhere so that nothing
    /// could reach real hardware even if a production factory were consulted.
    /// </summary>
    public static DiscoveredDevice Discovered(UsbId id, DetectionConfidence confidence, bool withControlCollection, string key = "",
        bool driverSuitable = true)
    {
        var instance = $@"USB\VID_{id.Vid:X4}&PID_{id.Pid:X4}\TEST-{Guid.NewGuid():N}";
        HidDeviceInfo? control = withControlCollection
            ? new HidDeviceInfo(@"\\?\tcc-test#no-such-device#" + Guid.NewGuid().ToString("N"), null, instance, id, 0x0100, "Test", "Test", null,
                new HidCapabilities(0xFF00, 1, 65, 65, 0, 64), null)
            : null;
        return new DiscoveredDevice
        {
            Key = key.Length > 0 ? key : id.ToString(),
            UsbId = id,
            UsbInstanceId = instance,
            Pnp = new PnpDeviceProperties(instance) { Present = true, Service = "HidUsb", LocationPaths = ["PCIROOT(0)#USB(TEST)"] },
            Catalog = KnownDevices.Find(id),
            Confidence = confidence,
            DriverSuitable = driverSuitable,
            DriverNote = driverSuitable ? "ok" : "Expected the Windows HID driver (HidUsb) but found 'WinUSB'.",
            ConfidenceReason = "test",
            ControlCollection = control,
            HidCollections = control is null ? [] : [control],
        };
    }
}

/// <summary>An <see cref="IDeviceScanner"/> that returns whatever the test says is plugged in.</summary>
internal sealed class FakeScanner : IDeviceScanner
{
    private readonly object _gate = new();
    private List<DiscoveredDevice> _present = [];

    public int Scans { get; private set; }

    public void Set(params DiscoveredDevice[] devices)
    {
        lock (_gate) _present = [.. devices];
    }

    public IReadOnlyList<DiscoveredDevice> Scan(ScanOptions? options = null)
    {
        lock (_gate)
        {
            Scans++;
            return _present.ToList();
        }
    }
}

/// <summary>
/// Creates LED devices over simulated firmware for discovered HID LED controllers. Registered first, so the production
/// factories (which would open real HID handles) are never consulted.
/// </summary>
internal sealed class SimulatedLedFactory(ILedProbeCache cache, Func<string, IHidTransport>? transportFor = null) : IDeviceFactory
{
    public Dictionary<string, SimulatedLedFirmware> Firmware { get; } = new();
    public int Created { get; private set; }

    public bool CanCreate(DiscoveredDevice device, DeviceManagerOptions options) => true;

    public IThermalrightDevice Create(DiscoveredDevice device, DeviceManagerOptions options)
    {
        if (device.Family != DeviceFamily.HidLed) throw new NotSupportedException("test factory only builds LED devices");
        Created++;
        if (!Firmware.TryGetValue(device.Key, out var fw)) Firmware[device.Key] = fw = SimulatedLedFirmware.ForStyle(LedStyle.PA120);
        var identity = new DeviceIdentity(device.Key, device.UsbId, device.Family, device.DisplayName, null, null, device.Location, false);
        Func<IHidTransport> open = transportFor is null ? fw.Reopen : () => transportFor(device.Key);
        return new HidLedDevice(identity, open, cache, device.ProbeCacheKey, DeviceTestSupport.Fast);
    }
}
