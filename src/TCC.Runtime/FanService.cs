using Microsoft.Extensions.Logging;
using TCC.Core.Sensors;
using TCC.FanControl;

namespace TCC.Runtime;

/// <summary>Bridges settings and the fan controller. Fans are read-only unless every safety condition is met.</summary>
public sealed class FanService : IAsyncDisposable
{
    private readonly SettingsService _settings;
    private readonly ILogger _log;

    public FanService(IFanBackend backend, IHardwareMonitor monitor, SettingsService settings, string markerFile, ILoggerFactory loggers)
    {
        _settings = settings;
        _log = loggers.CreateLogger<FanService>();
        Backend = backend;
        Controller = new FanController(backend, monitor, markerFile, loggers.CreateLogger<FanController>());
        Controller.Settings = settings.Read(s => s.Fans.Clone());
    }

    public IFanBackend Backend { get; }
    public FanController Controller { get; }

    public void Start()
    {
        if (Controller.PreviousSessionNotRestored)
            _log.LogWarning("The previous session ended while controlling fans; BIOS control is being restored where possible. A reboot guarantees firmware defaults.");
        Controller.Start();
    }

    public void ReloadSettings() => Controller.Settings = _settings.Read(s => s.Fans.Clone());

    public void Apply(FanControlSettings settings)
    {
        var copy = settings.Clone();
        _settings.Update("fans", s => s.Fans = copy);
        Controller.Settings = copy;
    }

    public async Task<FanVerificationResult> VerifyAsync(string channelId)
    {
        var result = await Controller.VerifyAsync(channelId).ConfigureAwait(false);
        _log.LogInformation("Fan write test for {Channel}: {Result}", channelId, result.Message);
        if (result.Success)
        {
            var updated = _settings.Read(s => s.Fans.Clone());
            updated.For(channelId).VerifiedAt = DateTimeOffset.Now;
            Apply(updated);
        }
        return result;
    }

    public void Suspend() => Controller.RestoreAll();

    public ValueTask DisposeAsync() => Controller.DisposeAsync();
}
