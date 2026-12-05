using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TCC.Profiles;

/// <summary>
/// Stores user profiles as individual JSON files (<c>profiles/&lt;id&gt;.json</c>) and exposes them together with the
/// built-in profiles. Export/import uses the same JSON as a <c>.tccprofile</c> file.
/// </summary>
public sealed class ProfileStore
{
    public const string FileExtension = ".tccprofile";
    private readonly ILogger _log;

    public ProfileStore(string folder, ILogger? log = null)
    {
        Folder = folder;
        _log = log ?? NullLogger.Instance;
        Directory.CreateDirectory(folder);
    }

    public string Folder { get; }

    public event EventHandler? Changed;

    public IReadOnlyList<Profile> List()
    {
        var result = BuiltInProfiles.All.ToList();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            try
            {
                var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file), ProfileJson.Options);
                if (p is null) continue;
                p.Normalize();
                p.Id = Path.GetFileNameWithoutExtension(file);
                p.IsBuiltIn = false;
                result.Add(p);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Skipping unreadable profile {File}", file);
            }
        }
        return result;
    }

    public Profile? Find(string id) => List().FirstOrDefault(p => p.Id == id);

    public Profile Save(Profile profile)
    {
        if (profile.IsBuiltIn) throw new InvalidOperationException("Built-in profiles cannot be modified; duplicate it first.");
        if (!IsValidId(profile.Id)) profile.Id = "p" + Guid.NewGuid().ToString("N")[..11];
        profile.Modified = DateTimeOffset.Now;
        var path = Path.Combine(Folder, profile.Id + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(profile, ProfileJson.Options));
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(tmp, path);
        Changed?.Invoke(this, EventArgs.Empty);
        return profile;
    }

    public Profile Duplicate(Profile source, string? name = null)
    {
        var copy = source.Clone();
        copy.Id = "p" + Guid.NewGuid().ToString("N")[..11];
        copy.IsBuiltIn = false;
        copy.Kind = ProfileKind.Custom;
        copy.Name = name ?? $"{source.Name} (copy)";
        return Save(copy);
    }

    public void Delete(string id)
    {
        if (!IsValidId(id)) return;
        var path = Path.Combine(Folder, id + ".json");
        if (File.Exists(path)) File.Delete(path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Export(Profile profile, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(profile, ProfileJson.Options));

    public Profile Import(string path)
    {
        if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("Profile file is too large.");
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), ProfileJson.Options)
                ?? throw new InvalidDataException("Not a profile file.");
        p.Id = "p" + Guid.NewGuid().ToString("N")[..11];
        p.IsBuiltIn = false;
        if (p.Kind != ProfileKind.Custom && BuiltInProfiles.All.Any(b => b.Name == p.Name)) p.Name += " (imported)";
        p.Normalize();
        return Save(p);
    }

    private static bool IsValidId(string id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && !id.StartsWith("builtin-");
}
