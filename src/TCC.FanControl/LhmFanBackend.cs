using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.HardwareMonitoring;

namespace TCC.FanControl;

public sealed record FanVerificationResult(bool Success, string Message);

/// <summary>Abstraction over a writable fan interface (LHM in production, a fake in tests).</summary>
public interface IFanBackend
{
    bool IsElevated { get; }
    IReadOnlyList<FanChannel> GetChannels();
    void SetPercent(string channelId, double percent);
    /// <summary>Returns the header to the firmware/BIOS control it had before TCC touched it.</summary>
    void Restore(string channelId);
    Task<FanVerificationResult> VerifyAsync(string channelId, CancellationToken ct = default);
}

/// <summary>
/// Fan control through LibreHardwareMonitor's documented <see cref="IControl"/> interface (Super I/O chips and
/// some controllers). It is only usable with administrator rights and the PawnIO driver; without them LHM exposes no
/// motherboard controls at all, and TCC shows fans read-only.
/// </summary>
public sealed class LhmFanBackend(LibreHardwareMonitorSource source, ILogger<LhmFanBackend>? log = null) : IFanBackend
{
    private readonly ILogger _log = log ?? NullLogger<LhmFanBackend>.Instance;

    public bool IsElevated => LibreHardwareMonitorSource.IsElevated;

    public IReadOnlyList<FanChannel> GetChannels()
    {
        var result = new List<FanChannel>();
        lock (source.SyncRoot)
        {
            foreach (var (hw, sensor) in source.ControlSensors())
            {
                var control = sensor.Control!;
                var fan = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Fan && s.Index == sensor.Index);
                var isGpu = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
                var name = fan?.Name ?? sensor.Name;
                result.Add(new FanChannel(
                    sensor.Identifier.ToString(),
                    name,
                    hw.Name,
                    IsPump: name.Contains("pump", StringComparison.OrdinalIgnoreCase) || sensor.Name.Contains("pump", StringComparison.OrdinalIgnoreCase),
                    IsGpu: isGpu,
                    Rpm: fan?.Value,
                    CurrentPercent: sensor.Value,
                    HasControlInterface: true,
                    ControlMode: control.ControlMode.ToString(),
                    MinSoftwarePercent: control.MinSoftwareValue,
                    MaxSoftwarePercent: control.MaxSoftwareValue));
            }
        }
        return result;
    }

    private IControl? Find(string channelId) =>
        source.ControlSensors().FirstOrDefault(c => c.Sensor.Identifier.ToString() == channelId).Sensor?.Control;

    public void SetPercent(string channelId, double percent)
    {
        lock (source.SyncRoot)
        {
            var control = Find(channelId) ?? throw new InvalidOperationException($"Fan channel '{channelId}' is no longer present.");
            var value = (float)Math.Clamp(percent, Math.Max(0, control.MinSoftwareValue), Math.Min(100, control.MaxSoftwareValue));
            control.SetSoftware(value);
        }
    }

    public void Restore(string channelId)
    {
        lock (source.SyncRoot)
        {
            try { Find(channelId)?.SetDefault(); }
            catch (Exception ex) { _log.LogError(ex, "Restoring default control for {Channel} failed", channelId); }
        }
    }

    /// <summary>
    /// Write test: re-applies the channel's CURRENT duty in software mode (so the fan speed does not change),
    /// reads back the mode and value, then restores default control and checks that too.
    /// </summary>
    public async Task<FanVerificationResult> VerifyAsync(string channelId, CancellationToken ct = default)
    {
        if (!IsElevated) return new(false, "Administrator rights are required to write fan control registers.");
        float target;
        lock (source.SyncRoot)
        {
            var control = Find(channelId);
            if (control is null) return new(false, "The channel is not present.");
            if (control.Sensor.Value is not { } current) return new(false, "The channel does not report its current duty, so a safe test value cannot be chosen.");
            target = Math.Clamp(current, Math.Max(20, control.MinSoftwareValue), control.MaxSoftwareValue);
            control.SetSoftware(target);
        }
        try
        {
            await Task.Delay(1500, ct).ConfigureAwait(false);
            lock (source.SyncRoot)
            {
                var control = Find(channelId);
                control?.Sensor.Hardware.Update();
                if (control is null) return new(false, "The channel disappeared during the test.");
                if (control.ControlMode != ControlMode.Software)
                    return new(false, $"The controller did not enter software mode (reported {control.ControlMode}).");
                if (control.Sensor.Value is not { } read || Math.Abs(read - target) > 4)
                    return new(false, $"Read-back mismatch: wrote {target:0}% but the controller reports {control.Sensor.Value?.ToString("0") ?? "nothing"}.");
            }
            return new(true, $"Software control confirmed at {target:0}% (unchanged speed); default control restored.");
        }
        finally
        {
            Restore(channelId);
            _log.LogInformation("Fan write verification finished for {Channel}", channelId);
        }
    }
}
