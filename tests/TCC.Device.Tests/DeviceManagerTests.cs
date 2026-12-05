using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.DeviceDiscovery;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using static TCC.Device.Tests.DeviceTestSupport;

namespace TCC.Device.Tests;

/// <summary>
/// DeviceManager with a fake scanner. StartAsync is deliberately not used (it would register OS device notifications
/// and a retry timer); ApplyOptionsAsync/RescanAsync drive the same reconciliation logic.
/// </summary>
public class DeviceManagerTests
{
    private static readonly UsbId Led = new(0x0416, 0x8001);

    private static ManagedDevice Get(DeviceManager m, string key) => m.Devices.Single(d => d.Key == key);

    [Fact]
    public async Task Simulator_AddsLabelledLedAndLcd_WithoutRealHardware()
    {
        var scanner = new FakeScanner();
        await using var m = new DeviceManager(scanner, new InMemoryLedProbeCache());
        var connected = new List<string>();
        m.DeviceConnected += d => { lock (connected) connected.Add(d.Key); };

        await m.ApplyOptionsAsync(new DeviceManagerOptions { SimulatorEnabled = true, SimulatedLcdEnabled = true });

        Assert.True(scanner.Scans >= 1);
        Assert.Equal(["SIM-LCD", "SIM-LED"], m.Devices.Select(d => d.Key).Order());
        Assert.All(m.Devices, d =>
        {
            Assert.True(d.IsSimulated);
            Assert.True(d.IsPresent);
            Assert.Equal(ManagedDeviceStatus.Connected, d.Status);
            Assert.StartsWith("Simulated", d.StatusText);
            Assert.EndsWith("(simulated)", d.DisplayName);
            Assert.True(d.Device!.Identity.IsSimulated);
        });

        var led = Get(m, "SIM-LED");
        Assert.Equal(DeviceFamily.HidLed, led.Family);
        Assert.Equal(65, led.Led!.Layout!.LedCount);
        Assert.Equal("MAGIC_QUBE", led.Led.Layout.ModelCode);
        Assert.Contains("65 LEDs", led.StatusText);

        var lcd = Get(m, "SIM-LCD");
        Assert.Equal(DeviceFamily.HidLcdType3, lcd.Family);
        Assert.Equal((320, 320), (lcd.Lcd!.Width, lcd.Lcd.Height));
        Assert.Equal(["SIM-LCD", "SIM-LED"], connected.Order());

        // The simulated LED controller streams frames.
        await led.Led.SendFrameAsync(Enumerable.Repeat(Rgb.White, 65).ToList()).WaitAsync(TestTimeout);
        Assert.Equal(1, ((IQueueStatisticsSource)led.Device!).Statistics.FramesSent);
    }

    [Fact]
    public async Task SimulatorOptions_SelectStyleAndResolution()
    {
        await using var m = new DeviceManager(new FakeScanner(), new InMemoryLedProbeCache());
        await m.ApplyOptionsAsync(new DeviceManagerOptions
        {
            SimulatorEnabled = true, SimulatedLedStyle = LedStyle.PA120, SimulatedLcdEnabled = true, SimulatedLcdResolution = "320x240",
        });
        Assert.Equal(84, Get(m, "SIM-LED").Led!.Layout!.LedCount);
        var lcd = Get(m, "SIM-LCD").Lcd!;
        Assert.Equal(320 * 240, lcd.Width * lcd.Height);

        // Changing the simulated style replaces the simulated device.
        var oldDevice = Get(m, "SIM-LED").Device;
        await m.ApplyOptionsAsync(new DeviceManagerOptions { SimulatorEnabled = true, SimulatedLedStyle = LedStyle.LF13 });
        var led = Get(m, "SIM-LED");
        Assert.NotSame(oldDevice, led.Device);
        Assert.Equal(62, led.Led!.Layout!.LedCount);
        Assert.Equal(DeviceConnectionState.Disconnected, oldDevice!.State);
        Assert.DoesNotContain(m.Devices, d => d.Key == "SIM-LCD");   // LCD simulation switched off

        // Turning the simulator off removes every simulated device.
        await m.ApplyOptionsAsync(new DeviceManagerOptions());
        Assert.Empty(m.Devices);
    }

    [Fact]
    public async Task UnknownProduct_IsListedButNeverControlled()
    {
        var scanner = new FakeScanner();
        scanner.Set(Discovered(new UsbId(0x0416, 0x1234), DetectionConfidence.Low, withControlCollection: false));
        await using var m = new DeviceManager(scanner, new InMemoryLedProbeCache());
        await m.RescanAsync();

        var d = Assert.Single(m.Devices);
        Assert.Equal(ManagedDeviceStatus.Unsupported, d.Status);
        Assert.Contains("Unknown product", d.StatusText);
        Assert.Null(d.Device);
        Assert.False(d.IsSimulated);
    }

    [Fact]
    public async Task LedController_WithoutHighConfidence_IsNotHandshaked()
    {
        var scanner = new FakeScanner();
        scanner.Set(Discovered(Led, DetectionConfidence.Medium, withControlCollection: false, driverSuitable: false));
        await using var m = new DeviceManager(scanner, new InMemoryLedProbeCache());
        await m.RescanAsync();

        var d = Assert.Single(m.Devices);
        Assert.Equal(DeviceFamily.HidLed, d.Family);
        Assert.Equal(ManagedDeviceStatus.Unsupported, d.Status);
        Assert.Contains("HidUsb", d.StatusText);
        Assert.Null(d.Device);
    }

    [Theory]
    [InlineData(0x87CD, 0x70DB, "experimental")]
    [InlineData(0x0416, 0x5302, "experimental")]
    [InlineData(0x87AD, 0x70DB, "not implemented")]
    public async Task Lcds_AreNotControlledUnlessExperimentalSupportIsOn(int vid, int pid, string reason)
    {
        var scanner = new FakeScanner();
        scanner.Set(Discovered(new UsbId((ushort)vid, (ushort)pid), DetectionConfidence.High, withControlCollection: false));
        await using var m = new DeviceManager(scanner, new InMemoryLedProbeCache());
        await m.ApplyOptionsAsync(new DeviceManagerOptions { ExperimentalLcdProtocols = false });

        var d = Assert.Single(m.Devices);
        Assert.Equal(ManagedDeviceStatus.Unsupported, d.Status);
        Assert.Contains(reason, d.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Null(d.Device);
    }

    [Fact]
    public async Task HotPlug_ConnectsUnplugsAndReconnectsFromCache()
    {
        var cache = new InMemoryLedProbeCache();
        var scanner = new FakeScanner();
        var factory = new SimulatedLedFactory(cache);
        await using var m = new DeviceManager(scanner, cache);
        m.RegisterFactory(factory);
        var changes = 0;
        m.DevicesChanged += () => Interlocked.Increment(ref changes);

        var discovered = Discovered(Led, DetectionConfidence.High, withControlCollection: true);
        scanner.Set(discovered);
        await m.RescanAsync();

        var d = Get(m, Led.ToString());
        Assert.Equal(ManagedDeviceStatus.Connected, d.Status);
        Assert.Equal("Connected — PA120 DIGITAL series, 84 LEDs", d.StatusText);
        Assert.Null(d.Error);
        Assert.False(d.IsSimulated);
        Assert.Equal(1, factory.Created);
        Assert.True(changes > 0);
        Assert.Equal("PA120_DIGITAL", cache.Get(discovered.ProbeCacheKey)!.ModelCode);

        // Unplugged: the scanner no longer reports it.
        scanner.Set();
        await m.RescanAsync();
        Assert.False(d.IsPresent);
        Assert.Equal(ManagedDeviceStatus.Disconnected, d.Status);
        Assert.Equal("Unplugged", d.StatusText);
        Assert.Equal(DeviceConnectionState.Disconnected, d.Device!.State);

        // Plugged back in (same power cycle): the same device object reconnects using the cached identity.
        scanner.Set(discovered);
        await m.RescanAsync();
        Assert.True(d.IsPresent);
        Assert.Equal(ManagedDeviceStatus.Connected, d.Status);
        Assert.EndsWith("(identity from cache)", d.StatusText);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task ConnectionLostMidStream_IsReported_AndUserReconnectRecovers()
    {
        var cache = new InMemoryLedProbeCache();
        var scanner = new FakeScanner();
        var factory = new SimulatedLedFactory(cache);
        await using var m = new DeviceManager(scanner, cache);
        m.RegisterFactory(factory);
        scanner.Set(Discovered(Led, DetectionConfidence.High, withControlCollection: true));
        await m.RescanAsync();

        var d = Get(m, Led.ToString());
        var fw = factory.Firmware[d.Key];
        fw.Unplugged = true;
        await d.Led!.SendFrameAsync(Enumerable.Repeat(Rgb.White, 84).ToList()).WaitAsync(TestTimeout);
        Assert.Equal(ManagedDeviceStatus.Disconnected, d.Status);
        Assert.Contains("reconnecting", d.StatusText);
        Assert.NotNull(d.Error);

        // A rescan right away respects the reconnect delay (no hammering).
        await m.RescanAsync();
        Assert.Equal(DeviceConnectionState.Disconnected, d.Device!.State);

        fw.Unplugged = false;
        await m.ReconnectAsync(d.Key);
        Assert.Equal(ManagedDeviceStatus.Connected, d.Status);
        Assert.Equal(2, factory.Created);   // a fresh device object
        Assert.True(d.Led!.Layout!.FromCache);
        await d.Led.SendFrameAsync(Enumerable.Repeat(Rgb.White, 84).ToList()).WaitAsync(TestTimeout);
        Assert.Equal(1, fw.FramesReceived);
    }

    [Fact]
    public async Task FailedIdentification_BacksOff_InsteadOfRetryingEveryScan()
    {
        var cache = new InMemoryLedProbeCache();
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.PA120);
        fw.Write(LedProtocol.BuildHandshakeReport(), 100);   // someone else already used the one-shot handshake
        fw.FlushInput();
        var opens = 0;
        var factory = new SimulatedLedFactory(cache, _ => { Interlocked.Increment(ref opens); return fw.Reopen(); });
        var scanner = new FakeScanner();
        await using var m = new DeviceManager(scanner, cache);
        m.RegisterFactory(factory);
        scanner.Set(Discovered(Led, DetectionConfidence.High, withControlCollection: true));

        await m.RescanAsync();
        var d = Get(m, Led.ToString());
        Assert.Equal(ManagedDeviceStatus.Error, d.Status);
        Assert.Contains("did not answer", d.Error);
        Assert.Equal(1, opens);

        await m.RescanAsync();
        await m.RescanAsync();
        Assert.Equal(1, opens);   // identification failures wait minutes before the next attempt
        Assert.Equal(0, fw.FramesReceived);
    }

    [Fact]
    public async Task Dispose_ReleasesEveryDevice()
    {
        var m = new DeviceManager(new FakeScanner(), new InMemoryLedProbeCache());
        await m.ApplyOptionsAsync(new DeviceManagerOptions { SimulatorEnabled = true, SimulatedLcdEnabled = true });
        var devices = m.Devices.Select(d => d.Device!).ToList();
        Assert.Equal(2, devices.Count);
        await m.DisposeAsync();
        Assert.All(devices, d => Assert.Equal(DeviceConnectionState.Disconnected, d.State));
        Assert.Empty(m.Devices);
        await m.RescanAsync();   // ignored after dispose
        Assert.Empty(m.Devices);
    }

    [Fact]
    public async Task SuspendAndResume_ReleaseAndReconnectRealDevices()
    {
        var cache = new InMemoryLedProbeCache();
        var scanner = new FakeScanner();
        var factory = new SimulatedLedFactory(cache);
        await using var m = new DeviceManager(scanner, cache);
        m.RegisterFactory(factory);
        scanner.Set(Discovered(Led, DetectionConfidence.High, withControlCollection: true));
        await m.ApplyOptionsAsync(new DeviceManagerOptions { SimulatorEnabled = true });

        await m.OnSuspendAsync();
        var real = Get(m, Led.ToString());
        Assert.Equal(ManagedDeviceStatus.Disconnected, real.Status);
        Assert.Equal("System sleeping", real.StatusText);
        Assert.Equal(DeviceConnectionState.Disconnected, real.Device!.State);
        Assert.Equal(ManagedDeviceStatus.Connected, Get(m, "SIM-LED").Status);   // simulated devices are untouched

        var scansBefore = scanner.Scans;
        await m.RescanAsync();                     // ignored while suspended
        Assert.Equal(scansBefore, scanner.Scans);

        await m.OnResumeAsync();
        Assert.Equal(ManagedDeviceStatus.Connected, real.Status);
        Assert.Equal(DeviceConnectionState.Connected, real.Device!.State);
    }
}
