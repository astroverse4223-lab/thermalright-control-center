using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using TCC.Profiles;

namespace TCC.Runtime;

/// <summary>Activates profiles and runs automation rules.</summary>
public sealed class ProfileService : IAsyncDisposable
{
    private readonly SettingsService _settings;
    private readonly LedService _led;
    private readonly LcdService _lcd;
    private readonly FanService? _fans;
    private readonly IAutomationEnvironment _environment;
    private readonly ILogger _log;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string? _manualProfileId;
    private AutomationRule? _activeRule;

    public ProfileService(ProfileStore store, SettingsService settings, LedService led, LcdService lcd, FanService? fans,
        IAutomationEnvironment environment, ILogger<ProfileService> log)
    {
        Store = store;
        _settings = settings;
        _led = led;
        _lcd = lcd;
        _fans = fans;
        _environment = environment;
        _log = log;
        Store.Changed += (_, _) => _activeCache = null;
    }

    public ProfileStore Store { get; }

    // The title bar and tray read Active every second; cache it so profiles are not re-read from disk each time.
    private volatile ActiveCache? _activeCache;
    private sealed record ActiveCache(string Id, Profile? Profile);

    public Profile? Active
    {
        get
        {
            var id = _settings.Read(s => s.ActiveProfileId);
            if (_activeCache is { } c && c.Id == id) return c.Profile;
            var profile = Store.Find(id);
            _activeCache = new ActiveCache(id, profile);
            return profile;
        }
    }

    /// <summary>The automation rule currently in effect (null = manual selection).</summary>
    public AutomationRule? ActiveRule => _activeRule;

    public event Action? ActiveChanged;

    public void Activate(string profileId, string reason = "user")
    {
        var profile = Store.Find(profileId);
        if (profile is null)
        {
            _log.LogWarning("Profile {Id} not found", profileId);
            return;
        }
        var ledKeys = _led.Sessions.Select(s => s.Key).ToList();
        var lcdKeys = _lcd.Sessions.Select(s => s.Key).ToList();
        _settings.Update("profile", s => profile.ApplyTo(s, ledKeys, lcdKeys));
        if (reason == "user") _manualProfileId = profileId;
        _led.ReloadAll();
        _lcd.ReloadAll();
        _fans?.ReloadSettings();
        _log.LogInformation("Profile '{Profile}' activated ({Reason})", profile.Name, reason);
        ActiveChanged?.Invoke();
    }

    /// <summary>Stores the current configuration into a user profile (new or existing).</summary>
    public Profile SaveCurrent(string name, string? existingId = null)
    {
        var profile = existingId is null ? new Profile { Name = name } : Store.Find(existingId) ?? new Profile { Name = name };
        if (profile.IsBuiltIn) profile = new Profile { Name = name };
        profile.Name = name;
        _settings.Update("profile", s => profile.CaptureFrom(s));
        Store.Save(profile);
        _settings.Update("profile", s => s.ActiveProfileId = profile.Id);
        ActiveChanged?.Invoke();
        return profile;
    }

    public void Start()
    {
        _manualProfileId = _settings.Read(s => s.ActiveProfileId);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try { EvaluateAutomation(); }
                catch (Exception ex) { _log.LogWarning(ex, "Automation evaluation failed"); }
            }
        }, ct);
    }

    /// <summary>One automation pass (public for tests).</summary>
    public void EvaluateAutomation()
    {
        var (enabled, rules) = _settings.Read(s => (s.AutomationEnabled, s.AutomationRules.ToList()));
        var decision = enabled ? AutomationEvaluator.Evaluate(rules, _environment) : AutomationDecision.None;
        if (decision.Rule?.Id == _activeRule?.Id) return;

        var previous = _activeRule;
        _activeRule = decision.Rule;
        _led.SetLightsOff(decision.LightsOff);
        _lcd.SetOff(decision.LightsOff);

        if (decision.ProfileId is { } pid)
        {
            Activate(pid, $"automation rule '{decision.Rule!.Name}'");
        }
        else if (previous is not null && !decision.LightsOff && _manualProfileId is { } manual && manual != _settings.Read(s => s.ActiveProfileId))
        {
            Activate(manual, "automation rule ended");
        }
        ActiveChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        try { if (_loop is not null) await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}

/// <summary>Real system inputs for automation: process names and keyboard/mouse idle time.</summary>
public sealed partial class WindowsAutomationEnvironment : IAutomationEnvironment
{
    public DateTime Now => DateTime.Now;

    public TimeSpan IdleTime
    {
        get
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            var idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(idleMs);
        }
    }

    public IReadOnlySet<string> RunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { set.Add(p.ProcessName); }
            catch { /* process exited */ }
            finally { p.Dispose(); }
        }
        return set;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LASTINPUTINFO plii);
}
