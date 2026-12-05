namespace TCC.Profiles;

public enum AutomationTrigger
{
    /// <summary>A process with the given name is running (e.g. a game).</summary>
    ProcessRunning,
    /// <summary>The local time is within a daily window (may wrap past midnight).</summary>
    TimeOfDay,
    /// <summary>No keyboard/mouse input for the given number of minutes.</summary>
    UserIdle,
}

public enum AutomationAction
{
    ActivateProfile,
    /// <summary>Turns LEDs and LCD output off while the rule is active.</summary>
    LightsOff,
}

/// <summary>A rule: when the trigger matches, apply the action. Earlier rules in the list win.</summary>
public sealed class AutomationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "New rule";
    public AutomationTrigger Trigger { get; set; } = AutomationTrigger.ProcessRunning;
    /// <summary>Process name without ".exe" for <see cref="AutomationTrigger.ProcessRunning"/>.</summary>
    public string? ProcessName { get; set; }
    public TimeOnly Start { get; set; } = new(22, 0);
    public TimeOnly End { get; set; } = new(7, 0);
    public int IdleMinutes { get; set; } = 10;
    public AutomationAction Action { get; set; } = AutomationAction.ActivateProfile;
    public string? ProfileId { get; set; }
}

/// <summary>Inputs the automation engine needs from the system (abstracted for tests).</summary>
public interface IAutomationEnvironment
{
    DateTime Now { get; }
    TimeSpan IdleTime { get; }
    IReadOnlySet<string> RunningProcessNames();
}

/// <summary>Result of evaluating the rule list.</summary>
public sealed record AutomationDecision(AutomationRule? Rule, string? ProfileId, bool LightsOff)
{
    public static readonly AutomationDecision None = new(null, null, false);
}

/// <summary>Pure rule evaluation (unit-tested). The first enabled, matching rule decides.</summary>
public static class AutomationEvaluator
{
    public static bool Matches(AutomationRule rule, IAutomationEnvironment env, IReadOnlySet<string>? processes = null)
    {
        if (!rule.Enabled) return false;
        switch (rule.Trigger)
        {
            case AutomationTrigger.ProcessRunning:
            {
                if (string.IsNullOrWhiteSpace(rule.ProcessName)) return false;
                var name = NormalizeProcessName(rule.ProcessName);
                return (processes ?? env.RunningProcessNames()).Contains(name);
            }
            case AutomationTrigger.TimeOfDay:
            {
                var now = TimeOnly.FromDateTime(env.Now);
                return rule.Start <= rule.End
                    ? now >= rule.Start && now < rule.End
                    : now >= rule.Start || now < rule.End;   // wraps midnight
            }
            case AutomationTrigger.UserIdle:
                return rule.IdleMinutes > 0 && env.IdleTime >= TimeSpan.FromMinutes(rule.IdleMinutes);
            default:
                return false;
        }
    }

    public static AutomationDecision Evaluate(IEnumerable<AutomationRule> rules, IAutomationEnvironment env)
    {
        IReadOnlySet<string>? processes = null;
        foreach (var rule in rules)
        {
            if (!rule.Enabled) continue;
            if (rule.Action == AutomationAction.ActivateProfile && string.IsNullOrEmpty(rule.ProfileId)) continue; // incomplete rule
            if (rule.Trigger == AutomationTrigger.ProcessRunning) processes ??= env.RunningProcessNames();
            if (!Matches(rule, env, processes)) continue;
            return rule.Action == AutomationAction.LightsOff
                ? new AutomationDecision(rule, null, true)
                : new AutomationDecision(rule, rule.ProfileId, false);
        }
        return AutomationDecision.None;
    }

    public static string NormalizeProcessName(string name)
    {
        name = Path.GetFileName(name.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
