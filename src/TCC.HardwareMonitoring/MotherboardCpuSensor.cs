namespace TCC.HardwareMonitoring;

/// <summary>One temperature reading of a motherboard monitoring chip, as LibreHardwareMonitor reports it.</summary>
public sealed record SuperIoTemperature(string HardwareId, string Name, int Index, double? Value);

/// <summary>
/// Finds the motherboard's own CPU temperature sensor: a thermistor at the CPU socket read by the board's monitoring
/// chip, not by the CPU. Thermalright's TRCC shows this sensor (HWiNFO's "CPU") on the digits whenever a board has it,
/// and only falls back to the CPU package otherwise, so owners are used to it. It reads lower than the package and
/// barely moves, because it measures next to the CPU rather than inside it, and follows real load changes slowly.
/// Only two cases are trusted, so an unrelated channel is never shown as CPU temperature:
/// <list type="number">
/// <item>LibreHardwareMonitor's board tables name a channel "CPU".</item>
/// <item>On an ASUS board with a Nuvoton NCT67xx chip that LibreHardwareMonitor has no table for (it then names the
/// channels "Temperature #n"), channel 1. LibreHardwareMonitor fills that channel from the chip's CPUTIN input, and
/// its tables for other ASUS boards with these chips name that input "CPU".</item>
/// </list>
/// </summary>
public static class MotherboardCpuSensor
{
    private const double Min = 10, Max = 110;

    public static double? Find(bool asusBoard, IEnumerable<SuperIoTemperature> temperatures)
    {
        var list = temperatures.Where(t => t.Value is >= Min and <= Max).ToList();
        var named = list.FirstOrDefault(t => t.Name == "CPU");
        if (named is not null) return named.Value;
        if (!asusBoard) return null;
        return list.FirstOrDefault(t => t.HardwareId.StartsWith("/lpc/nct67", StringComparison.OrdinalIgnoreCase)
                                        && t.Index == 1 && t.Name.StartsWith("Temperature #", StringComparison.Ordinal))?.Value;
    }
}
