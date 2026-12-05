using Microsoft.Extensions.Logging;
using TCC.Infrastructure;
using TCC.Profiles;

namespace TCC.Runtime;

/// <summary>
/// Owns the live <see cref="AppSettings"/>. Mutations go through <see cref="Update"/>, which normalizes, notifies and
/// schedules a debounced, crash-safe save (temp file + atomic replace + .bak).
/// </summary>
public sealed class SettingsService : IDisposable
{
    private readonly JsonFileStore<AppSettings> _store;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Timer _saveTimer;
    private bool _dirty;

    public SettingsService(string path, ILogger<SettingsService> log)
    {
        _log = log;
        _store = new JsonFileStore<AppSettings>(path, log);
        Current = _store.Load();
        if (Current.SchemaVersion > AppSettings.CurrentSchemaVersion)
            _log.LogWarning("settings.json was written by a newer version (schema {Schema}); unknown values are kept as defaults", Current.SchemaVersion);
        Current.SchemaVersion = AppSettings.CurrentSchemaVersion;
        Current.Normalize();
        _saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public AppSettings Current { get; }

    public string FilePath => _store.FilePath;

    /// <summary>Raised after every change, with the name of the area that changed ("led", "lcd", "fans", "general"…).</summary>
    public event Action<string>? Changed;

    public void Update(string area, Action<AppSettings> mutate)
    {
        lock (_gate)
        {
            mutate(Current);
            Current.Normalize();
            _dirty = true;
            _saveTimer.Change(500, Timeout.Infinite);
        }
        Changed?.Invoke(area);
    }

    public T Read<T>(Func<AppSettings, T> read)
    {
        lock (_gate) return read(Current);
    }

    public void SaveNow()
    {
        lock (_gate)
        {
            if (!_dirty) return;
            try
            {
                _store.Save(Current);
                _dirty = false;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Saving settings failed");
            }
        }
    }

    public void Dispose()
    {
        _saveTimer.Dispose();
        SaveNow();
    }
}
