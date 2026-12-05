using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TCC.Infrastructure;

/// <summary>
/// Crash-safe JSON persistence: writes go to a temp file then atomically replace the target, keeping the previous
/// version as <c>.bak</c>. A corrupt file is preserved (renamed <c>.corrupt-*</c>) and the backup is used instead,
/// so a bad write never silently loses user configuration.
/// </summary>
public sealed class JsonFileStore<T> where T : class, new()
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ILogger _log;
    private readonly object _gate = new();

    public JsonFileStore(string path, ILogger? logger = null)
    {
        FilePath = path;
        _log = logger ?? NullLogger.Instance;
    }

    public string FilePath { get; }
    public string BackupPath => FilePath + ".bak";

    /// <summary>Loads the file, falling back to the backup, then to a new default instance.</summary>
    public T Load()
    {
        lock (_gate)
        {
            if (TryRead(FilePath, out var value)) return value;
            if (File.Exists(FilePath))
            {
                var quarantine = $"{FilePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                try { File.Copy(FilePath, quarantine, overwrite: true); } catch { /* best effort */ }
                _log.LogWarning("Settings file {Path} was unreadable; preserved as {Quarantine}", FilePath, quarantine);
            }
            if (TryRead(BackupPath, out value))
            {
                _log.LogWarning("Restored settings from backup {Path}", BackupPath);
                return value;
            }
            return new T();
        }
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(value, Options);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(FilePath))
                File.Replace(tmp, FilePath, BackupPath, ignoreMetadataErrors: true);
            else
                File.Move(tmp, FilePath);
        }
    }

    private bool TryRead(string path, out T value)
    {
        value = null!;
        try
        {
            if (!File.Exists(path)) return false;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return false;
            value = JsonSerializer.Deserialize<T>(json, Options)!;
            return value is not null;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not read {Path}", path);
            return false;
        }
    }
}
