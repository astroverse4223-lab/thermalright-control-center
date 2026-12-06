using System.Text.Json;
using TCC.Core.Color;
using TCC.Display;
using TCC.FanControl;
using TCC.LcdStudio;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Profiles;

namespace TCC.Integration.Tests;

public class ProfileTests
{
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, ProfileJson.Options);

    [Fact]
    public void BuiltInProfiles_AreValid()
    {
        var all = BuiltInProfiles.All;
        Assert.Equal([BuiltInProfiles.SilentId, BuiltInProfiles.BalancedId, BuiltInProfiles.GamingId, BuiltInProfiles.PerformanceId], all.Select(p => p.Id));
        var themeIds = StarterThemes.Create(320, 320).Select(t => t.Id).ToHashSet();
        foreach (var p in all)
        {
            Assert.True(p.IsBuiltIn);
            Assert.NotEqual(ProfileKind.Custom, p.Kind);
            Assert.False(string.IsNullOrWhiteSpace(p.Description));

            var led = p.Led[Profile.AnyDevice];
            var normalized = led.Clone();
            normalized.Normalize();
            Assert.Equal(Json(normalized), Json(led));          // already within range
            Assert.NotEqual(LedEffectMode.Off, led.Global.Mode);

            var lcd = p.Lcd[Profile.AnyDevice];
            Assert.Equal(LcdContentKind.Theme, lcd.Content);
            Assert.Contains(lcd.ThemeId, themeIds);             // points at a theme that exists

            Assert.NotNull(p.FanCurve);
            Assert.NotEmpty(p.FanCurve.Points);
            Assert.All(p.FanCurve.Points, pt => Assert.InRange(pt.Percent, 0, 100));
        }
        Assert.Contains(all, p => p.Id == new AppSettings().ActiveProfileId);
        // Every call returns fresh instances (callers may mutate them).
        BuiltInProfiles.All[0].Name = "mutated";
        Assert.Equal("Silent", BuiltInProfiles.All[0].Name);
    }

    [Fact]
    public void ApplyTo_ADefaultEntryChangesTheLighting_ButKeepsWhatTheDigitsShow()
    {
        var settings = new AppSettings();
        settings.Led["QUBE"] = new LedDeviceSettings
        {
            Global = new ZoneLighting { Mode = LedEffectMode.Static },
            EnabledPages = ["cpu-temp", "gpu-temp"], FixedPage = "cpu-temp", PageSeconds = 30, SkipUnavailablePages = false,
            ScrollText = "Dave", ScrollSpeed = 5, ShowMetrics = false, Unit = TemperatureUnit.Fahrenheit,
            CpuTemperature = CpuTemperatureReading.CoreAverage, ReadingSmoothing = 25,
        };

        BuiltInProfiles.All.Single(p => p.Id == BuiltInProfiles.PerformanceId).ApplyTo(settings, ["QUBE"], []);

        var led = settings.Led["QUBE"];
        Assert.Equal(LedEffectMode.LoadLinked, led.Global.Mode);   // the profile's lighting
        Assert.Equal(["cpu-temp", "gpu-temp"], led.EnabledPages); // the user's display choices
        Assert.Equal("cpu-temp", led.FixedPage);
        Assert.Equal(30, led.PageSeconds);
        Assert.False(led.SkipUnavailablePages);
        Assert.Equal("Dave", led.ScrollText);
        Assert.Equal(5, led.ScrollSpeed);
        Assert.False(led.ShowMetrics);
        Assert.Equal(TemperatureUnit.Fahrenheit, led.Unit);
        Assert.Equal(CpuTemperatureReading.CoreAverage, led.CpuTemperature);
        Assert.Equal(25, led.ReadingSmoothing);
    }

    [Fact]
    public void ApplyTo_AnEntryForTheDevice_RestoresItsDisplayChoicesToo()
    {
        var profile = new Profile();
        profile.Led["QUBE"] = new LedDeviceSettings { FixedPage = "gpu-temp", ScrollText = "GG" };
        var settings = new AppSettings();
        settings.Led["QUBE"] = new LedDeviceSettings { FixedPage = "cpu-temp", ScrollText = "Dave" };

        profile.ApplyTo(settings, ["QUBE"], []);

        Assert.Equal("gpu-temp", settings.Led["QUBE"].FixedPage);
        Assert.Equal("GG", settings.Led["QUBE"].ScrollText);
    }

    [Fact]
    public void ApplyTo_UsesDeviceSpecificSettingsBeforeTheDefault()
    {
        var profile = new Profile { Id = "p1" };
        profile.Led[Profile.AnyDevice] = new LedDeviceSettings { Brightness = 40 };
        profile.Led["LED-B"] = new LedDeviceSettings { Brightness = 90 };
        profile.Lcd[Profile.AnyDevice] = new LcdDeviceSettings { ThemeId = "builtin-graphs" };

        var settings = new AppSettings();
        settings.Led["LED-OLD"] = new LedDeviceSettings { Brightness = 10, ManualModelCode = "LC1" };
        settings.Fans.Channels.Add(new FanChannelSettings { ChannelId = "fan1", Curve = FanCurve.Silent() });
        profile.FanCurve = FanCurve.Performance();

        profile.ApplyTo(settings, ["LED-A", "LED-B"], ["LCD-A"]);

        Assert.Equal(40, settings.Led["LED-A"].Brightness);
        Assert.Equal(90, settings.Led["LED-B"].Brightness);
        Assert.Equal(40, settings.Led["LED-OLD"].Brightness);          // known but disconnected devices are updated too
        Assert.Equal("LC1", settings.Led["LED-OLD"].ManualModelCode);  // hardware facts stay with the device
        Assert.Equal("builtin-graphs", settings.Lcd["LCD-A"].ThemeId);
        Assert.Equal("Performance", settings.Fans.Channels[0].Curve.Name);
        Assert.Equal("p1", settings.ActiveProfileId);

        // The applied settings are copies.
        settings.Led["LED-A"].Brightness = 1;
        Assert.Equal(40, profile.Led[Profile.AnyDevice].Brightness);
    }

    [Fact]
    public void ApplyTo_WithoutFanCurve_LeavesFansAlone()
    {
        var settings = new AppSettings();
        settings.Fans.Channels.Add(new FanChannelSettings { ChannelId = "fan1", Curve = FanCurve.Silent() });
        new Profile().ApplyTo(settings, ["LED"], ["LCD"]);
        Assert.Equal("Silent", settings.Fans.Channels[0].Curve.Name);
        Assert.False(settings.Led.ContainsKey("LED"));   // nothing to apply
    }

    [Fact]
    public void CaptureFrom_ThenApplyTo_RoundTripsTheActiveConfiguration()
    {
        var source = new AppSettings();
        source.Led["LED-A"] = new LedDeviceSettings
        {
            Brightness = 55, PerZone = true, Global = new ZoneLighting { Mode = LedEffectMode.Breathing, Color = new Rgb(1, 2, 3), Speed = 2 },
            Zones = { ["border"] = new ZoneLighting { Mode = LedEffectMode.Static, Color = new Rgb(9, 9, 9) } },
            EnabledPages = ["cpu-temp"],
        };
        source.Lcd["LCD-A"] = new LcdDeviceSettings
        {
            Content = LcdContentKind.Media, MediaPath = @"C:\media\clip.mp4", TrimStartSeconds = 2, Display = new DisplayOptions { Rotation = 180, Brightness = 70 },
        };
        source.Fans.Channels.Add(new FanChannelSettings { ChannelId = "fan1", Controlled = true, Curve = FanCurve.Performance() });

        var profile = new Profile { Name = "Captured" };
        profile.CaptureFrom(source);
        Assert.Equal("Performance", profile.FanCurve!.Name);

        // Through JSON, as the profile store would persist it.
        var restored = JsonSerializer.Deserialize<Profile>(Json(profile), ProfileJson.Options)!;
        var target = new AppSettings();
        target.Fans.Channels.Add(new FanChannelSettings { ChannelId = "fan1", Curve = FanCurve.Silent() });
        restored.ApplyTo(target, ["LED-A"], ["LCD-A"]);

        Assert.Equal(Json(source.Led), Json(target.Led));
        Assert.Equal(Json(source.Lcd), Json(target.Lcd));
        Assert.Equal(Json(source.Fans.Channels[0].Curve), Json(target.Fans.Channels[0].Curve));
    }

    [Fact]
    public void CaptureFrom_OnlyTakesTheCurveOfAControlledChannel()
    {
        var s = new AppSettings();
        s.Fans.Channels.Add(new FanChannelSettings { ChannelId = "fan1", Controlled = false, Curve = FanCurve.FullSpeed() });
        var p = new Profile();
        p.CaptureFrom(s);
        Assert.Null(p.FanCurve);
    }

    [Fact]
    public void Clone_IsDeep()
    {
        var p = BuiltInProfiles.All[1];
        var c = p.Clone();
        Assert.True(c.IsBuiltIn);
        c.Led[Profile.AnyDevice].Brightness = 1;
        c.FanCurve!.Points[0].Percent = 99;
        Assert.Equal(70, p.Led[Profile.AnyDevice].Brightness);
        Assert.NotEqual(99, p.FanCurve!.Points[0].Percent);
    }
}

public class ProfileStoreTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly ProfileStore _store;

    public ProfileStoreTests() => _store = new ProfileStore(_tmp.Combine("profiles"));

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void List_ContainsBuiltInsAndSavedProfiles()
    {
        Assert.Equal(4, _store.List().Count);
        _store.Save(new Profile { Id = "mine", Name = "Mine" });
        var list = _store.List();
        Assert.Equal(5, list.Count);
        var found = _store.Find("mine")!;
        Assert.Equal("Mine", found.Name);
        Assert.False(found.IsBuiltIn);
        Assert.True(File.Exists(Path.Combine(_store.Folder, "mine.json")));
    }

    [Fact]
    public void Save_RejectsBuiltIns_AndSanitizesIds()
    {
        Assert.Throws<InvalidOperationException>(() => _store.Save(BuiltInProfiles.All[0]));
        foreach (var bad in new[] { "../escape", "builtin-silent", "has space", "", new string('a', 65) })
        {
            var p = _store.Save(new Profile { Id = bad, Name = "x" });
            Assert.NotEqual(bad, p.Id);
            Assert.StartsWith("p", p.Id);
        }
        Assert.Empty(Directory.GetFiles(_tmp.Path, "*.json", SearchOption.TopDirectoryOnly));
        Assert.Equal(5, Directory.GetFiles(_store.Folder, "*.json").Length);
    }

    [Fact]
    public void Save_Twice_KeepsBackup()
    {
        var p = _store.Save(new Profile { Id = "p-one", Name = "v1" });
        p.Name = "v2";
        _store.Save(p);
        Assert.Equal("v2", _store.Find("p-one")!.Name);
        Assert.True(File.Exists(Path.Combine(_store.Folder, "p-one.json.bak")));
        Assert.Equal(5, _store.List().Count);   // .bak and .tmp are not listed
    }

    [Fact]
    public void Duplicate_BuiltIn_CreatesCustomCopy()
    {
        var copy = _store.Duplicate(BuiltInProfiles.All[2]);
        Assert.Equal("Gaming (copy)", copy.Name);
        Assert.Equal(ProfileKind.Custom, copy.Kind);
        Assert.False(copy.IsBuiltIn);
        Assert.NotEqual(BuiltInProfiles.GamingId, copy.Id);
        Assert.Equal(LedEffectMode.Rainbow, _store.Find(copy.Id)!.Led[Profile.AnyDevice].Global.Mode);
    }

    [Fact]
    public void Delete_RemovesUserProfiles_AndIgnoresBuiltIns()
    {
        var p = _store.Save(new Profile { Id = "gone", Name = "Gone" });
        _store.Delete(p.Id);
        Assert.Null(_store.Find("gone"));
        _store.Delete(BuiltInProfiles.SilentId);
        _store.Delete("../../etc");
        Assert.NotNull(_store.Find(BuiltInProfiles.SilentId));
    }

    [Fact]
    public void ExportImport_RoundTrip_AssignsNewIdAndNormalizes()
    {
        var p = new Profile { Id = "orig", Name = "Exported", Kind = ProfileKind.Custom, FanCurve = FanCurve.Balanced() };
        p.Led["*"] = new LedDeviceSettings { Brightness = 65 };
        var file = _tmp.Combine("x" + ProfileStore.FileExtension);
        _store.Export(p, file);

        var imported = _store.Import(file);
        Assert.NotEqual("orig", imported.Id);
        Assert.Equal("Exported", imported.Name);
        Assert.Equal(65, imported.Led["*"].Brightness);
        Assert.Equal("Balanced", imported.FanCurve!.Name);
        Assert.NotNull(_store.Find(imported.Id));

        // Hand-edited file with out-of-range values and a name clashing with a built-in.
        File.WriteAllText(file, """
            { "name": "Silent", "kind": "Silent",
              "led": { "*": { "brightness": 500, "pageSeconds": 0, "global": { "speed": 99, "brightness": -3 } } },
              "lcd": { "*": { "display": { "rotation": 450, "brightness": 0, "frameRate": 1000 } } } }
            """);
        var clamped = _store.Import(file);
        Assert.Equal("Silent (imported)", clamped.Name);
        Assert.Equal(100, clamped.Led["*"].Brightness);
        Assert.Equal(1, clamped.Led["*"].PageSeconds);
        Assert.Equal(4, clamped.Led["*"].Global.Speed);
        Assert.Equal(0, clamped.Led["*"].Global.Brightness);
        Assert.Equal(90, clamped.Lcd["*"].Display.Rotation);
        Assert.Equal(5, clamped.Lcd["*"].Display.Brightness);
        Assert.Equal(60, clamped.Lcd["*"].Display.FrameRate);
    }

    [Fact]
    public void Import_RejectsOversizedAndInvalidFiles()
    {
        var big = _tmp.Combine("big" + ProfileStore.FileExtension);
        File.WriteAllText(big, "{\"name\":\"" + new string('x', 2 * 1024 * 1024 + 10) + "\"}");
        Assert.Throws<InvalidDataException>(() => _store.Import(big));

        var bad = _tmp.Combine("bad" + ProfileStore.FileExtension);
        File.WriteAllText(bad, "not json");
        Assert.ThrowsAny<JsonException>(() => _store.Import(bad));
        File.WriteAllText(bad, "null");
        Assert.Throws<InvalidDataException>(() => _store.Import(bad));
        Assert.Equal(4, _store.List().Count);
    }

    [Fact]
    public void List_SkipsCorruptFiles()
    {
        _store.Save(new Profile { Id = "ok", Name = "OK" });
        File.WriteAllText(Path.Combine(_store.Folder, "broken.json"), "{ nope");
        Assert.Equal(5, _store.List().Count);
    }
}
