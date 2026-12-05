using TCC.Core.Sensors;

namespace TCC.FanControl;

/// <summary>Why a channel cannot be written. Shown to the user verbatim.</summary>
public enum FanWriteBlocker
{
    None,
    /// <summary>No control interface exposed by the hardware/driver.</summary>
    NoControlInterface,
    /// <summary>Super I/O control requires administrator rights (and the PawnIO driver).</summary>
    RequiresElevation,
    /// <summary>GPU fans are left to the graphics driver.</summary>
    GpuManagedByDriver,
    /// <summary>The user has not enabled fan control in Settings.</summary>
    NotEnabledByUser,
    /// <summary>The channel has not passed the write-verification test.</summary>
    NotVerified,
}

/// <summary>A fan/pump header discovered on the system.</summary>
public sealed record FanChannel(
    string Id,
    string Name,
    string HardwareName,
    bool IsPump,
    bool IsGpu,
    double? Rpm,
    double? CurrentPercent,
    bool HasControlInterface,
    string ControlMode,
    double MinSoftwarePercent,
    double MaxSoftwarePercent);

public sealed class FanCurvePoint
{
    public double Temperature { get; set; }
    public double Percent { get; set; }

    public FanCurvePoint() { }
    public FanCurvePoint(double temperature, double percent) { Temperature = temperature; Percent = percent; }
}

/// <summary>A temperature → duty curve with safety limits.</summary>
public sealed class FanCurve
{
    public string Name { get; set; } = "Custom";
    public MetricId Source { get; set; } = MetricId.CpuTemperature;
    public List<FanCurvePoint> Points { get; set; } = [];
    /// <summary>Temperature must fall this far below the last rise before the duty is lowered.</summary>
    public double Hysteresis { get; set; } = 3;
    /// <summary>Maximum duty change per second, to avoid audible jumps.</summary>
    public double RampPercentPerSecond { get; set; } = 10;

    public FanCurve Clone() => new()
    {
        Name = Name,
        Source = Source,
        Hysteresis = Hysteresis,
        RampPercentPerSecond = RampPercentPerSecond,
        Points = Points.Select(p => new FanCurvePoint(p.Temperature, p.Percent)).ToList(),
    };

    public static FanCurve Silent() => new()
    {
        Name = "Silent",
        Points = [new(30, 25), new(50, 30), new(65, 45), new(75, 70), new(85, 100)],
    };

    public static FanCurve Balanced() => new()
    {
        Name = "Balanced",
        Points = [new(30, 30), new(50, 40), new(65, 60), new(75, 80), new(85, 100)],
    };

    public static FanCurve Performance() => new()
    {
        Name = "Performance",
        Points = [new(30, 45), new(50, 60), new(65, 80), new(75, 100)],
        RampPercentPerSecond = 25,
    };

    public static FanCurve FullSpeed() => new()
    {
        Name = "Full speed",
        Points = [new(0, 100), new(100, 100)],
        RampPercentPerSecond = 100,
    };

    public static IReadOnlyList<FanCurve> Presets => [Silent(), Balanced(), Performance(), FullSpeed()];
}

/// <summary>Per-channel user configuration.</summary>
public sealed class FanChannelSettings
{
    public string ChannelId { get; set; } = "";
    /// <summary>The user explicitly allowed TCC to drive this header.</summary>
    public bool Controlled { get; set; }
    /// <summary>Set after the write-verification test succeeded for this exact channel id.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }
    public FanCurve Curve { get; set; } = FanCurve.Balanced();
    /// <summary>Duty floor; pumps default to 60 % so coolant always circulates.</summary>
    public double MinimumPercent { get; set; } = 20;
}

public sealed class FanControlSettings
{
    /// <summary>Master switch; off by default. While off, nothing is ever written.</summary>
    public bool Enabled { get; set; }
    /// <summary>At or above this temperature every controlled channel goes to 100 %.</summary>
    public double EmergencyTemperature { get; set; } = 90;
    public List<FanChannelSettings> Channels { get; set; } = [];

    public FanChannelSettings For(string channelId)
    {
        var s = Channels.FirstOrDefault(c => c.ChannelId == channelId);
        if (s is null)
        {
            s = new FanChannelSettings { ChannelId = channelId };
            Channels.Add(s);
        }
        return s;
    }

    public FanControlSettings Clone() => new()
    {
        Enabled = Enabled,
        EmergencyTemperature = EmergencyTemperature,
        Channels = Channels.Select(c => new FanChannelSettings
        {
            ChannelId = c.ChannelId,
            Controlled = c.Controlled,
            VerifiedAt = c.VerifiedAt,
            Curve = c.Curve.Clone(),
            MinimumPercent = c.MinimumPercent,
        }).ToList(),
    };
}
