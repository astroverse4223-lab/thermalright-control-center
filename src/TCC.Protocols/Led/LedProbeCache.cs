using System.Text.Json;

namespace TCC.Protocols.Led;

public sealed record LedProbeEntry(byte Pm, byte Sub, string HeaderHex, string ModelCode, int Style, int StyleSub, DateTimeOffset IdentifiedAt);

/// <summary>
/// Remembers handshake results. The LED firmware answers the identification handshake only ONCE per power cycle,
/// so a second application start (or a reconnect) must reuse the remembered identity.
/// </summary>
public interface ILedProbeCache
{
    LedProbeEntry? Get(string key);
    void Put(string key, LedProbeEntry entry);
}

/// <summary>JSON-file backed cache. Thread-safe; tolerant of a corrupt or missing file.</summary>
public sealed class FileLedProbeCache(string filePath) : ILedProbeCache
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly object _gate = new();

    public string FilePath { get; } = filePath;

    public LedProbeEntry? Get(string key)
    {
        lock (_gate) return Load().GetValueOrDefault(key);
    }

    public void Put(string key, LedProbeEntry entry)
    {
        lock (_gate)
        {
            var all = Load();
            all[key] = entry;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
    }

    private Dictionary<string, LedProbeEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            return JsonSerializer.Deserialize<Dictionary<string, LedProbeEntry>>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch (Exception)
        {
            return new(); // corrupt cache: behave as empty, it will be rewritten
        }
    }
}

public sealed class InMemoryLedProbeCache : ILedProbeCache
{
    private readonly Dictionary<string, LedProbeEntry> _entries = new();
    public LedProbeEntry? Get(string key) { lock (_entries) return _entries.GetValueOrDefault(key); }
    public void Put(string key, LedProbeEntry entry) { lock (_entries) _entries[key] = entry; }
}
