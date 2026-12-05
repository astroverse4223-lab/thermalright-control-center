using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TCC.LcdStudio;

/// <summary>A theme on disk (or built in) as listed in the Theme Library.</summary>
public sealed record ThemeEntry(ThemeDocument Document, string? Folder)
{
    public string Id => Document.Id;
    public string Name => Document.Name;
    public bool IsBuiltIn => Document.IsBuiltIn;
    public string? PreviewPath => Folder is null ? null : Path.Combine(Folder, ThemeLibrary.PreviewFileName);
}

/// <summary>
/// Stores user themes as folders (<c>&lt;themes&gt;/&lt;id&gt;/theme.json</c> plus media files) and handles
/// <c>.tcctheme</c> packages (a zip of that folder). Imports are validated: no paths outside the theme folder,
/// a size limit and a file-type allow-list, so a downloaded theme cannot write anywhere else on disk.
/// </summary>
public sealed class ThemeLibrary
{
    public const string ThemeFileName = "theme.json";
    public const string PreviewFileName = "preview.png";
    public const string PackageExtension = ".tcctheme";
    public const long MaxPackageBytes = 512L * 1024 * 1024;
    public const int MaxPackageEntries = 64;

    public static readonly string[] AllowedMediaExtensions =
        [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".mkv"];

    private readonly ILogger _log;

    public ThemeLibrary(string themesFolder, ILogger? log = null)
    {
        Folder = themesFolder;
        _log = log ?? NullLogger.Instance;
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public event EventHandler? Changed;

    /// <summary>Built-in themes for a panel size followed by user themes (newest first).</summary>
    public IReadOnlyList<ThemeEntry> List(int panelWidth, int panelHeight)
    {
        var result = StarterThemes.Create(panelWidth, panelHeight).Select(d => new ThemeEntry(d, null)).ToList();
        var user = new List<ThemeEntry>();
        foreach (var dir in Directory.EnumerateDirectories(Folder))
        {
            var file = Path.Combine(dir, ThemeFileName);
            if (!File.Exists(file)) continue;
            try
            {
                var doc = ThemeDocument.FromJson(File.ReadAllText(file));
                if (!string.Equals(doc.Id, Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase)) doc.Id = Path.GetFileName(dir);
                user.Add(new ThemeEntry(doc, dir));
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Skipping unreadable theme in {Dir}", dir);
            }
        }
        result.AddRange(user.OrderByDescending(e => e.Document.Modified));
        return result;
    }

    public ThemeEntry? Find(string id, int panelWidth, int panelHeight) =>
        List(panelWidth, panelHeight).FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    public string FolderFor(string id)
    {
        if (!ThemeDocument.IsSafeRelativeFile(id)) throw new ArgumentException("Invalid theme id", nameof(id));
        return Path.Combine(Folder, id);
    }

    /// <summary>Saves a user theme atomically. Built-in themes are saved as a new copy.</summary>
    public ThemeEntry Save(ThemeDocument doc)
    {
        if (doc.IsBuiltIn)
        {
            doc = doc.DeepClone();
            doc.Id = NewId();
        }
        doc.Validate();
        doc.Modified = DateTimeOffset.Now;
        var dir = FolderFor(doc.Id);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ThemeFileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, doc.ToJson());
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(tmp, path);
        Changed?.Invoke(this, EventArgs.Empty);
        return new ThemeEntry(doc, dir);
    }

    /// <summary>Saves a PNG preview next to the theme (shown as the library thumbnail).</summary>
    public void SavePreview(string id, byte[] png)
    {
        var dir = FolderFor(id);
        if (!Directory.Exists(dir)) return;
        File.WriteAllBytes(Path.Combine(dir, PreviewFileName), png);
    }

    /// <summary>Creates an editable copy (works for built-in and user themes; media files are copied).</summary>
    public ThemeEntry Duplicate(ThemeEntry source, string? newName = null)
    {
        var copy = source.Document.DeepClone();
        copy.Id = NewId();
        copy.Name = newName ?? $"{source.Name} (copy)";
        if (copy.Author == "Built-in") copy.Author = null;
        var entry = Save(copy);
        if (source.Folder is not null)
            foreach (var file in source.Document.ReferencedFiles().Distinct())
            {
                var from = Path.Combine(source.Folder, file);
                if (File.Exists(from)) File.Copy(from, Path.Combine(entry.Folder!, file), overwrite: true);
            }
        return entry;
    }

    public void Delete(string id)
    {
        var dir = FolderFor(id);
        if (!Directory.Exists(dir)) return;
        Directory.Delete(dir, recursive: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies a media file into the theme folder and returns the stored file name.</summary>
    public string ImportMedia(string themeId, string sourcePath)
    {
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!AllowedMediaExtensions.Contains(ext)) throw new InvalidDataException($"Unsupported media type '{ext}'.");
        var dir = FolderFor(themeId);
        Directory.CreateDirectory(dir);
        var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(sourcePath));
        var name = baseName + ext;
        for (var i = 2; File.Exists(Path.Combine(dir, name)); i++) name = $"{baseName}-{i}{ext}";
        File.Copy(sourcePath, Path.Combine(dir, name));
        return name;
    }

    /// <summary>Writes a <c>.tcctheme</c> package containing the theme JSON, its media and preview.</summary>
    public void Export(ThemeEntry entry, string packagePath)
    {
        var tmp = packagePath + ".tmp";
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var doc = entry.Document.DeepClone();
            var themeEntry = zip.CreateEntry(ThemeFileName, CompressionLevel.Optimal);
            using (var w = new StreamWriter(themeEntry.Open())) w.Write(doc.ToJson());
            if (entry.Folder is not null)
            {
                foreach (var file in doc.ReferencedFiles().Distinct().Append(PreviewFileName))
                {
                    var path = Path.Combine(entry.Folder, file);
                    if (File.Exists(path)) zip.CreateEntryFromFile(path, file, CompressionLevel.Fastest);
                }
            }
        }
        File.Move(tmp, packagePath, overwrite: true);
    }

    /// <summary>Imports a <c>.tcctheme</c> package as a new user theme.</summary>
    public ThemeEntry Import(string packagePath)
    {
        var info = new FileInfo(packagePath);
        if (!info.Exists) throw new FileNotFoundException("Theme package not found", packagePath);
        if (info.Length > MaxPackageBytes) throw new InvalidDataException("Theme package is too large.");

        using var zip = ZipFile.OpenRead(packagePath);
        if (zip.Entries.Count > MaxPackageEntries) throw new InvalidDataException("Theme package contains too many files.");
        var themeJson = zip.GetEntry(ThemeFileName) ?? throw new InvalidDataException("Not a theme package (theme.json missing).");
        if (themeJson.Length > 4 * 1024 * 1024) throw new InvalidDataException("theme.json is too large.");
        long total = 0;
        foreach (var e in zip.Entries)
        {
            total += e.Length;
            if (total > MaxPackageBytes) throw new InvalidDataException("Theme package expands beyond the size limit.");
        }

        ThemeDocument doc;
        using (var r = new StreamReader(themeJson.Open())) doc = ThemeDocument.FromJson(r.ReadToEnd());
        doc.Id = NewId();
        doc.IsBuiltIn = false;

        var dir = FolderFor(doc.Id);
        Directory.CreateDirectory(dir);
        try
        {
            var wanted = doc.ReferencedFiles().Append(PreviewFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
            {
                // Only flat, referenced, allow-listed files are extracted; everything else is ignored.
                if (!ThemeDocument.IsSafeRelativeFile(e.FullName) || !wanted.Contains(e.FullName)) continue;
                var ext = Path.GetExtension(e.FullName).ToLowerInvariant();
                if (!AllowedMediaExtensions.Contains(ext)) continue;
                var target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                if (!target.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                e.ExtractToFile(target, overwrite: true);
            }
            return Save(doc);
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { /* best effort */ }
            throw;
        }
    }

    private static string NewId() => "t" + Guid.NewGuid().ToString("N")[..11];

    private static string SanitizeFileName(string name)
    {
        var chars = name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray();
        var s = new string(chars).Trim('-', '.');
        return string.IsNullOrEmpty(s) ? "media" : s.Length > 60 ? s[..60] : s;
    }
}
