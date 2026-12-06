namespace TCC.HardwareMonitoring;

/// <summary>
/// The storage temperature: the hottest measured reading across all drives. LibreHardwareMonitor also lists an NVMe
/// drive's fixed limits ("Warning Temperature", "Critical Temperature") as temperature sensors. They are thresholds the
/// drive reports, not measurements, and are left out: taking them would show a cool drive at its critical limit.
/// </summary>
public static class DriveTemperature
{
    public static double? Hottest(IEnumerable<(string Name, double? Value)> driveTemperatures) =>
        driveTemperatures
            .Where(t => t.Value is > 0 and < 120 && !IsLimit(t.Name))
            .Select(t => t.Value)
            .Max();

    private static bool IsLimit(string name) =>
        name.Contains("Warning", StringComparison.OrdinalIgnoreCase) || name.Contains("Critical", StringComparison.OrdinalIgnoreCase);
}
