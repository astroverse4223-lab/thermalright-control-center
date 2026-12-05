using TCC.Core.Sensors;
using TCC.FanControl;

namespace TCC.Integration.Tests;

public class FanCurveEngineTests
{
    private static readonly FanCurvePoint[] Points = [new(30, 20), new(50, 40), new(70, 80), new(80, 100)];
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    private static FanCurve Curve(double hysteresis = 3, double ramp = 1000) =>
        new() { Points = Points.Select(p => new FanCurvePoint(p.Temperature, p.Percent)).ToList(), Hysteresis = hysteresis, RampPercentPerSecond = ramp };

    [Theory]
    [InlineData(0, 20)]
    [InlineData(30, 20)]
    [InlineData(40, 30)]
    [InlineData(50, 40)]
    [InlineData(60, 60)]
    [InlineData(75, 90)]
    [InlineData(80, 100)]
    [InlineData(120, 100)]
    public void Interpolate_IsPiecewiseLinear_AndClampsOutsideTheCurve(double t, double expected) =>
        Assert.Equal(expected, FanCurveEngine.Interpolate(Points, t), 6);

    [Fact]
    public void Interpolate_EdgeCases()
    {
        Assert.Equal(100, FanCurveEngine.Interpolate([], 40));                       // no curve → full speed, never 0
        Assert.Equal(30, FanCurveEngine.Interpolate([new(80, 100), new(40, 30), new(60, 50)], 40)); // unsorted input
        Assert.Equal(40, FanCurveEngine.Interpolate([new(80, 100), new(40, 30), new(60, 50)], 50), 6);
        Assert.Equal(100, FanCurveEngine.Interpolate([new(0, 150)], 10));             // clamped to 100
        Assert.Equal(0, FanCurveEngine.Interpolate([new(0, -20)], 10));               // clamped to 0
        Assert.Equal(100, FanCurveEngine.Interpolate([new(0, double.NaN)], 10));     // NaN → safe 100
        var vertical = FanCurveEngine.Interpolate([new(50, 30), new(50, 90)], 50);   // duplicate temperature
        Assert.InRange(vertical, 30, 90);
    }

    [Fact]
    public void Presets_AreMonotonicAndEndAtFullSpeed()
    {
        foreach (var curve in FanCurve.Presets)
        {
            var sorted = curve.Points.OrderBy(p => p.Temperature).ToList();
            for (var i = 1; i < sorted.Count; i++) Assert.True(sorted[i].Percent >= sorted[i - 1].Percent, curve.Name);
            Assert.Equal(100, sorted[^1].Percent);
            Assert.All(sorted, p => Assert.InRange(p.Percent, 0, 100));
        }
    }

    [Fact]
    public void Hysteresis_FollowsRisesImmediately_AndSmallDropsLate()
    {
        var curve = Curve(hysteresis: 3);
        var s = new FanCurveEngine.State();
        Assert.Equal(60, FanCurveEngine.Next(curve, 60, s, 0, false, 95, OneSecond));
        Assert.Equal(60, FanCurveEngine.Next(curve, 58, s, 0, false, 95, OneSecond));   // within hysteresis: hold
        Assert.Equal(60, FanCurveEngine.Next(curve, 57.5, s, 0, false, 95, OneSecond));
        Assert.Equal(54, FanCurveEngine.Next(curve, 57, s, 0, false, 95, OneSecond), 6); // dropped 3°: follow
        Assert.Equal(64, FanCurveEngine.Next(curve, 62, s, 0, false, 95, OneSecond), 6); // rise: immediate
    }

    [Fact]
    public void RampLimit_SlowsDecreasesAndSmallIncreases()
    {
        var curve = Curve(hysteresis: 0, ramp: 10);
        var s = new FanCurveEngine.State { Output = 80 };
        Assert.Equal(70, FanCurveEngine.Next(curve, 30, s, 0, false, 95, OneSecond));               // wants 20, max -10/s
        Assert.Equal(50, FanCurveEngine.Next(curve, 30, s, 0, false, 95, TimeSpan.FromSeconds(2))); // 2 s → 20 %
        Assert.Equal(60, FanCurveEngine.Next(curve, 70, s, 0, false, 95, OneSecond));               // wants 80, max +10/s

        // Tiny elapsed times still allow some movement (floor of 0.05 s).
        s = new FanCurveEngine.State { Output = 80 };
        Assert.Equal(79.5, FanCurveEngine.Next(curve, 30, s, 0, false, 95, TimeSpan.Zero), 6);
    }

    [Fact]
    public void RampLimit_DoesNotDelayIncreasesNearTheEmergencyTemperature()
    {
        var curve = Curve(hysteresis: 0, ramp: 1);
        var s = new FanCurveEngine.State { Output = 20 };
        // 80 °C is within 10° of a 85 °C emergency threshold: jump straight to the curve.
        Assert.Equal(100, FanCurveEngine.Next(curve, 80, s, 0, false, 85, OneSecond));
    }

    [Fact]
    public void Emergency_ForcesFullSpeed()
    {
        var curve = new FanCurve { Points = [new(0, 10), new(100, 10)], RampPercentPerSecond = 1 };
        var s = new FanCurveEngine.State { Output = 10 };
        Assert.Equal(100, FanCurveEngine.Next(curve, 90, s, 0, false, 90, OneSecond));
        Assert.Equal(100, s.Output);
        Assert.Equal(100, FanCurveEngine.Next(curve, 120, s, 0, true, 90, OneSecond));
    }

    [Fact]
    public void Floors_PumpNeverBelow60_ChannelMinimumHonoured()
    {
        var quiet = new FanCurve { Points = [new(0, 10), new(100, 10)] };
        Assert.Equal(FanCurveEngine.PumpMinimumPercent, FanCurveEngine.Next(quiet, 40, new FanCurveEngine.State(), 20, true, 90, OneSecond));
        Assert.Equal(75, FanCurveEngine.Next(quiet, 40, new FanCurveEngine.State(), 75, true, 90, OneSecond));
        Assert.Equal(35, FanCurveEngine.Next(quiet, 40, new FanCurveEngine.State(), 35, false, 90, OneSecond));
        Assert.Equal(10, FanCurveEngine.Next(quiet, 40, new FanCurveEngine.State(), 0, false, 90, OneSecond));
        // Ramp-limited decreases never undercut the floor either.
        var s = new FanCurveEngine.State { Output = 100 };
        Assert.Equal(90, FanCurveEngine.Next(new FanCurve { Points = [new(0, 0)], RampPercentPerSecond = 10 }, 40, s, 0, true, 90, OneSecond));
        Assert.Equal(60, FanCurveEngine.Next(new FanCurve { Points = [new(0, 0)], RampPercentPerSecond = 100 }, 40, s, 0, true, 90, OneSecond));
    }
}

public class FanControllerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private sealed class FakeBackend : IFanBackend
    {
        public bool IsElevated { get; set; } = true;
        public List<FanChannel> Channels { get; } = [];
        public List<(string Id, double Percent)> Writes { get; } = [];
        public List<string> Restores { get; } = [];
        public IReadOnlyList<FanChannel> GetChannels() => Channels.ToList();
        public void SetPercent(string channelId, double percent) => Writes.Add((channelId, percent));
        public void Restore(string channelId) => Restores.Add(channelId);
        public Task<FanVerificationResult> VerifyAsync(string channelId, CancellationToken ct = default) =>
            Task.FromResult(new FanVerificationResult(true, $"verified {channelId}"));
    }

    private static FanChannel Channel(string id, bool control = true, bool gpu = false, bool pump = false) =>
        new(id, id, "Board", pump, gpu, 1200, null, control, "Software", 0, 100);

    private static FanControlSettings Enabled(params string[] channels) => new()
    {
        Enabled = true,
        EmergencyTemperature = 90,
        Channels = channels.Select(c => new FanChannelSettings
        {
            ChannelId = c, Controlled = true, VerifiedAt = DateTimeOffset.Now, MinimumPercent = 0,
            Curve = new FanCurve { Name = "Test", Points = [new(30, 30), new(70, 70)], RampPercentPerSecond = 1000, Hysteresis = 0 },
        }).ToList(),
    };

    private (FanController Controller, FakeBackend Backend, FakeMonitor Monitor) Create(double? cpuTemp = 50, string? marker = null)
    {
        var backend = new FakeBackend();
        backend.Channels.Add(Channel("cpu"));
        var monitor = new FakeMonitor
        {
            Current = cpuTemp is { } t ? FakeMonitor.Snapshot((MetricId.CpuTemperature, t)) : FakeMonitor.Snapshot(),
        };
        return (new FanController(backend, monitor, marker), backend, monitor);
    }

    [Fact]
    public async Task NothingIsWritten_WhileFanControlIsOffGlobally()
    {
        var (c, backend, _) = Create();
        var settings = Enabled("cpu");
        settings.Enabled = false;
        c.Settings = settings;
        c.Tick();
        Assert.Empty(backend.Writes);
        var status = Assert.Single(c.Status);
        Assert.Equal(FanWriteBlocker.NotEnabledByUser, status.Blocker);
        Assert.False(status.UnderControl);
        await c.DisposeAsync();
        Assert.Empty(backend.Restores);   // never touched, nothing to restore
    }

    [Fact]
    public async Task NothingIsWritten_ForAChannelTheUserDidNotEnable()
    {
        var (c, backend, _) = Create();
        var settings = Enabled("cpu");
        settings.Channels[0].Controlled = false;
        c.Settings = settings;
        c.Tick();
        Assert.Empty(backend.Writes);
        Assert.False(Assert.Single(c.Status).UnderControl);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task NothingIsWritten_ForAnUnverifiedChannel()
    {
        var (c, backend, _) = Create();
        var settings = Enabled("cpu");
        settings.Channels[0].VerifiedAt = null;
        c.Settings = settings;
        c.Tick();
        Assert.Empty(backend.Writes);
        Assert.Equal(FanWriteBlocker.NotVerified, Assert.Single(c.Status).Blocker);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task Blockers_ForReadOnlyGpuAndUnelevated()
    {
        var (c, backend, _) = Create();
        backend.Channels.Clear();
        backend.Channels.AddRange([Channel("ro", control: false), Channel("gpu", gpu: true)]);
        c.Settings = Enabled("ro", "gpu");
        c.Tick();
        Assert.Equal([FanWriteBlocker.NoControlInterface, FanWriteBlocker.GpuManagedByDriver], c.Status.Select(s => s.Blocker));

        backend.Channels.Clear();
        backend.Channels.Add(Channel("cpu"));
        backend.IsElevated = false;
        c.Settings = Enabled("cpu");
        c.Tick();
        Assert.Equal(FanWriteBlocker.RequiresElevation, Assert.Single(c.Status).Blocker);
        Assert.Empty(backend.Writes);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task EnabledVerifiedChannel_FollowsTheCurve_AndIsRestoredOnStop()
    {
        var marker = _tmp.Combine("fan-control.active");
        var (c, backend, monitor) = Create(cpuTemp: 50, marker: marker);
        Assert.False(c.PreviousSessionNotRestored);
        c.Settings = Enabled("cpu");
        IReadOnlyList<FanChannelStatus>? published = null;
        c.StatusChanged += s => published = s;

        c.Tick();
        Assert.Equal([("cpu", 50d)], backend.Writes);
        var status = Assert.Single(c.Status);
        Assert.True(status.UnderControl);
        Assert.Equal(50, status.TargetPercent);
        Assert.Same(c.Status, published);
        Assert.True(File.Exists(marker));   // a crash now would be detected at the next start

        monitor.Current = FakeMonitor.Snapshot((MetricId.CpuTemperature, 70));
        c.Tick();
        Assert.Equal(70, backend.Writes[^1].Percent);

        await c.StopAsync();
        Assert.Equal(["cpu"], backend.Restores);
        Assert.False(File.Exists(marker));
        await c.DisposeAsync();
        Assert.Equal(["cpu"], backend.Restores);   // restoring is idempotent
    }

    [Fact]
    public async Task SensorLoss_RestoresBiosControl()
    {
        var (c, backend, monitor) = Create(cpuTemp: 60);
        c.Settings = Enabled("cpu");
        c.Tick();
        Assert.Single(backend.Writes);

        monitor.Current = FakeMonitor.Snapshot((MetricId.GpuTemperature, 60));   // CPU temperature gone
        c.Tick();
        Assert.Equal(["cpu"], backend.Restores);
        Assert.Single(backend.Writes);
        var status = Assert.Single(c.Status);
        Assert.False(status.UnderControl);
        Assert.Contains("Failsafe", status.Description);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task SensorMissingFromTheStart_NeverWrites()
    {
        var (c, backend, _) = Create(cpuTemp: null);
        c.Settings = Enabled("cpu");
        c.Tick();
        Assert.Empty(backend.Writes);
        Assert.Empty(backend.Restores);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task DisablingFanControl_RestoresTheChannel()
    {
        var (c, backend, _) = Create();
        c.Settings = Enabled("cpu");
        c.Tick();
        var off = Enabled("cpu");
        off.Enabled = false;
        c.Settings = off;
        c.Tick();
        Assert.Equal(["cpu"], backend.Restores);
        Assert.Single(backend.Writes);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task EmergencyTemperature_RunsEveryControlledChannelAtFullSpeed()
    {
        var (c, backend, _) = Create(cpuTemp: 95);
        backend.Channels.Add(Channel("pump", pump: true));
        c.Settings = Enabled("cpu", "pump");
        c.Tick();
        Assert.Equal([("cpu", 100d), ("pump", 100d)], backend.Writes);
        Assert.All(c.Status, s => Assert.StartsWith("EMERGENCY", s.Description));
        await c.DisposeAsync();
    }

    [Fact]
    public async Task Pump_IsNeverDrivenBelowSixtyPercent()
    {
        var (c, backend, _) = Create(cpuTemp: 30);
        backend.Channels.Clear();
        backend.Channels.Add(Channel("pump", pump: true));
        c.Settings = Enabled("pump");
        c.Tick();
        Assert.Equal([("pump", 60d)], backend.Writes);
        await c.DisposeAsync();
    }

    [Fact]
    public async Task LeftoverMarker_IsReportedAsUnrestoredPreviousSession()
    {
        var marker = _tmp.Combine("fan-control.active");
        File.WriteAllText(marker, "2026-12-05T00:00:00Z");
        var (c, _, _) = Create(marker: marker);
        Assert.True(c.PreviousSessionNotRestored);
        c.RestoreAll();
        Assert.False(c.PreviousSessionNotRestored);
        Assert.False(File.Exists(marker));
        await c.DisposeAsync();
    }

    [Fact]
    public async Task Settings_AreCopied_NotShared()
    {
        var (c, backend, _) = Create();
        var settings = Enabled("cpu");
        c.Settings = settings;
        settings.Enabled = false;          // mutating the caller's object must not affect the controller
        c.Tick();
        Assert.Single(backend.Writes);
        Assert.True(c.Settings.Enabled);
        await c.DisposeAsync();
    }
}
