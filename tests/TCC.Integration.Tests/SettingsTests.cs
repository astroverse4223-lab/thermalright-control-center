using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TCC.Core.Color;
using TCC.Core.Sensors;
using TCC.Display;
using TCC.FanControl;
using TCC.Infrastructure;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Protocols.Led;
using TCC.Profiles;
using TCC.Runtime;

namespace TCC.Integration.Tests;

public class AppSettingsTests
{
    private static readonly JsonSerializerOptions Options = JsonFileStore<AppSettings>.Options;

    /// <summary>Every section set to a non-default value.</summary>
    internal static AppSettings Populated()
    {
        var s = new AppSettings
        {
            StartMinimized = true,
            CloseBehavior = CloseBehavior.Exit,
            ShowTrayIcon = false,
            WarnAboutConflictingSoftware = false,
            FirstRunCompleted = true,
            LastPage = "lcd",
            Window = new WindowPlacement { Width = 1600, Height = 900, X = -20, Y = 40, Maximized = true },
            MonitoringIntervalMs = 2000,
            TemperatureUnit = TemperatureUnit.Fahrenheit,
            SimulatorEnabled = true,
            SimulatedLedStyle = LedStyle.PA120,
            SimulatedLcdEnabled = true,
            SimulatedLcdResolution = "480x480",
            ExperimentalLcdProtocols = true,
            ManualLedModels = { ["0416:8001"] = "PA120" },
            DeviceNicknames = { ["0416:8001"] = "Desk cube" },
            StudioResolution = "1280x480",
            ActiveProfileId = "custom-1",
            AutomationEnabled = true,
            AutomationRules =
            [
                new AutomationRule { Name = "Games", ProcessName = "game", ProfileId = "p-game", Start = new TimeOnly(1, 2), End = new TimeOnly(3, 4) },
                new AutomationRule { Name = "Away", Trigger = AutomationTrigger.UserIdle, IdleMinutes = 15, Action = AutomationAction.LightsOff, Enabled = false },
            ],
            VerboseLogging = true,
        };
        var led = new LedDeviceSettings
        {
            Enabled = false,
            Brightness = 40,
            Global = new ZoneLighting { Mode = LedEffectMode.Breathing, Color = new Rgb(1, 2, 3), Brightness = 70, Speed = 2.5, LinkedSource = LinkedSource.Gpu },
            PerZone = true,
            ShowMetrics = false,
            Unit = TemperatureUnit.Fahrenheit,
            EnabledPages = ["cpu-temp", "gpu-load"],
            PageSeconds = 7,
            SkipUnavailablePages = false,
            Clock24h = false,
            WeekStartsSunday = true,
            MemoryRatio = 4,
            SubMode = 1,
            ManualModelCode = "LC1",
        };
        led.Zones["digits"] = new ZoneLighting { Mode = LedEffectMode.TemperatureLinked, Color = new Rgb(200, 100, 0) };
        s.Led["0416:8001"] = led;
        s.Lcd["SIM-LCD"] = new LcdDeviceSettings
        {
            Enabled = false,
            Content = LcdContentKind.Media,
            ThemeId = "my-theme",
            MediaPath = @"C:\media\clip.mp4",
            TrimStartSeconds = 1.5,
            TrimEndSeconds = 9.25,
            Loop = false,
            Display = new DisplayOptions { Rotation = 270, Fit = FitMode.Fit, Background = new Rgb(9, 8, 7), Zoom = 1.5, OffsetX = -0.5, OffsetY = 0.25, Brightness = 60, FrameRate = 30 },
        };
        s.Fans.Enabled = true;
        s.Fans.EmergencyTemperature = 95;
        var channel = s.Fans.For("/lpc/nct6798d/control/0");
        channel.Controlled = true;
        channel.VerifiedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(1));
        channel.MinimumPercent = 35;
        channel.Curve = new FanCurve { Name = "Mine", Source = MetricId.GpuTemperature, Hysteresis = 5, RampPercentPerSecond = 20, Points = [new(40, 30), new(80, 100)] };
        return s;
    }

    [Fact]
    public void JsonRoundTrip_PreservesEverySetting()
    {
        var json = JsonSerializer.Serialize(Populated(), Options);
        var back = JsonSerializer.Deserialize<AppSettings>(json, Options)!;
        Assert.Equal(json, JsonSerializer.Serialize(back, Options));

        // Spot checks on the trickier types.
        Assert.Equal(new TimeOnly(1, 2), back.AutomationRules[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(1)), back.Fans.Channels[0].VerifiedAt);
        Assert.Equal(new Rgb(200, 100, 0), back.Led["0416:8001"].Zones["digits"].Color);
        Assert.Equal(9.25, back.Lcd["SIM-LCD"].TrimEndSeconds);
        Assert.Equal(LedStyle.PA120, back.SimulatedLedStyle);
        // Enums are written by name, properties in camelCase.
        Assert.Contains("\"closeBehavior\": \"Exit\"", json);
        Assert.Contains("\"temperatureUnit\": \"Fahrenheit\"", json);
    }

    [Fact]
    public void OldOrForeignFiles_LoadWithDefaults()
    {
        var back = JsonSerializer.Deserialize<AppSettings>("""
            {
              // comments and trailing commas are tolerated
              "schemaVersion": 1,
              "monitoringIntervalMs": 1500,
              "someFutureSetting": { "nested": [1, 2, 3] },
              "led": { "k": { "brightness": 55 } },
            }
            """, Options)!;
        Assert.Equal(1500, back.MonitoringIntervalMs);
        Assert.Equal(55, back.Led["k"].Brightness);
        Assert.Equal(LedEffectMode.Rainbow, back.Led["k"].Global.Mode);
        Assert.Equal(CloseBehavior.MinimizeToTray, back.CloseBehavior);
        Assert.NotNull(back.Fans);
        Assert.Empty(back.AutomationRules);
        Assert.Equal(BuiltInProfiles.BalancedId, back.ActiveProfileId);
    }

    [Fact]
    public void Normalize_ClampsOutOfRangeValues()
    {
        var s = new AppSettings { MonitoringIntervalMs = 1 };
        s.Fans.EmergencyTemperature = 200;
        s.Fans.For("a").MinimumPercent = -5;
        s.Fans.For("b").MinimumPercent = 150;
        s.Led["led"] = new LedDeviceSettings
        {
            Brightness = 300,
            Global = new ZoneLighting { Brightness = -1, Speed = double.NaN },
            PageSeconds = 0,
            MemoryRatio = 3,
        };
        s.Led["led"].Zones["z"] = new ZoneLighting { Speed = 100 };
        s.Lcd["lcd"] = new LcdDeviceSettings { Display = new DisplayOptions { Rotation = -90, Zoom = double.NaN, OffsetX = 5, OffsetY = -5, Brightness = 0, FrameRate = 1000 } };

        s.Normalize();

        Assert.Equal(250, s.MonitoringIntervalMs);
        Assert.Equal(105, s.Fans.EmergencyTemperature);
        Assert.Equal(0, s.Fans.For("a").MinimumPercent);
        Assert.Equal(100, s.Fans.For("b").MinimumPercent);
        var led = s.Led["led"];
        Assert.Equal(100, led.Brightness);
        Assert.Equal(0, led.Global.Brightness);
        Assert.Equal(1, led.Global.Speed);
        Assert.Equal(4, led.Zones["z"].Speed);
        Assert.Equal(1, led.PageSeconds);
        Assert.Equal(2, led.MemoryRatio);
        var d = s.Lcd["lcd"].Display;
        Assert.Equal(270, d.Rotation);
        Assert.Equal(1, d.Zoom);
        Assert.Equal((1, -1), (d.OffsetX, d.OffsetY));
        Assert.Equal(5, d.Brightness);
        Assert.Equal(60, d.FrameRate);

        s.MonitoringIntervalMs = 60_000;
        s.Fans.EmergencyTemperature = 10;
        s.Normalize();
        Assert.Equal(10_000, s.MonitoringIntervalMs);
        Assert.Equal(60, s.Fans.EmergencyTemperature);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(45, 0)]
    [InlineData(90, 90)]
    [InlineData(135, 90)]
    [InlineData(360, 0)]
    [InlineData(450, 90)]
    [InlineData(-90, 270)]
    [InlineData(-180, 180)]
    public void Normalize_SnapsRotationToQuarterTurns(int rotation, int expected)
    {
        var d = new DisplayOptions { Rotation = rotation };
        d.Normalize();
        Assert.Equal(expected, d.Rotation);
    }

    [Fact]
    public void Normalize_RestoresMissingSections()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{ "fans": null, "automationRules": null, "window": null, "led": { "k": { "global": null, "zones": null, "enabledPages": null } } }""", Options)!;
        s.Normalize();
        Assert.NotNull(s.Fans);
        Assert.NotNull(s.AutomationRules);
        Assert.NotNull(s.Window);
        Assert.NotNull(s.Led["k"].Global);
        Assert.NotNull(s.Led["k"].Zones);
        Assert.NotNull(s.Led["k"].EnabledPages);
    }

    [Fact]
    public void LedFor_And_LcdFor_CreateOnceAndNormalize()
    {
        var s = new AppSettings();
        var led = s.LedFor("dev");
        Assert.Same(led, s.LedFor("dev"));
        Assert.Same(led, s.Led["dev"]);
        led.Brightness = 500;
        Assert.Equal(100, s.LedFor("dev").Brightness);

        var lcd = s.LcdFor("panel");
        Assert.Same(lcd, s.Lcd["panel"]);
        lcd.Display.FrameRate = 0;
        Assert.Equal(1, s.LcdFor("panel").Display.FrameRate);
        Assert.Equal("builtin-dashboard", lcd.ThemeId);
    }

    [Fact]
    public void Clones_AreIndependent()
    {
        var led = Populated().Led["0416:8001"];
        var copy = led.Clone();
        copy.Global.Brightness = 1;
        copy.Zones["digits"].Brightness = 1;
        copy.EnabledPages.Add("x");
        Assert.Equal(70, led.Global.Brightness);
        Assert.Equal(100, led.Zones["digits"].Brightness);
        Assert.DoesNotContain("x", led.EnabledPages);

        var lcd = Populated().Lcd["SIM-LCD"];
        var lcdCopy = lcd.Clone();
        lcdCopy.Display.Rotation = 0;
        Assert.Equal(270, lcd.Display.Rotation);
    }

    [Theory]
    [InlineData("320x320", 320, 320)]
    [InlineData("480X480", 480, 480)]
    [InlineData("1280x480", 1280, 480)]
    [InlineData("4096x4096", 4096, 4096)]
    [InlineData("0x320", 1, 2)]
    [InlineData("4097x320", 1, 2)]
    [InlineData("-320x320", 1, 2)]
    [InlineData("320", 1, 2)]
    [InlineData("320x320x2", 1, 2)]
    [InlineData("axb", 1, 2)]
    [InlineData("", 1, 2)]
    [InlineData(null, 1, 2)]
    public void ParseResolution(string? text, int w, int h) => Assert.Equal((w, h), AppSettings.ParseResolution(text, (1, 2)));
}

public class JsonFileStoreTests : IDisposable
{
    public enum Mood { Calm, Busy }

    public sealed class Sample
    {
        public string Name { get; set; } = "default";
        public int Count { get; set; }
        public Mood Mood { get; set; }
    }

    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private JsonFileStore<Sample> Store(CapturingLogger? log = null) => new(_tmp.Combine("nested", "dir", "sample.json"), log);

    private string[] Files() => Directory.Exists(_tmp.Combine("nested", "dir"))
        ? Directory.GetFiles(_tmp.Combine("nested", "dir")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray()
        : [];

    [Fact]
    public void Load_MissingFile_ReturnsDefaults_WithoutCreatingFiles()
    {
        var value = Store().Load();
        Assert.Equal("default", value.Name);
        Assert.Empty(Files());
    }

    [Fact]
    public void Save_CreatesDirectory_AndWritesCamelCaseWithEnumNames()
    {
        var store = Store();
        store.Save(new Sample { Name = "one", Count = 1, Mood = Mood.Busy });
        Assert.Equal(["sample.json"], Files());
        var json = File.ReadAllText(store.FilePath);
        Assert.Contains("\"name\": \"one\"", json);
        Assert.Contains("\"mood\": \"Busy\"", json);
        Assert.Equal("one", Store().Load().Name);
    }

    [Fact]
    public void SecondSave_KeepsThePreviousVersionAsBackup_AndLeavesNoTempFile()
    {
        var store = Store();
        store.Save(new Sample { Name = "one" });
        store.Save(new Sample { Name = "two" });
        Assert.Equal(["sample.json", "sample.json.bak"], Files());
        Assert.Contains("\"one\"", File.ReadAllText(store.BackupPath));
        Assert.Equal("two", store.Load().Name);
    }

    [Fact]
    public void CorruptFile_IsQuarantined_AndTheBackupIsUsed()
    {
        var log = new CapturingLogger();
        var store = Store(log);
        store.Save(new Sample { Name = "one" });
        store.Save(new Sample { Name = "two" });
        File.WriteAllText(store.FilePath, "{ \"name\": \"tw");   // torn write

        Assert.Equal("one", store.Load().Name);
        var quarantined = Files().Single(f => f.StartsWith("sample.json.corrupt-", StringComparison.Ordinal));
        Assert.Equal("{ \"name\": \"tw", File.ReadAllText(_tmp.Combine("nested", "dir", quarantined)));
        Assert.Equal("{ \"name\": \"tw", File.ReadAllText(store.FilePath));   // the original is left for the user
        Assert.Contains(log.Entries, e => e.Message.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CorruptFile_WithoutBackup_FallsBackToDefaults()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "not json at all");
        Assert.Equal("default", store.Load().Name);
        Assert.Contains(Files(), f => f.StartsWith("sample.json.corrupt-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n")]
    [InlineData("null")]
    public void EmptyOrNullFile_UsesTheBackup(string content)
    {
        var store = Store();
        store.Save(new Sample { Name = "one" });
        store.Save(new Sample { Name = "two" });
        File.WriteAllText(store.FilePath, content);
        Assert.Equal("one", store.Load().Name);
    }

    [Fact]
    public void SaveAfterCorruption_ReplacesTheBadFile()
    {
        var store = Store();
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "garbage");
        var loaded = store.Load();
        loaded.Name = "fixed";
        store.Save(loaded);
        Assert.Equal("fixed", Store().Load().Name);
        Assert.Equal("garbage", File.ReadAllText(store.BackupPath));
    }
}

public class SettingsServiceTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private string SettingsPath => _tmp.Combine("settings.json");

    [Fact]
    public void Update_NormalizesNotifiesAndPersistsOnDispose()
    {
        var areas = new List<string>();
        using (var svc = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance))
        {
            svc.Changed += areas.Add;
            svc.Update("general", s => s.MonitoringIntervalMs = 5);
            svc.Update("led", s => s.LedFor("dev").Brightness = 42);
            Assert.Equal(250, svc.Read(s => s.MonitoringIntervalMs));
        }
        Assert.Equal(["general", "led"], areas);

        using var reloaded = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance);
        Assert.Equal(250, reloaded.Current.MonitoringIntervalMs);
        Assert.Equal(42, reloaded.Current.Led["dev"].Brightness);
    }

    [Fact]
    public void UnchangedSettings_AreNotWritten()
    {
        using (var svc = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance))
            svc.SaveNow();
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void Load_NormalizesAndResetsNewerSchemaVersion()
    {
        File.WriteAllText(SettingsPath, """{ "schemaVersion": 99, "monitoringIntervalMs": 99999, "lastPage": "fans" }""");
        using var svc = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance);
        Assert.Equal(AppSettings.CurrentSchemaVersion, svc.Current.SchemaVersion);
        Assert.Equal(10_000, svc.Current.MonitoringIntervalMs);
        Assert.Equal("fans", svc.Current.LastPage);
    }

    [Fact]
    public void CorruptSettings_FallBackToBackup()
    {
        using (var svc = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance))
        {
            svc.Update("general", s => s.LastPage = "first");
            svc.SaveNow();
            svc.Update("general", s => s.LastPage = "second");
            svc.SaveNow();
        }
        File.WriteAllText(SettingsPath, "{ torn");
        using var reloaded = new SettingsService(SettingsPath, NullLogger<SettingsService>.Instance);
        Assert.Equal("first", reloaded.Current.LastPage);
    }
}
