using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.Core.Sensors;
using TCC.Core.Transport;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Protocols.Led;
using TCC.Protocols.Simulation;
using static TCC.Device.Tests.DeviceTestSupport;

namespace TCC.Device.Tests;

/// <summary>HidLedDevice end to end over simulated firmware: connect, stream, statistics, unplug and reconnect.</summary>
public class HidLedDeviceTests
{
    private static HidLedDevice Create(SimulatedLedFirmware fw, ILedProbeCache? cache = null) =>
        new(Identity(), fw.Reopen, cache ?? new InMemoryLedProbeCache(), "key", Fast);

    private static Rgb[] Pattern(int n, int seed = 0) =>
        Enumerable.Range(0, n).Select(i => new Rgb((byte)(i * 3 + seed), (byte)(255 - i - seed), (byte)(i * 7 % 256))).ToArray();

    private static Rgb[] Scaled(IEnumerable<Rgb> colors) =>
        colors.Select(c => new Rgb((byte)(c.R * 0.4), (byte)(c.G * 0.4), (byte)(c.B * 0.4))).ToArray();

    [Fact]
    public async Task Connect_ThenSendFrame_ReachesFirmwareScaled()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        await using var dev = Create(fw);
        var states = new List<DeviceConnectionState>();
        dev.StateChanged += (_, s) => states.Add(s);
        await dev.ConnectAsync();
        Assert.Equal([DeviceConnectionState.Connecting, DeviceConnectionState.Connected], states);

        var colors = Pattern(65);
        await dev.SendFrameAsync(colors).WaitAsync(TestTimeout);

        Assert.Equal(1, fw.FramesReceived);
        Assert.Equal(0, fw.FramingErrors);
        Assert.Equal(Scaled(colors), fw.LastWireFrame!);
        Assert.Equal(1 + 4, fw.ReportsWritten);   // handshake + 4 data reports (215 bytes)
        Assert.Equal(1, dev.Statistics.FramesSent);
        Assert.Equal(0, dev.Statistics.Errors);
    }

    [Fact]
    public async Task Pa120_LogicalColorsAreRemappedToWireOrder()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.PA120);
        await using var dev = Create(fw);
        await dev.ConnectAsync();
        var logical = Pattern(84, seed: 5);
        await dev.SendFrameAsync(logical).WaitAsync(TestTimeout);

        var table = LedWireOrder.GetTable(LedStyle.PA120)!;
        Assert.Equal(Scaled(table.Select(i => logical[i])), fw.LastWireFrame!);
    }

    [Fact]
    public async Task Streaming_CoalescesBursts_AndKeepsStatistics()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        await using var dev = Create(fw);
        await dev.ConnectAsync();

        const int submitted = 40;
        for (var i = 0; i < submitted - 1; i++) dev.SubmitFrame(Pattern(65, i));
        var last = Pattern(65, 200);
        await dev.SendFrameAsync(last).WaitAsync(TestTimeout);

        var stats = dev.Statistics;
        Assert.Equal(submitted, stats.FramesSent + stats.FramesDropped);
        Assert.True(stats.FramesDropped > 0, "a burst faster than the 30 ms frame gap must be coalesced");
        Assert.Equal(stats.FramesSent, fw.FramesReceived);
        Assert.Equal(0, fw.FramingErrors);
        Assert.Equal(Scaled(last), fw.LastWireFrame!);   // newest frame wins
        Assert.Equal(1, stats.CommandsRun);              // the connect command
    }

    [Fact]
    public async Task UnplugMidStream_Disconnects_ThenReconnectUsesCachedIdentity()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        var cache = new InMemoryLedProbeCache();
        await using var dev = Create(fw, cache);
        await dev.ConnectAsync();
        await dev.SendFrameAsync(Pattern(65)).WaitAsync(TestTimeout);

        var disconnected = new TaskCompletionSource();
        dev.StateChanged += (_, s) => { if (s == DeviceConnectionState.Disconnected) disconnected.TrySetResult(); };
        fw.Unplugged = true;
        await dev.SendFrameAsync(Pattern(65, 1)).WaitAsync(TestTimeout);
        await disconnected.Task.WaitAsync(TestTimeout);

        Assert.Equal(DeviceConnectionState.Disconnected, dev.State);
        Assert.Contains("unplugged", dev.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, dev.Statistics.Errors);
        Assert.False(fw.IsOpen);   // handle closed

        // While disconnected frames are ignored.
        dev.SubmitFrame(Pattern(65, 2));

        // Plugged back in without a power cycle: the firmware no longer answers; the cache identifies it.
        fw.Unplugged = false;
        await dev.ConnectAsync();
        Assert.Equal(DeviceConnectionState.Connected, dev.State);
        Assert.True(dev.Layout!.FromCache);
        Assert.Null(dev.LastError);

        var colors = Pattern(65, 3);
        await dev.SendFrameAsync(colors).WaitAsync(TestTimeout);
        Assert.Equal(Scaled(colors), fw.LastWireFrame!);
        Assert.Equal(2, fw.FramesReceived);
    }

    [Fact]
    public async Task PowerCycledReconnect_PerformsAFreshHandshake()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        await using var dev = Create(fw);
        await dev.ConnectAsync();
        await dev.DisconnectAsync();
        Assert.Equal(DeviceConnectionState.Disconnected, dev.State);
        Assert.False(fw.IsOpen);

        fw.PowerCycle();
        await dev.ConnectAsync();
        Assert.False(dev.Layout!.FromCache);
        Assert.Equal(DeviceConnectionState.Connected, dev.State);
    }

    [Fact]
    public async Task FrameWriteTimeout_FaultsTheDevice()
    {
        var transport = new FlakyTransport(SimulatedLedFirmware.ForStyle(LedStyle.MagicQube));
        await using var dev = new HidLedDevice(Identity(), () => transport, new InMemoryLedProbeCache(), "key", Fast);
        await dev.ConnectAsync();
        var faulted = new TaskCompletionSource();
        dev.StateChanged += (_, s) => { if (s == DeviceConnectionState.Faulted) faulted.TrySetResult(); };

        transport.FailWritesWith = new TimeoutException("HID write timed out after 500 ms");
        await dev.SendFrameAsync(Pattern(65)).WaitAsync(TestTimeout);
        await faulted.Task.WaitAsync(TestTimeout);
        Assert.Equal(DeviceConnectionState.Faulted, dev.State);
        Assert.Equal(1, dev.Statistics.Errors);
    }

    [Fact]
    public async Task Dispose_ClosesTheHandle_AndStopsAcceptingFrames()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        var dev = Create(fw);
        await dev.ConnectAsync();
        await dev.DisposeAsync();
        Assert.False(fw.IsOpen);
        Assert.Equal(DeviceConnectionState.Disconnected, dev.State);
        dev.SubmitFrame(Pattern(65));
        Assert.Equal(0, fw.FramesReceived);
    }

    [Fact]
    public async Task LedController_Tick_DrivesTheDeviceEndToEnd()
    {
        var fw = SimulatedLedFirmware.ForStyle(LedStyle.MagicQube);
        await using var dev = Create(fw);
        await dev.ConnectAsync();

        var monitor = new StaticMonitor(new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.Now,
            Metrics = new Dictionary<MetricId, double> { [MetricId.CpuTemperature] = 42, [MetricId.CpuLoad] = 10, [MetricId.GpuTemperature] = 50, [MetricId.GpuLoad] = 20 },
        });
        var settings = new LedDeviceSettings
        {
            Brightness = 50,
            PageSeconds = 60,
            Global = new ZoneLighting { Mode = LedEffectMode.Static, Color = new Rgb(250, 100, 20) },
        };
        await using var controller = new LedController(new MagicQubeLayout(), monitor, settings)
        {
            Device = dev,
            KeepAliveInterval = TimeSpan.FromHours(1), // no time-based re-send during the test
        };

        var frame = controller.Tick();
        Assert.Equal(0, frame.Page);
        await dev.SendFrameAsync(frame.Colors).WaitAsync(TestTimeout); // flush: waits until the queued frame (or this one) is written

        var expectedLogical = new MagicQubeLayout().Render(new SegmentInput { CpuTemp = 42 }, 0)
            .Select(lit => lit ? new Rgb(125, 50, 10) : Rgb.Black).ToArray();
        Assert.Equal(expectedLogical, frame.Colors);
        Assert.Equal(Scaled(expectedLogical), fw.LastWireFrame!);

        // An unchanged frame is not re-sent until the keep-alive interval elapses.
        var before = dev.Statistics.FramesSent + dev.Statistics.FramesDropped;
        controller.Tick();
        Assert.Equal(before, dev.Statistics.FramesSent + dev.Statistics.FramesDropped);

        // Paused controllers render but do not send.
        controller.Paused = true;
        controller.UpdateSettings(new LedDeviceSettings { Global = new ZoneLighting { Mode = LedEffectMode.Static, Color = Rgb.White } });
        controller.Tick();
        Assert.Equal(before, dev.Statistics.FramesSent + dev.Statistics.FramesDropped);
    }

    /// <summary>Wraps firmware and can make writes fail on demand.</summary>
    private sealed class FlakyTransport(SimulatedLedFirmware inner) : IHidTransport
    {
        public Exception? FailWritesWith { get; set; }
        public int ReportSize => inner.ReportSize;
        public bool IsOpen => inner.IsOpen;
        public bool IsSimulated => true;
        public void Write(ReadOnlySpan<byte> report, int timeoutMs)
        {
            if (FailWritesWith is { } ex) throw ex;
            inner.Write(report, timeoutMs);
        }
        public int Read(Span<byte> buffer, int timeoutMs) => inner.Read(buffer, timeoutMs);
        public void FlushInput() => inner.FlushInput();
        public void Dispose() => inner.Dispose();
    }
}

/// <summary>An <see cref="IHardwareMonitor"/> returning a fixed snapshot.</summary>
internal sealed class StaticMonitor(HardwareSnapshot snapshot) : IHardwareMonitor
{
    public HardwareSnapshot Current { get; set; } = snapshot;
    public event EventHandler<HardwareSnapshot>? Updated { add { } remove { } }
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);
    public bool IsRunning => false;
    public IReadOnlyList<SensorAvailabilityNote> AvailabilityNotes => [];
    public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
