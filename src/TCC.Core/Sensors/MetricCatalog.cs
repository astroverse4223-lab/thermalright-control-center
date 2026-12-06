using System.Globalization;

namespace TCC.Core.Sensors;

public enum MetricUnit
{
    Celsius,
    Percent,
    Megahertz,
    Watts,
    Megabytes,
    Rpm,
    Duration,
}

/// <summary>Display metadata for a well-known metric.</summary>
public sealed record MetricInfo(MetricId Id, string Name, string ShortName, MetricUnit Unit, double Min, double Max, int Decimals, string Group);

public static class MetricCatalog
{
    private static readonly Dictionary<MetricId, MetricInfo> Infos = new()
    {
        [MetricId.CpuTemperature] = new(MetricId.CpuTemperature, "CPU temperature", "CPU", MetricUnit.Celsius, 20, 100, 0, "CPU"),
        [MetricId.CpuCoreAverageTemperature] = new(MetricId.CpuCoreAverageTemperature, "CPU core average temperature", "CPU AVG", MetricUnit.Celsius, 20, 100, 0, "CPU"),
        [MetricId.MotherboardCpuTemperature] = new(MetricId.MotherboardCpuTemperature, "CPU temperature (motherboard sensor)", "CPU MB", MetricUnit.Celsius, 20, 100, 0, "CPU"),
        [MetricId.CpuLoad] = new(MetricId.CpuLoad, "CPU usage", "CPU", MetricUnit.Percent, 0, 100, 0, "CPU"),
        [MetricId.CpuClock] = new(MetricId.CpuClock, "CPU clock", "CPU", MetricUnit.Megahertz, 0, 6000, 0, "CPU"),
        [MetricId.CpuPower] = new(MetricId.CpuPower, "CPU power", "CPU", MetricUnit.Watts, 0, 250, 0, "CPU"),
        [MetricId.GpuTemperature] = new(MetricId.GpuTemperature, "GPU temperature", "GPU", MetricUnit.Celsius, 20, 100, 0, "GPU"),
        [MetricId.GpuLoad] = new(MetricId.GpuLoad, "GPU usage", "GPU", MetricUnit.Percent, 0, 100, 0, "GPU"),
        [MetricId.GpuClock] = new(MetricId.GpuClock, "GPU clock", "GPU", MetricUnit.Megahertz, 0, 3000, 0, "GPU"),
        [MetricId.GpuMemoryLoad] = new(MetricId.GpuMemoryLoad, "GPU memory usage", "VRAM", MetricUnit.Percent, 0, 100, 0, "GPU"),
        [MetricId.GpuMemoryUsed] = new(MetricId.GpuMemoryUsed, "GPU memory used", "VRAM", MetricUnit.Megabytes, 0, 24576, 0, "GPU"),
        [MetricId.GpuPower] = new(MetricId.GpuPower, "GPU power", "GPU", MetricUnit.Watts, 0, 450, 0, "GPU"),
        [MetricId.GpuFan] = new(MetricId.GpuFan, "GPU fan", "GPU FAN", MetricUnit.Rpm, 0, 3500, 0, "GPU"),
        [MetricId.RamLoad] = new(MetricId.RamLoad, "Memory usage", "RAM", MetricUnit.Percent, 0, 100, 0, "Memory"),
        [MetricId.RamUsed] = new(MetricId.RamUsed, "Memory used", "RAM", MetricUnit.Megabytes, 0, 65536, 0, "Memory"),
        [MetricId.CpuFan] = new(MetricId.CpuFan, "CPU fan", "CPU FAN", MetricUnit.Rpm, 0, 2500, 0, "Cooling"),
        [MetricId.PumpFan] = new(MetricId.PumpFan, "Pump", "PUMP", MetricUnit.Rpm, 0, 5000, 0, "Cooling"),
        [MetricId.SystemFan] = new(MetricId.SystemFan, "System fan", "SYS FAN", MetricUnit.Rpm, 0, 2500, 0, "Cooling"),
        [MetricId.MotherboardTemperature] = new(MetricId.MotherboardTemperature, "Motherboard temperature", "MB", MetricUnit.Celsius, 20, 80, 0, "Motherboard"),
        [MetricId.StorageTemperature] = new(MetricId.StorageTemperature, "Storage temperature", "SSD", MetricUnit.Celsius, 20, 80, 0, "Storage"),
        [MetricId.Uptime] = new(MetricId.Uptime, "Uptime", "UP", MetricUnit.Duration, 0, 86400, 0, "System"),
    };

    public static IReadOnlyCollection<MetricInfo> All => Infos.Values;

    public static MetricInfo Get(MetricId id) => Infos[id];

    /// <summary>Unit suffix; temperatures honour the requested unit.</summary>
    public static string UnitSuffix(MetricUnit unit, bool fahrenheit = false) => unit switch
    {
        MetricUnit.Celsius => fahrenheit ? "°F" : "°C",
        MetricUnit.Percent => "%",
        MetricUnit.Megahertz => "MHz",
        MetricUnit.Watts => "W",
        MetricUnit.Megabytes => "MB",
        MetricUnit.Rpm => "RPM",
        _ => "",
    };

    /// <summary>Converts a value for display (temperature unit); other metrics pass through.</summary>
    public static double Convert(MetricId id, double value, bool fahrenheit) =>
        fahrenheit && Get(id).Unit == MetricUnit.Celsius ? value * 9 / 5 + 32 : value;

    /// <summary>
    /// Formats a metric value. Null (unavailable) renders as "--" — never a made-up number.
    /// </summary>
    public static string Format(MetricId id, double? value, bool includeUnit = true, bool fahrenheit = false, int? decimals = null)
    {
        var info = Get(id);
        if (value is not { } v || double.IsNaN(v)) return includeUnit ? $"--{Suffix(info, fahrenheit)}" : "--";
        if (info.Unit == MetricUnit.Duration)
        {
            var ts = TimeSpan.FromSeconds(v);
            return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours:00}:{ts.Minutes:00}" : $"{ts.Hours:00}:{ts.Minutes:00}";
        }
        v = Convert(id, v, fahrenheit);
        var text = v.ToString("F" + (decimals ?? info.Decimals), CultureInfo.CurrentCulture);
        return includeUnit ? text + Suffix(info, fahrenheit) : text;
    }

    private static string Suffix(MetricInfo info, bool fahrenheit)
    {
        var s = UnitSuffix(info.Unit, fahrenheit);
        return info.Unit is MetricUnit.Celsius or MetricUnit.Percent ? s : s.Length > 0 ? " " + s : s;
    }
}
