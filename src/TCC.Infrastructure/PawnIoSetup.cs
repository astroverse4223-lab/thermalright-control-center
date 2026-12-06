using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using TCC.Core;

namespace TCC.Infrastructure;

public enum PawnIoInstallOutcome
{
    Installed,
    /// <summary>Installed; Windows must restart before the driver is usable.</summary>
    InstalledRestartRequired,
    /// <summary>The user declined the Windows permission prompt. Nothing was changed.</summary>
    Declined,
    Failed,
}

public sealed record PawnIoInstallResult(PawnIoInstallOutcome Outcome, string Message, int? ExitCode = null);

/// <summary>The download was not the expected PawnIO installer; it was deleted and never run.</summary>
public sealed class PawnIoVerificationException(string message) : Exception(message);

/// <summary>
/// Installs PawnIO, the signed kernel driver LibreHardwareMonitor needs for CPU temperature/power and motherboard fans,
/// only when the user asks for it. The installer is not bundled (its licence is freeware, not open source). It is
/// downloaded from the publisher's official GitHub release and run only if its SHA-256 matches the value pinned here, so
/// a changed or substituted file is never executed. The file stays locked against writes from the check until the
/// installer exits.
/// </summary>
public static class PawnIoSetup
{
    public const string Version = "2.2.0";
    public const string Publisher = "namazso";
    public const string HomePage = "https://pawnio.eu";
    public const string ReleasePage = "https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0";
    public static readonly Uri DownloadUri = new("https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe");

    /// <summary>SHA-256 of the official PawnIO_setup.exe 2.2.0 (matches GitHub's asset digest and the winget manifest).</summary>
    public const string Sha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032";
    public const long Size = 3_410_960;

    /// <summary>The installer's documented unattended switches (also used by its winget manifest).</summary>
    public const string InstallArguments = "-install -silent";

    private const int ErrorSuccess = 0;
    private const int ErrorSuccessRebootRequired = 3010;
    private const int ErrorCancelled = 1223;
    /// <summary>ERROR_ALREADY_EXISTS: what the installer returns when PawnIO is already installed.</summary>
    private const int ErrorAlreadyExists = 183;

    /// <summary>Default download folder (the installer is deleted again after it ran).</summary>
    public static string DownloadDirectory => Path.Combine(Path.GetTempPath(), ProductInfo.ProductName, "pawnio");

    /// <summary>
    /// Downloads the installer, checking size while streaming and the SHA-256 at the end. Returns the file path.
    /// Throws <see cref="PawnIoVerificationException"/> (file deleted) or <see cref="HttpRequestException"/>.
    /// </summary>
    public static Task<string> DownloadAsync(string directory, IProgress<double>? progress = null,
        HttpMessageHandler? handler = null, CancellationToken ct = default) =>
        DownloadAsync(directory, Size, Sha256, progress, handler, ct);

    internal static async Task<string> DownloadAsync(string directory, long expectedSize, string expectedSha256,
        IProgress<double>? progress, HttpMessageHandler? handler, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "PawnIO_setup.exe");
        var partial = target + ".part";
        try
        {
            using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            http.Timeout = TimeSpan.FromMinutes(3);
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"{ProductInfo.ProductName.Replace(" ", "")}/{SafeVersion()}");
            using var response = await http.GetAsync(DownloadUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } announced && announced != expectedSize)
                throw new PawnIoVerificationException($"The server offered {announced:N0} bytes instead of {expectedSize:N0}; this is not the expected PawnIO {Version} installer.");

            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > expectedSize) throw new PawnIoVerificationException($"The download is larger than the expected PawnIO {Version} installer.");
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report((double)total / expectedSize);
                }
            }

            await using (var check = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (!HashMatches(check, expectedSha256))
                    throw new PawnIoVerificationException($"The downloaded file does not match the official PawnIO {Version} installer (SHA-256 mismatch). It was deleted and not run.");

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>
    /// Runs a downloaded installer with administrator rights (Windows shows its permission prompt unless this process is
    /// already elevated) and waits for it. Re-checks the hash first, holding the file read-only until the installer exits.
    /// </summary>
    public static Task<PawnIoInstallResult> InstallAsync(string installerPath, CancellationToken ct = default) =>
        InstallAsync(installerPath, Sha256, StartElevated, ct, () => Elevation.IsPawnIoInstalled);

    /// <summary>
    /// Testable core: the expected hash, the process start and the "is PawnIO installed" check are injected
    /// (no check = treated as not installed).
    /// </summary>
    internal static async Task<PawnIoInstallResult> InstallAsync(string installerPath, string expectedSha256,
        Func<string, string, Process?> start, CancellationToken ct, Func<bool>? isInstalled = null)
    {
        int exitCode;
        await using (var guard = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!HashMatches(guard, expectedSha256))
                return new(PawnIoInstallOutcome.Failed, $"The installer file does not match the official PawnIO {Version} installer, so it was not run.");

            Process? process;
            try
            {
                process = start(installerPath, InstallArguments);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new(PawnIoInstallOutcome.Declined, "Windows permission was declined. Nothing was installed.");
            }
            if (process is null) return new(PawnIoInstallOutcome.Failed, "The PawnIO installer could not be started.");
            using (process)
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                exitCode = process.ExitCode;
            }
        }

        return exitCode switch
        {
            ErrorSuccess => new(PawnIoInstallOutcome.Installed, $"PawnIO {Version} is installed.", exitCode),
            ErrorSuccessRebootRequired => new(PawnIoInstallOutcome.InstalledRestartRequired,
                $"PawnIO {Version} is installed. Windows needs to restart before it can be used.", exitCode),
            ErrorCancelled => new(PawnIoInstallOutcome.Declined, "The PawnIO installer was cancelled. Nothing was installed.", exitCode),
            // Only trusted when Windows confirms the driver is registered.
            ErrorAlreadyExists when isInstalled?.Invoke() == true => new(PawnIoInstallOutcome.Installed, "PawnIO is already installed.", exitCode),
            _ => new(PawnIoInstallOutcome.Failed, $"The PawnIO installer reported an error (code {exitCode}).", exitCode),
        };
    }

    /// <summary>True while a PawnIO installer (for example from an earlier attempt) is still running.</summary>
    public static bool IsInstallerRunning
    {
        get
        {
            var running = Process.GetProcessesByName("PawnIO_setup");
            foreach (var p in running) p.Dispose();
            return running.Length > 0;
        }
    }

    public static bool HashMatches(Stream stream, string expectedSha256 = Sha256)
    {
        stream.Position = 0;
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        return string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file; best effort */ }
    }

    private static Process? StartElevated(string path, string arguments) =>
        Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });

    private static string SafeVersion()
    {
        var v = ProductInfo.Version;
        var plus = v.IndexOf('+');
        return plus > 0 ? v[..plus] : v;
    }
}
