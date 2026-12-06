using TCC.Core.Sensors;
using TCC.HardwareMonitoring;

namespace TCC.Integration.Tests;

public class HardwareMonitorTests
{
    private sealed class FakeSource(string name, int priority, params (MetricId Id, double Value)[] metrics) : ISensorSource
    {
        public string Name => name;
        public int Priority => priority;
        public bool ThrowOnOpen { get; init; }
        public bool ThrowOnSample { get; init; }
        public int Samples { get; private set; }
        public bool Disposed { get; private set; }
        public IReadOnlyList<SensorAvailabilityNote> Notes { get; init; } = [];

        public void Open()
        {
            if (ThrowOnOpen) throw new InvalidOperationException("driver missing");
        }

        public void Sample(SnapshotBuilder builder)
        {
            Samples++;
            if (ThrowOnSample) throw new InvalidOperationException("sensor glitch");
            foreach (var (id, value) in metrics) builder.TrySet(id, value, Name);
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void SampleOnce_MergesSourcesByPriority()
    {
        var low = new FakeSource("Fallback", 10, (MetricId.CpuLoad, 90), (MetricId.GpuLoad, 50));
        var high = new FakeSource("Primary", 0, (MetricId.CpuLoad, 10), (MetricId.CpuTemperature, double.NaN));
        var monitor = new HardwareMonitor([low, high]);

        var snap = monitor.SampleOnce();
        Assert.Equal(["Primary", "Fallback"], monitor.SourceNames);
        Assert.Equal(10, snap.Get(MetricId.CpuLoad));
        Assert.Equal("Primary", snap.MetricSources[MetricId.CpuLoad]);
        Assert.Equal(50, snap.Get(MetricId.GpuLoad));
        Assert.Equal("Fallback", snap.MetricSources[MetricId.GpuLoad]);
        Assert.Null(snap.Get(MetricId.CpuTemperature));   // NaN is never published
        Assert.Same(snap, monitor.Current);
        Assert.Equal([10.0], monitor.History.Get(MetricId.CpuLoad));
    }

    [Fact]
    public void FailingSourceOrSubscriber_DoesNotStopSampling()
    {
        var broken = new FakeSource("Broken", 0) { ThrowOnSample = true };
        var good = new FakeSource("Good", 1, (MetricId.RamLoad, 42));
        var log = new CapturingLogger();
        var monitor = new HardwareMonitor([broken, good], new LoggerAdapter(log));
        monitor.Updated += (_, _) => throw new InvalidOperationException("bad subscriber");

        var snap = monitor.SampleOnce();
        Assert.Equal(42, snap.Get(MetricId.RamLoad));
        Assert.Equal(1, broken.Samples);
        Assert.Same(snap, monitor.Current);
        Assert.Contains(log.Entries, e => e.Message.Contains("subscriber", StringComparison.Ordinal));
        Assert.Equal(42, monitor.SampleOnce().Get(MetricId.RamLoad));
        Assert.Equal(2, broken.Samples);
    }

    [Fact]
    public void UptimeMetric_IsInSeconds_LikeTheCatalogExpects()
    {
        var monitor = new HardwareMonitor([]);
        var snap = monitor.SampleOnce();
        Assert.True(snap.Uptime > TimeSpan.Zero);

        var value = snap.Get(MetricId.Uptime);
        Assert.NotNull(value);
        Assert.Equal(snap.Uptime.TotalSeconds, value!.Value, precision: 6);

        var ts = snap.Uptime;
        var expected = ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours:00}:{ts.Minutes:00}" : $"{ts.Hours:00}:{ts.Minutes:00}";
        Assert.Equal(expected, MetricCatalog.Format(MetricId.Uptime, value));
    }

    [Fact]
    public void Interval_HasAFloor()
    {
        var monitor = new HardwareMonitor([]) { Interval = TimeSpan.FromMilliseconds(10) };
        Assert.Equal(TimeSpan.FromMilliseconds(250), monitor.Interval);
        monitor.Interval = TimeSpan.FromSeconds(2);
        Assert.Equal(TimeSpan.FromSeconds(2), monitor.Interval);
    }

    [Fact]
    public async Task Loop_SkipsSourcesThatFailToOpen_AndStopsCleanly()
    {
        var broken = new FakeSource("LHM", 0, (MetricId.CpuTemperature, 60)) { ThrowOnOpen = true };
        var good = new FakeSource("OS", 1, (MetricId.CpuLoad, 33)) { Notes = [new SensorAvailabilityNote("GPU", "No GPU sensors", null)] };
        var monitor = new HardwareMonitor([broken, good]) { Interval = TimeSpan.FromMilliseconds(250) };
        var updates = 0;
        monitor.Updated += (_, _) => Interlocked.Increment(ref updates);

        await monitor.StartAsync();
        await monitor.StartAsync();   // idempotent
        await Poll.UntilAsync(() => Volatile.Read(ref updates) >= 2, "two samples");
        Assert.True(monitor.IsRunning);
        Assert.Equal(33, monitor.Current.Get(MetricId.CpuLoad));
        Assert.Null(monitor.Current.Get(MetricId.CpuTemperature));
        Assert.Equal(0, broken.Samples);

        await monitor.StopAsync();
        Assert.False(monitor.IsRunning);
        var notes = monitor.AvailabilityNotes;
        Assert.Contains(notes, n => n.Area == "LHM" && n.Message.Contains("failed to start", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Area == "GPU");

        await monitor.DisposeAsync();
        Assert.True(good.Disposed);
    }

    [Fact]
    public async Task SimulatedSource_ProvidesLabelledPlausibleValues()
    {
        await using var monitor = new HardwareMonitor([new SimulatedSensorSource()]);
        var snap = monitor.SampleOnce();
        Assert.Equal("Simulated CPU", snap.CpuName);
        foreach (var id in new[] { MetricId.CpuLoad, MetricId.CpuTemperature, MetricId.GpuLoad, MetricId.GpuTemperature, MetricId.RamLoad })
        {
            var v = snap.Get(id);
            Assert.NotNull(v);
            Assert.InRange(v!.Value, 0, 100);
            Assert.Equal("Simulated", snap.MetricSources[id]);
        }
        Assert.Contains(monitor.AvailabilityNotes, n => n.Message.Contains("Simulated", StringComparison.Ordinal));
    }

    /// <summary>Adapts the capturing logger to the generic logger the monitor takes.</summary>
    private sealed class LoggerAdapter(CapturingLogger inner) : Microsoft.Extensions.Logging.ILogger<HardwareMonitor>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}

/// <summary>The motherboard's CPU socket sensor, which TRCC shows on the digits.</summary>
public class MotherboardCpuSensorTests
{
    private const string Nct = "/lpc/nct6798d/0";

    // As LibreHardwareMonitor 0.9.6 reports the user's ASUS TUF Z390-PRO GAMING (no board table: generic names).
    private static readonly SuperIoTemperature[] AsusGeneric =
    [
        new(Nct, "CPU Core", 0, 48), new(Nct, "Temperature #1", 1, 37), new(Nct, "Temperature #2", 2, 33),
        new(Nct, "Temperature #3", 3, 26),
    ];

    [Fact]
    public void AChannelNamedCpu_IsUsed_OnAnyBoard()
    {
        SuperIoTemperature[] named = [new("/lpc/it8688e/0", "System #1", 0, 31), new("/lpc/it8688e/0", "CPU", 2, 39)];
        Assert.Equal(39, MotherboardCpuSensor.Find(asusBoard: false, named));
        Assert.Equal(39, MotherboardCpuSensor.Find(asusBoard: true, named));
    }

    [Fact]
    public void OnAnAsusBoardWithoutTable_TheCpuTinChannel_IsUsed() =>
        Assert.Equal(37, MotherboardCpuSensor.Find(asusBoard: true, AsusGeneric));

    [Fact]
    public void OnOtherBoardsWithoutTable_NothingIsGuessed() =>
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: false, AsusGeneric));

    [Fact]
    public void ALabelledChannel1_IsNotTakenForTheCpu()
    {
        // A board table that names channel 1 something else: it is not the CPU socket sensor.
        SuperIoTemperature[] labelled = [new(Nct, "CPU Core", 0, 48), new(Nct, "VRM", 1, 52), new(Nct, "Motherboard", 2, 33)];
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: true, labelled));
    }

    [Fact]
    public void OtherChipsChannel1_IsNotTakenForTheCpu() =>
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: true, [new("/lpc/it8665e/0", "Temperature #1", 1, 37)]));

    [Theory]
    [InlineData(null)]
    [InlineData(-55.0)]  // unconnected input
    [InlineData(127.5)]  // open thermistor
    [InlineData(0.0)]
    public void ImplausibleValues_AreIgnored(double? value)
    {
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: true, [new(Nct, "Temperature #1", 1, value)]));
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: false, [new(Nct, "CPU", 1, value)]));
    }

    [Fact]
    public void ANamedCpuChannelWithABadValue_FallsThroughToNothing_NotToAnotherChannel()
    {
        SuperIoTemperature[] list = [new(Nct, "CPU", 1, 127.5), new(Nct, "Motherboard", 2, 33)];
        Assert.Null(MotherboardCpuSensor.Find(asusBoard: true, list));
    }
}

/// <summary>The storage temperature leaves out the limits NVMe drives report as temperature sensors.</summary>
public class DriveTemperatureTests
{
    [Fact]
    public void AnNvmeDrivesLimits_AreNotTakenForItsTemperature()
    {
        // As LibreHardwareMonitor 0.9.6 reported the owner's drives (elevated recording, 2026-12-05).
        (string, double?)[] drives =
        [
            ("Temperature", 42), // SanDisk SATA SSD
            ("Composite Temperature", 38), ("Temperature #1", 37.9), ("Warning Temperature", 77), ("Critical Temperature", 81), // Toshiba NVMe
            ("Temperature", 32), // Seagate hard drive
        ];
        Assert.Equal(42, DriveTemperature.Hottest(drives));
    }

    [Fact]
    public void OnlyLimits_GiveNoTemperature() =>
        Assert.Null(DriveTemperature.Hottest([("Warning Temperature", 77), ("Critical Temperature", 81)]));

    [Fact]
    public void UnreadOrImplausibleValues_AreIgnored() =>
        Assert.Equal(40, DriveTemperature.Hottest([("Temperature", null), ("Temperature", 0), ("Temperature #2", 128), ("Temperature", 40)]));
}
