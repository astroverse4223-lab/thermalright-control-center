using System.Text.Json;
using TCC.Core.Devices;
using TCC.Infrastructure;
using TCC.Lighting.Segments;
using TCC.Profiles;
using TCC.Protocols.Led;

namespace TCC.Integration.Tests;

/// <summary>Regression tests for defects found while writing the suites (see docs/CHECKLIST.md).</summary>
public class RegressionTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Settings_WithNullSections_LoadWithDefaults_InsteadOfFailingStartup()
    {
        const string json = """
            { "led": null, "lcd": { "a": null, "b": { "display": null, "themeId": null } }, "fans": { "channels": [null] },
              "automationRules": [null], "window": null, "manualLedModels": null, "deviceNicknames": null, "activeProfileId": null }
            """;
        var s = JsonSerializer.Deserialize<AppSettings>(json, JsonFileStore<AppSettings>.Options)!;
        s.Normalize();
        Assert.NotNull(s.Led);
        Assert.Equal(["b"], s.Lcd.Keys);
        Assert.NotNull(s.Lcd["b"].Display);
        Assert.Equal("builtin-dashboard", s.Lcd["b"].ThemeId);
        Assert.Empty(s.Fans.Channels);
        Assert.Empty(s.AutomationRules);
        Assert.NotNull(s.Window);
        Assert.NotNull(s.ManualLedModels);
        Assert.Equal(BuiltInProfiles.BalancedId, s.ActiveProfileId);
    }

    [Fact]
    public void ProfileFiles_WithNullSections_ImportAndList()
    {
        var store = new ProfileStore(_tmp.Combine("profiles"));
        var file = _tmp.Combine("hand-edited.tccprofile");
        File.WriteAllText(file, """{ "name": "Edited", "led": null, "lcd": { "x": { "display": null } } }""");
        var imported = store.Import(file);
        Assert.Empty(imported.Led);
        Assert.NotNull(imported.Lcd["x"].Display);

        File.WriteAllText(Path.Combine(store.Folder, "raw.json"), """{ "name": "Raw", "led": { "k": null }, "lcd": null }""");
        var raw = Assert.Single(store.List(), p => p.Name == "Raw");
        Assert.Empty(raw.Led);
        Assert.NotNull(raw.Lcd);
    }

    [Fact]
    public void Lf25_UsesItsOwnLayout_SoTheDecorationStripIsDriven()
    {
        var layout = SegmentLayouts.For(LedStyle.LF8, styleSub: 1);
        Assert.Equal(170, layout.LedCount);
        var table = LedWireOrder.GetTable(LedStyle.LF8, 1)!;
        Assert.All(table, i => Assert.InRange(i, 0, layout.LedCount - 1));
        Assert.Equal(layout.LedCount, table.Distinct().Count());
        Assert.Contains(layout.Zones, z => z.Id == "decoration");
        Assert.Same(SegmentLayouts.For(LedStyle.LF8), SegmentLayouts.For(LedStyle.LF8, styleSub: 0));
    }

    [Fact]
    public async Task CommandQueue_SurvivesAFrameThatThrowsOperationCanceled()
    {
        await using var queue = new DeviceCommandQueue("test", TimeSpan.Zero);
        await queue.SubmitFrameAsync(_ => throw new OperationCanceledException());
        var ran = await queue.EnqueueAsync("after", _ => true).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(ran);
        Assert.Equal(0, queue.Statistics.Errors);
    }

    [Fact]
    public void AppPaths_WithOverride_KeepTheLedProbeCacheInsideTheOverride()
    {
        var paths = new AppPaths(_tmp.Path);
        Assert.StartsWith(_tmp.Path, paths.LedProbeCacheFile);
    }
}
