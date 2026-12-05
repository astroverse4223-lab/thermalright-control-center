using TCC.Core;

namespace TCC.Infrastructure;

/// <summary>
/// File-system locations. Installed builds keep settings in %APPDATA% (roaming) and caches/logs in %LOCALAPPDATA%.
/// A portable build (marker file <c>portable.txt</c> next to the executable) keeps everything in <c>.\Data</c>.
/// These folders are never inside the install directory, so updates and reinstalls preserve user data.
/// </summary>
public sealed class AppPaths
{
    public const string PortableMarker = "portable.txt";

    public AppPaths(string? baseDirectoryOverride = null)
    {
        var exeDir = AppContext.BaseDirectory;
        IsPortable = baseDirectoryOverride is null && File.Exists(Path.Combine(exeDir, PortableMarker));

        if (baseDirectoryOverride is not null)
        {
            Roaming = Path.Combine(baseDirectoryOverride, "Roaming");
            Local = Path.Combine(baseDirectoryOverride, "Local");
        }
        else if (IsPortable)
        {
            Roaming = Local = Path.Combine(exeDir, "Data");
        }
        else
        {
            Roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.DataFolderName);
            Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductInfo.DataFolderName);
        }
    }

    public bool IsPortable { get; }
    public string Roaming { get; }
    public string Local { get; }

    public string SettingsFile => Path.Combine(Roaming, "settings.json");
    public string ProfilesDirectory => Path.Combine(Roaming, "profiles");
    public string ThemesDirectory => Path.Combine(Roaming, "themes");
    public string MediaDirectory => Path.Combine(Roaming, "media");
    public string LogsDirectory => Path.Combine(Local, "logs");
    public string CrashDirectory => Path.Combine(Local, "crash");
    public string ReportsDirectory => Path.Combine(Local, "reports");

    /// <summary>Shared with tcc-diag so both reuse the one-shot LED handshake result.</summary>
    public string LedProbeCacheFile => Path.Combine(Local, "led_probe_cache.json");

    public void EnsureCreated()
    {
        foreach (var d in new[] { Roaming, Local, ProfilesDirectory, ThemesDirectory, MediaDirectory, LogsDirectory, CrashDirectory, ReportsDirectory })
            Directory.CreateDirectory(d);
    }
}
