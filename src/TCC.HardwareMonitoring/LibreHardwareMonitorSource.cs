using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Sensors;

namespace TCC.HardwareMonitoring;

/// <summary>
/// Sensor source backed by LibreHardwareMonitorLib (MPL-2.0). Without administrator rights and the PawnIO driver,
/// CPU temperatures/clocks/power and motherboard (Super I/O) fans are unavailable; GPU sensors usually still work.
/// </summary>
public sealed class LibreHardwareMonitorSource(ILogger<LibreHardwareMonitorSource>? logger = null) : ISensorSource
{
    /// <summary>Per-group initialization budget. LHM groups can block for a long time (observed: Memory > 20 s).</summary>
    public static readonly TimeSpan GroupOpenTimeout = TimeSpan.FromSeconds(8);

    private readonly ILogger _log = logger ?? NullLogger<LibreHardwareMonitorSource>.Instance;
    private readonly List<SensorAvailabilityNote> _notes = [];
    private readonly List<SensorAvailabilityNote> _openNotes = [];
    private readonly List<(string Group, Computer Computer)> _groups = [];

    public string Name => "LibreHardwareMonitor";
    public int Priority => 0;
    public IReadOnlyList<SensorAvailabilityNote> Notes => [.. _openNotes, .. _notes];

    /// <summary>The motherboard/controller LHM computer, used by fan control so sensors and controls are the same objects.</summary>
    public IComputer? MotherboardComputer => _groups.FirstOrDefault(g => g.Group == "Motherboard").Computer;

    public static bool IsElevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// Opens each hardware group as an independent LHM Computer with a timeout, so a group that hangs is abandoned
    /// (and reported) instead of blocking all monitoring. The Memory group is intentionally not used: it hangs on some
    /// systems and RAM usage is provided by <see cref="OsSensorSource"/>.
    /// </summary>
    public void Open()
    {
        (string Name, Action<Computer> Enable)[] groups =
        [
            ("CPU", c => c.IsCpuEnabled = true),
            ("GPU", c => c.IsGpuEnabled = true),
            ("Motherboard", c => { c.IsMotherboardEnabled = true; c.IsControllerEnabled = true; }),
            ("Storage", c => c.IsStorageEnabled = true),
        ];

        // Open all groups concurrently so total start-up time is bounded by the slowest group, not the sum.
        var pending = groups.Select(g =>
        {
            var computer = new Computer();
            g.Enable(computer);
            return (g.Name, Computer: computer, Task: Task.Run(computer.Open));
        }).ToList();

        foreach (var (name, computer, task) in pending)
        {
            try
            {
                if (task.Wait(GroupOpenTimeout))
                {
                    _groups.Add((name, computer));
                }
                else
                {
                    _log.LogWarning("LibreHardwareMonitor group {Group} did not initialize within {Timeout}; skipped", name, GroupOpenTimeout);
                    _openNotes.Add(new SensorAvailabilityNote($"{name} sensors", "Sensor initialization timed out and was skipped.", "Restart the application; if it persists, report it with a diagnostic bundle."));
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "LibreHardwareMonitor group {Group} failed to open", name);
                _openNotes.Add(new SensorAvailabilityNote($"{name} sensors", $"Initialization failed: {ex.GetBaseException().Message}", null));
            }
        }

        _log.LogInformation("LibreHardwareMonitor opened (elevated={Elevated}); hardware: {Hardware}", IsElevated,
            string.Join(", ", _groups.SelectMany(g => g.Computer.Hardware).Select(h => $"{h.HardwareType}:{h.Name}")));
    }

    /// <summary>Serializes LHM updates with fan-control writes (LHM objects are not thread-safe).</summary>
    public object SyncRoot { get; } = new();

    /// <summary>Every LHM sensor of type Control that exposes a control interface, with its hardware.</summary>
    public IReadOnlyList<(IHardware Hardware, ISensor Sensor)> ControlSensors()
    {
        lock (SyncRoot)
        {
            return _groups.SelectMany(g => g.Computer.Hardware).SelectMany(Flatten)
                .SelectMany(hw => hw.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control is not null).Select(s => (hw, s)))
                .ToList();
        }
    }

    public void Sample(SnapshotBuilder b)
    {
        if (_groups.Count == 0) return;
        lock (SyncRoot) SampleLocked(b);
    }

    private void SampleLocked(SnapshotBuilder b)
    {
        var roots = _groups.SelectMany(g => g.Computer.Hardware).ToList();
        foreach (var hw in roots) Update(hw);

        var all = roots.SelectMany(Flatten).ToList();
        foreach (var hw in all)
            foreach (var s in hw.Sensors)
                b.AddSensor(new SensorReading(s.Identifier.ToString(), s.Name, hw.Name, hw.HardwareType.ToString(), Map(s.SensorType),
                    s.Value, s.Min, s.Max, Name));

        SampleCpu(b, all.Where(h => h.HardwareType == HardwareType.Cpu).ToList());
        SampleGpu(b, all.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel).ToList());
        SampleMemory(b, all.Where(h => h.HardwareType == HardwareType.Memory).ToList());
        SampleBoard(b, all);
        RefreshNotes(b);
    }

    private static void Update(IHardware hw)
    {
        hw.Update();
        foreach (var sub in hw.SubHardware) Update(sub);
    }

    private static IEnumerable<IHardware> Flatten(IHardware hw) => new[] { hw }.Concat(hw.SubHardware.SelectMany(Flatten));

    private void SampleCpu(SnapshotBuilder b, List<IHardware> cpus)
    {
        var cpu = cpus.FirstOrDefault();
        if (cpu is null) return;
        b.CpuName ??= cpu.Name;
        var sensors = cpu.Sensors;

        var temp = Find(sensors, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core (Tctl)", "Core (Tdie)", "Core Max", "Core Average");
        b.TrySet(MetricId.CpuTemperature, Valid(temp, 1, 125), Name);
        b.TrySet(MetricId.CpuLoad, Find(sensors, SensorType.Load, "CPU Total")?.Value, Name);
        b.TrySet(MetricId.CpuPower, Valid(Find(sensors, SensorType.Power, "CPU Package", "Package"), 0.1, 1000), Name);

        var coreClocks = sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("CPU Core #", StringComparison.Ordinal)
                                            && s.Value is > 0).Select(s => (double)s.Value!.Value).ToList();
        if (coreClocks.Count > 0) b.TrySet(MetricId.CpuClock, coreClocks.Average(), Name);

        // Per logical processor ("CPU Core #n" or, with SMT, "CPU Core #n Thread #m").
        foreach (var s in sensors.Where(s => s.SensorType == SensorType.Load && s.Name.StartsWith("CPU Core #", StringComparison.Ordinal)).OrderBy(s => s.Index))
            if (s.Value is { } v) b.CpuCoreLoads.Add(v);
        foreach (var s in sensors.Where(s => s.SensorType == SensorType.Temperature && s.Name.StartsWith("CPU Core #", StringComparison.Ordinal) && !s.Name.Contains("Distance", StringComparison.Ordinal)).OrderBy(s => s.Index))
            if (s.Value is { } v and > 0) b.CpuCoreTemperatures.Add(v);
        var coreAverage = Valid(Find(sensors, SensorType.Temperature, "Core Average"), 1, 125)
                          ?? (b.CpuCoreTemperatures.Count >= 2 ? b.CpuCoreTemperatures.Average() : null);
        b.TrySet(MetricId.CpuCoreAverageTemperature, coreAverage, Name);
    }

    private void SampleGpu(SnapshotBuilder b, List<IHardware> gpus)
    {
        // Prefer a discrete GPU (NVIDIA/AMD) over an integrated one.
        var gpu = gpus.OrderBy(g => g.HardwareType == HardwareType.GpuIntel ? 1 : 0).FirstOrDefault();
        if (gpu is null) return;
        b.GpuName ??= gpu.Name;
        var s = gpu.Sensors;
        b.TrySet(MetricId.GpuTemperature, Valid(Find(s, SensorType.Temperature, "GPU Core", "GPU Hot Spot"), 1, 125), Name);
        b.TrySet(MetricId.GpuLoad, Find(s, SensorType.Load, "GPU Core", "D3D 3D")?.Value, Name);
        b.TrySet(MetricId.GpuClock, Valid(Find(s, SensorType.Clock, "GPU Core"), 1, 10000), Name);
        b.TrySet(MetricId.GpuMemoryLoad, Find(s, SensorType.Load, "GPU Memory")?.Value, Name);
        b.TrySet(MetricId.GpuMemoryUsed, Find(s, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used")?.Value, Name);
        b.TrySet(MetricId.GpuPower, Valid(Find(s, SensorType.Power, "GPU Package", "GPU Power", "GPU Core"), 0.1, 2000), Name);
        b.TrySet(MetricId.GpuFan, Find(s, SensorType.Fan, "GPU Fan", "GPU Fan 1")?.Value, Name);
        if (Find(s, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total")?.Value is { } total) b.GpuMemoryTotalMb ??= total;
        foreach (var fan in s.Where(x => x.SensorType == SensorType.Fan))
            b.AddFan(new FanReading(fan.Identifier.ToString(), $"{gpu.Name} — {fan.Name}", gpu.Name, fan.Value, null, false));
    }

    private void SampleMemory(SnapshotBuilder b, List<IHardware> mems)
    {
        // "Total Memory" (physical) is preferred over virtual memory hardware.
        var mem = mems.FirstOrDefault(m => !m.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) ?? mems.FirstOrDefault();
        if (mem is null) return;
        b.TrySet(MetricId.RamLoad, Find(mem.Sensors, SensorType.Load, "Memory")?.Value, Name);
        var used = Find(mem.Sensors, SensorType.Data, "Memory Used")?.Value;
        var avail = Find(mem.Sensors, SensorType.Data, "Memory Available")?.Value;
        if (used is { } u) b.TrySet(MetricId.RamUsed, u * 1024.0, Name);
        if (used is { } u2 && avail is { } a) b.RamTotalMb ??= (u2 + a) * 1024.0;
    }

    private void SampleBoard(SnapshotBuilder b, List<IHardware> all)
    {
        var board = all.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
        if (board is not null) b.MotherboardName ??= board.Name;

        var superIo = all.Where(h => h.HardwareType is HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cooler).ToList();
        foreach (var hw in superIo)
        {
            foreach (var fan in hw.Sensors.Where(s => s.SensorType == SensorType.Fan))
            {
                var control = hw.Sensors.FirstOrDefault(c => c.SensorType == SensorType.Control && c.Index == fan.Index);
                var isPump = fan.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase) || fan.Name.Contains("AIO", StringComparison.OrdinalIgnoreCase);
                b.AddFan(new FanReading(fan.Identifier.ToString(), fan.Name, hw.Name, fan.Value, control?.Value, isPump));
                if (fan.Value is not > 0) continue;
                if (isPump) b.TrySet(MetricId.PumpFan, fan.Value, Name);
                else if (fan.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) b.TrySet(MetricId.CpuFan, fan.Value, Name);
                else b.TrySet(MetricId.SystemFan, fan.Value, Name);
            }
            var boardTemp = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and < 120
                && (s.Name.Contains("System", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase)));
            b.TrySet(MetricId.MotherboardTemperature, boardTemp?.Value, Name);
        }

        var asus = board is LibreHardwareMonitor.Hardware.Motherboard.Motherboard { Manufacturer: LibreHardwareMonitor.Hardware.Motherboard.Manufacturer.ASUS };
        var cpuSocket = MotherboardCpuSensor.Find(asus, all.Where(h => h.HardwareType == HardwareType.SuperIO)
            .SelectMany(h => h.Sensors.Where(s => s.SensorType == SensorType.Temperature)
                .Select(s => new SuperIoTemperature(h.Identifier.ToString(), s.Name, s.Index, s.Value))));
        b.TrySet(MetricId.MotherboardCpuTemperature, cpuSocket, Name);

        var storageTemp = DriveTemperature.Hottest(all.Where(h => h.HardwareType == HardwareType.Storage)
            .SelectMany(h => h.Sensors.Where(s => s.SensorType == SensorType.Temperature))
            .Select(s => (s.Name, (double?)s.Value)));
        b.TrySet(MetricId.StorageTemperature, storageTemp, Name);
    }

    private void RefreshNotes(SnapshotBuilder b)
    {
        _notes.Clear();
        if (!b.Has(MetricId.CpuTemperature))
        {
            _notes.Add(new SensorAvailabilityNote("CPU temperature, clock and power",
                IsElevated
                    ? "Not readable: the PawnIO kernel driver used by LibreHardwareMonitor is not installed."
                    : "Not readable without administrator rights (CPU registers need a signed kernel driver).",
                "Install PawnIO (Hardware Monitor → Install PawnIO driver), then restart with full sensor access."));
        }
        if (!b.Has(MetricId.CpuFan) && !b.Has(MetricId.SystemFan) && !b.Has(MetricId.PumpFan))
        {
            _notes.Add(new SensorAvailabilityNote("Motherboard fans and pump",
                "No fan tachometers are readable. Motherboard Super I/O chips need administrator rights and the PawnIO driver; fans powered from a hub or PSU have no tachometer.",
                "Enable full sensor access, or connect the pump/fan tach wire to a motherboard header."));
        }
    }

    private static double? Valid(ISensor? s, double min, double max) => s?.Value is { } v && v >= min && v <= max ? v : null;

    private static ISensor? Find(IEnumerable<ISensor> sensors, SensorType type, params string[] names)
    {
        foreach (var n in names)
        {
            var s = sensors.FirstOrDefault(x => x.SensorType == type && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase) && x.Value is not null);
            if (s is not null) return s;
        }
        return null;
    }

    private static SensorKind Map(SensorType t) => t switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Power => SensorKind.Power,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Control => SensorKind.Control,
        SensorType.Data => SensorKind.Data,
        SensorType.SmallData => SensorKind.SmallData,
        SensorType.Voltage => SensorKind.Voltage,
        _ => SensorKind.Other,
    };

    public void Dispose()
    {
        foreach (var (name, computer) in _groups)
        {
            try { computer.Close(); } catch (Exception ex) { _log.LogDebug(ex, "LHM close failed for {Group}", name); }
        }
        _groups.Clear();
    }
}
