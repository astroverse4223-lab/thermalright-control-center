using TCC.Core.Sensors;

namespace TCC.HardwareMonitoring;

/// <summary>Synthetic, smoothly varying readings for simulator mode. Every reading is labelled "Simulated".</summary>
public sealed class SimulatedSensorSource : ISensorSource
{
    private readonly DateTime _start = DateTime.UtcNow;

    public string Name => "Simulated";
    public int Priority => -1; // in simulator mode it overrides real sources so previews are deterministic
    public IReadOnlyList<SensorAvailabilityNote> Notes { get; } =
        [new SensorAvailabilityNote("Simulator", "Simulated sensor values are active. They do not reflect this PC.", "Disable simulator mode in Settings.")];

    public void Open() { }

    public void Sample(SnapshotBuilder b)
    {
        var t = (DateTime.UtcNow - _start).TotalSeconds;
        double Wave(double period, double phase = 0) => (Math.Sin(2 * Math.PI * t / period + phase) + 1) / 2;
        b.CpuName ??= "Simulated CPU";
        b.GpuName ??= "Simulated GPU";
        b.TrySet(MetricId.CpuLoad, 8 + 70 * Wave(23), Name);
        b.TrySet(MetricId.CpuTemperature, 38 + 35 * Wave(23, -0.6), Name);
        b.TrySet(MetricId.CpuCoreAverageTemperature, 35 + 30 * Wave(23, -0.6), Name);
        b.TrySet(MetricId.MotherboardCpuTemperature, 34 + 12 * Wave(90, -1.2), Name);
        b.TrySet(MetricId.CpuClock, 3600 + 1400 * Wave(7), Name);
        b.TrySet(MetricId.CpuPower, 25 + 110 * Wave(23), Name);
        b.TrySet(MetricId.GpuLoad, 5 + 90 * Wave(31, 1), Name);
        b.TrySet(MetricId.GpuTemperature, 35 + 38 * Wave(31, 0.4), Name);
        b.TrySet(MetricId.GpuClock, 600 + 1300 * Wave(31, 1), Name);
        b.TrySet(MetricId.GpuMemoryLoad, 20 + 50 * Wave(41), Name);
        b.TrySet(MetricId.GpuMemoryUsed, 2000 + 4000 * Wave(41), Name);
        b.TrySet(MetricId.GpuPower, 20 + 180 * Wave(31, 1), Name);
        b.TrySet(MetricId.GpuFan, 900 + 1200 * Wave(31, 0.2), Name);
        b.TrySet(MetricId.RamLoad, 40 + 15 * Wave(60), Name);
        b.TrySet(MetricId.RamUsed, 13000 + 5000 * Wave(60), Name);
        b.TrySet(MetricId.CpuFan, 800 + 700 * Wave(23, -0.6), Name);
        b.TrySet(MetricId.PumpFan, 2600 + 200 * Wave(50), Name);
        b.TrySet(MetricId.MotherboardTemperature, 32 + 6 * Wave(90), Name);
        b.TrySet(MetricId.StorageTemperature, 36 + 8 * Wave(120), Name);
        b.RamTotalMb ??= 32768;
        b.GpuMemoryTotalMb ??= 8192;
        for (var i = 0; i < 8; i++) b.CpuCoreLoads.Add(Math.Clamp(5 + 80 * Wave(5 + i, i), 0, 100));
        b.AddFan(new FanReading("sim/cpu", "CPU Fan (simulated)", "Simulated board", b.Has(MetricId.CpuFan) ? 1200 : null, 45, false));
        b.AddFan(new FanReading("sim/pump", "AIO Pump (simulated)", "Simulated board", 2700, 100, true));
    }

    public void Dispose() { }
}
