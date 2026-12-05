using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using static TCC.Protocols.Tests.LedTestSupport;

namespace TCC.Protocols.Tests;

/// <summary>HidLedDevice identification: live handshake, probe cache, manual model, garbage and failures.</summary>
public class LedIdentificationTests
{
    private static HidLedDevice Device(IHidTransport transport, ILedProbeCache cache, HidLedDeviceOptions? options = null, string cacheKey = "key") =>
        new(LedTestSupport.Identity(), () => transport, cache, cacheKey, options ?? OneAttempt);

    private static HidLedDevice Device(SimulatedLedFirmware fw, ILedProbeCache cache, HidLedDeviceOptions? options = null) =>
        new(LedTestSupport.Identity(), fw.Reopen, cache, "key", options ?? OneAttempt);

    [Theory]
    [InlineData(LedStyle.MagicQube, 65, "MAGIC_QUBE")]
    [InlineData(LedStyle.PA120, 84, "PA120_DIGITAL")]
    [InlineData(LedStyle.LF13, 62, "LF13")]
    [InlineData(LedStyle.CZ1, 18, "CZ1")]
    public async Task Handshake_IdentifiesModel_AndFillsCache(LedStyle style, int leds, string code)
    {
        var fw = SimulatedLedFirmware.ForStyle(style);
        var cache = new InMemoryLedProbeCache();
        await using var dev = Device(fw, cache);
        await dev.ConnectAsync();

        Assert.Equal(DeviceConnectionState.Connected, dev.State);
        Assert.Equal(style, dev.Model!.Style);
        Assert.Equal(leds, dev.Layout!.LedCount);
        Assert.Equal(code, dev.Layout.ModelCode);
        Assert.Equal(fw.Pm, dev.Layout.PmByte);
        Assert.False(dev.Layout.FromCache);
        Assert.Equal(code, dev.Identity.ModelCode);
        Assert.Contains(dev.Model.DisplayName, dev.Identity.DisplayName);
        Assert.True(dev.Identity.IsSimulated);
        Assert.Equal(1, fw.ReportsWritten);   // exactly one handshake report

        var entry = cache.Get("key")!;
        Assert.Equal(fw.Pm, entry.Pm);
        Assert.Equal(Convert.ToHexString(fw.Header), entry.HeaderHex);
        Assert.Equal(code, entry.ModelCode);
        Assert.Equal((int)style, entry.Style);
    }

    [Fact]
    public async Task Capabilities_FollowTheModel()
    {
        await using var qube = Device(SimulatedLedFirmware.ForStyle(LedStyle.MagicQube), new InMemoryLedProbeCache());
        Assert.False(qube.Capabilities.HasFlag(DeviceCapabilities.SegmentDisplay)); // unknown before connect
        await qube.ConnectAsync();
        Assert.True(qube.Capabilities.HasFlag(DeviceCapabilities.SegmentDisplay));
        Assert.True(qube.Capabilities.HasFlag(DeviceCapabilities.LedZones));
        Assert.True(qube.Capabilities.HasFlag(DeviceCapabilities.RgbLeds | DeviceCapabilities.Brightness));

        await using var lf13 = Device(SimulatedLedFirmware.ForStyle(LedStyle.LF13), new InMemoryLedProbeCache());
        await lf13.ConnectAsync();
        Assert.False(lf13.Capabilities.HasFlag(DeviceCapabilities.SegmentDisplay));
        Assert.False(lf13.Capabilities.HasFlag(DeviceCapabilities.LedZones));
    }

    [Fact]
    public async Task SecondStart_ReusesCachedIdentity_WithOneHandshakeAttempt()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        var cache = new InMemoryLedProbeCache();
        await using (var first = Device(fw, cache)) await first.ConnectAsync();

        // Same power cycle: the firmware stays silent. Even with 3 attempts allowed, a cached device stops after one.
        var before = fw.ReportsWritten;
        await using var second = Device(fw, cache, new HidLedDeviceOptions { HandshakeAttempts = 3, HandshakeReadTimeoutMs = 50 });
        await second.ConnectAsync();
        Assert.Equal(1, fw.ReportsWritten - before);
        Assert.Equal(DeviceConnectionState.Connected, second.State);
        Assert.True(second.Layout!.FromCache);
        Assert.Equal(LedStyle.MagicQube, second.Model!.Style);
        Assert.Equal(0xD0, second.Layout.PmByte);
        Assert.Equal("DCDDAA01", Convert.ToHexString(second.LastHandshake!.Header));
    }

    [Fact]
    public async Task CachedUnknownModelCode_FallsBackToPm()
    {
        var cache = new InMemoryLedProbeCache();
        cache.Put("key", new LedProbeEntry(16, 0, "DADBDCDD", "SOMETHING_RENAMED", (int)LedStyle.PA120, 0, DateTimeOffset.Now));
        await using var dev = Device(new ScriptedHidTransport(), cache);
        await dev.ConnectAsync();
        Assert.Equal(LedStyle.PA120, dev.Model!.Style);
        Assert.True(dev.Layout!.FromCache);
    }

    [Fact]
    public async Task PowerCycledDevice_ReplacesAStaleCacheEntry()
    {
        var cache = new InMemoryLedProbeCache();
        cache.Put("key", new LedProbeEntry(16, 0, "DADBDCDD", "PA120_DIGITAL", (int)LedStyle.PA120, 0, DateTimeOffset.Now));
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.LF8);
        await using var dev = Device(fw, cache);
        await dev.ConnectAsync();
        Assert.Equal(LedStyle.LF8, dev.Model!.Style);
        Assert.False(dev.Layout!.FromCache);
        Assert.Equal("LF8", cache.Get("key")!.ModelCode);
    }

    [Fact]
    public async Task NoReply_NoCache_FailsWithGuidance_AndNeverSendsData()
    {
        var transport = new ScriptedHidTransport();   // never answers
        await using var dev = Device(transport, new InMemoryLedProbeCache(), new HidLedDeviceOptions { HandshakeAttempts = 2, HandshakeReadTimeoutMs = 50 });
        var states = new List<DeviceConnectionState>();
        dev.StateChanged += (_, s) => states.Add(s);

        var ex = await Assert.ThrowsAsync<LedIdentificationException>(() => dev.ConnectAsync());
        Assert.Contains("power", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DeviceConnectionState.Faulted, dev.State);
        Assert.Equal(ex.Message, dev.LastError);
        Assert.Equal([DeviceConnectionState.Connecting, DeviceConnectionState.Faulted], states);
        Assert.Equal(2, transport.HandshakesWritten);
        Assert.All(transport.Written, r => Assert.Equal(LedProtocol.CommandInit, r[12]));
        Assert.False(transport.IsOpen);  // closed after failure

        // Frames are ignored while not connected.
        dev.SubmitFrame([TCC.Core.Color.Rgb.White]);
        await dev.SendFrameAsync([TCC.Core.Color.Rgb.White]);
        Assert.Equal(2, transport.Written.Count);
    }

    [Fact]
    public async Task GarbageBeforeTheReply_IsSkipped()
    {
        var garbage = Enumerable.Range(0, 64).Select(i => (byte)(i * 13 + 5)).ToArray();
        var shortReport = new byte[] { 0xDA, 0xDB, 0xDC, 0xDD, 1 };
        var transport = new ScriptedHidTransport([garbage, shortReport, MagicReply(32)]);
        await using var dev = Device(transport, new InMemoryLedProbeCache());
        await dev.ConnectAsync();
        Assert.Equal(LedStyle.AK120, dev.Model!.Style);
        Assert.Equal(1, transport.HandshakesWritten);
    }

    [Fact]
    public async Task OnlyGarbage_IsRetried_ThenFails()
    {
        var garbage = Enumerable.Range(0, 64).Select(i => (byte)(255 - i)).ToArray();
        var transport = new ScriptedHidTransport([garbage, garbage], [garbage]);
        var cache = new InMemoryLedProbeCache();
        await using var dev = Device(transport, cache, new HidLedDeviceOptions { HandshakeAttempts = 2, HandshakeReadTimeoutMs = 50 });
        await Assert.ThrowsAsync<LedIdentificationException>(() => dev.ConnectAsync());
        Assert.Equal(2, transport.HandshakesWritten);
        Assert.Null(cache.Get("key"));
    }

    [Fact]
    public async Task EndlessGarbage_IsBoundedByTheReadTimeout()
    {
        var transport = new ScriptedHidTransport { EndlessReply = Enumerable.Repeat((byte)0x55, 64).ToArray() };
        await using var dev = Device(transport, new InMemoryLedProbeCache(), new HidLedDeviceOptions { HandshakeAttempts = 1, HandshakeReadTimeoutMs = 100 });
        var connect = dev.ConnectAsync();
        var finished = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.Same(connect, finished);
        await Assert.ThrowsAsync<LedIdentificationException>(() => connect);
    }

    [Fact]
    public async Task UnknownPm_RefusesToGuess_AndDoesNotCache()
    {
        var cache = new InMemoryLedProbeCache();
        await using var dev = Device(new ScriptedHidTransport([MagicReply(0x77, 3)]), cache);
        var ex = await Assert.ThrowsAsync<LedIdentificationException>(() => dev.ConnectAsync());
        Assert.Contains("PM=0x77", ex.Message);
        Assert.Contains("SUB=0x03", ex.Message);
        Assert.Null(cache.Get("key"));
        Assert.Null(dev.Layout);
    }

    [Fact]
    public async Task ManualModel_IsUsedOnlyWhenIdentificationFails()
    {
        var manual = LedModelRegistry.ResolveModelCode("LC1")!;

        await using var silent = Device(new ScriptedHidTransport(), new InMemoryLedProbeCache(), OneAttempt with { ManualModel = manual });
        await silent.ConnectAsync();
        Assert.Equal(LedStyle.LC1, silent.Model!.Style);
        Assert.False(silent.Layout!.FromCache);
        Assert.Equal(0, silent.Layout.PmByte);

        // A device that answers wins over a (non-forced) manual model.
        await using var answering = Device(new ScriptedHidTransport([MagicReply(16)]), new InMemoryLedProbeCache(), OneAttempt with { ManualModel = manual });
        await answering.ConnectAsync();
        Assert.Equal(LedStyle.PA120, answering.Model!.Style);
    }

    [Fact]
    public async Task ForcedManualModel_SkipsTheHandshakeEntirely()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.PA120);
        var cache = new InMemoryLedProbeCache();
        var forced = LedModelRegistry.ResolveModelCode("LF13")!;
        await using var dev = Device(fw, cache, OneAttempt with { ManualModel = forced, ForceManualModel = true });
        await dev.ConnectAsync();
        Assert.Equal(LedStyle.LF13, dev.Model!.Style);
        Assert.Equal(0, fw.ReportsWritten);   // the one-shot handshake is preserved for later
        Assert.Null(cache.Get("key"));
    }

    [Fact]
    public async Task WriteTimeout_FaultsTheDevice()
    {
        var transport = new ScriptedHidTransport { ThrowOnWrite = new TimeoutException("HID write timed out after 500 ms") };
        await using var dev = Device(transport, new InMemoryLedProbeCache());
        await Assert.ThrowsAsync<TimeoutException>(() => dev.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Faulted, dev.State);
        Assert.Contains("timed out", dev.LastError);
    }

    [Fact]
    public async Task UnpluggedDuringHandshake_IsDisconnected_NotFaulted()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        fw.Unplugged = true;
        await using var dev = Device(fw, new InMemoryLedProbeCache());
        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => dev.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Disconnected, dev.State);

        fw.Unplugged = false;   // plugged back in (same power cycle never answered: handshake still available)
        await dev.ConnectAsync();
        Assert.Equal(DeviceConnectionState.Connected, dev.State);
        Assert.False(dev.Layout!.FromCache);
    }

    [Fact]
    public async Task OpenFailure_IsReported()
    {
        await using var dev = new HidLedDevice(LedTestSupport.Identity(), () => throw new IOException("HID device is in use by another application"),
            new InMemoryLedProbeCache(), "key", OneAttempt);
        var ex = await Assert.ThrowsAsync<IOException>(() => dev.ConnectAsync());
        Assert.Equal(DeviceConnectionState.Faulted, dev.State);
        Assert.Equal(ex.Message, dev.LastError);
    }
}

public class FileLedProbeCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tcc-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void RoundTrips_AndSurvivesANewInstance()
    {
        var file = Path.Combine(_dir, "sub", "led_probe_cache.json");
        var entry = new LedProbeEntry(0xD0, 0, "DCDDAA01", "MAGIC_QUBE", (int)LedStyle.MagicQube, 0, new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
        new FileLedProbeCache(file).Put("0416_8001_loc", entry);
        new FileLedProbeCache(file).Put("other", entry with { ModelCode = "X" });

        var reloaded = new FileLedProbeCache(file);
        Assert.Equal(entry, reloaded.Get("0416_8001_loc"));
        Assert.Equal("X", reloaded.Get("other")!.ModelCode);
        Assert.Null(reloaded.Get("missing"));
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public void CorruptOrMissingFile_BehavesAsEmpty_AndIsRewritten()
    {
        var file = Path.Combine(_dir, "led_probe_cache.json");
        Assert.Null(new FileLedProbeCache(file).Get("k"));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(file, "{ this is not json");
        var cache = new FileLedProbeCache(file);
        Assert.Null(cache.Get("k"));
        cache.Put("k", new LedProbeEntry(16, 0, "DADBDCDD", "PA120_DIGITAL", 2, 0, DateTimeOffset.Now));
        Assert.Equal("PA120_DIGITAL", new FileLedProbeCache(file).Get("k")!.ModelCode);
    }
}
