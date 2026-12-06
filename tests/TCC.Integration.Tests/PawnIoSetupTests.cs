using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using TCC.Infrastructure;

namespace TCC.Integration.Tests;

/// <summary>
/// The PawnIO installer flow with fake downloads and a stand-in installer (<c>cmd /c exit N</c>); nothing is installed.
/// </summary>
public sealed class PawnIoSetupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tcc-pawnio-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp */ }
    }

    private sealed class Handler(HttpContent content, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }
        public string UserAgent { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested = request.RequestUri;
            UserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    /// <summary>A response body without a Content-Length, like a chunked transfer.</summary>
    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class Recorder : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private string[] Files() => Directory.Exists(_dir) ? Directory.GetFiles(_dir) : [];

    private string WriteInstaller(out string hash)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "PawnIO_setup.exe");
        var bytes = RandomNumberGenerator.GetBytes(256);
        File.WriteAllBytes(path, bytes);
        hash = Hash(bytes);
        return path;
    }

    private static Process? ExitWith(int code) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c exit {code}") { UseShellExecute = false, CreateNoWindow = true });

    [Fact]
    public void PinnedRelease_IsTheOfficialPawnIoSetup()
    {
        Assert.Equal("https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe", PawnIoSetup.DownloadUri.AbsoluteUri);
        Assert.Matches("^[0-9a-f]{64}$", PawnIoSetup.Sha256);
        Assert.Equal("-install -silent", PawnIoSetup.InstallArguments);
    }

    [Fact]
    public async Task Download_TheExpectedFile_IsKept_WithProgress()
    {
        var body = RandomNumberGenerator.GetBytes(300_000);
        var handler = new Handler(new ByteArrayContent(body));
        var progress = new Recorder();

        var path = await PawnIoSetup.DownloadAsync(_dir, body.Length, Hash(body), progress, handler, default);

        Assert.Equal(body, await File.ReadAllBytesAsync(path));
        Assert.Equal(PawnIoSetup.DownloadUri, handler.Requested);
        Assert.StartsWith("ThermalrightControlCenter/", handler.UserAgent);
        Assert.Equal(1.0, progress.Values[^1], 3);
        Assert.Equal([path], Files()); // no leftover .part file
    }

    [Fact]
    public async Task Download_WithTheWrongHash_IsDeleted_AndNeverReturned()
    {
        var body = RandomNumberGenerator.GetBytes(1000);
        var ex = await Assert.ThrowsAsync<PawnIoVerificationException>(() =>
            PawnIoSetup.DownloadAsync(_dir, body.Length, Hash([1, 2, 3]), null, new Handler(new ByteArrayContent(body)), default));
        Assert.Contains("SHA-256", ex.Message);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Download_WithTheWrongAnnouncedSize_IsRejected()
    {
        var body = new byte[10];
        await Assert.ThrowsAsync<PawnIoVerificationException>(() =>
            PawnIoSetup.DownloadAsync(_dir, 999, Hash(body), null, new Handler(new ByteArrayContent(body)), default));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Download_LargerThanExpected_StopsWhileStreaming()
    {
        var body = new byte[5000];
        var content = new StreamContent(new NonSeekableStream(body));
        Assert.Null(content.Headers.ContentLength);
        await Assert.ThrowsAsync<PawnIoVerificationException>(() =>
            PawnIoSetup.DownloadAsync(_dir, 100, Hash(body), null, new Handler(content), default));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Download_HttpError_LeavesNothingBehind()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            PawnIoSetup.DownloadAsync(_dir, 10, Hash(new byte[10]), null, new Handler(new ByteArrayContent([]), HttpStatusCode.NotFound), default));
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData(0, PawnIoInstallOutcome.Installed)]
    [InlineData(3010, PawnIoInstallOutcome.InstalledRestartRequired)]
    [InlineData(1223, PawnIoInstallOutcome.Declined)]
    [InlineData(5, PawnIoInstallOutcome.Failed)]
    public async Task Install_MapsTheInstallerExitCode(int code, PawnIoInstallOutcome expected)
    {
        var path = WriteInstaller(out var hash);
        string? started = null, arguments = null;
        var result = await PawnIoSetup.InstallAsync(path, hash, (p, a) => { (started, arguments) = (p, a); return ExitWith(code); }, default);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(code, result.ExitCode);
        Assert.Equal(path, started);
        Assert.Equal("-install -silent", arguments);
    }

    [Theory]
    [InlineData(true, PawnIoInstallOutcome.Installed)]
    [InlineData(false, PawnIoInstallOutcome.Failed)]
    public async Task Install_AlreadyExists_CountsAsInstalledOnlyWhenTheDriverIsRegistered(bool registered, PawnIoInstallOutcome expected)
    {
        var path = WriteInstaller(out var hash);
        var result = await PawnIoSetup.InstallAsync(path, hash, (_, _) => ExitWith(183), default, () => registered);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(183, result.ExitCode);
    }

    [Fact]
    public async Task Install_DeclinedWindowsPrompt_IsReportedAsDeclined()
    {
        var path = WriteInstaller(out var hash);
        var result = await PawnIoSetup.InstallAsync(path, hash, (_, _) => throw new Win32Exception(1223), default);
        Assert.Equal(PawnIoInstallOutcome.Declined, result.Outcome);
    }

    [Fact]
    public async Task Install_AFileThatChanged_IsNeverStarted()
    {
        var path = WriteInstaller(out _);
        var started = false;
        var result = await PawnIoSetup.InstallAsync(path, Hash([9]), (_, _) => { started = true; return null; }, default);
        Assert.False(started);
        Assert.Equal(PawnIoInstallOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task Install_TheFileCannotBeReplacedWhileTheInstallerRuns()
    {
        var path = WriteInstaller(out var hash);
        var writeBlocked = false;
        await PawnIoSetup.InstallAsync(path, hash, (p, _) =>
        {
            try { File.WriteAllBytes(p, [0]); } catch (IOException) { writeBlocked = true; }
            return ExitWith(0);
        }, default);
        Assert.True(writeBlocked);
    }
}
