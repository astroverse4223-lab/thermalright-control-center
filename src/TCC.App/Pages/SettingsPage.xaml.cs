using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TCC.App.Controls;
using TCC.Core;
using TCC.Infrastructure;
using TCC.Lighting.Segments;
using TCC.Profiles;
using TCC.Protocols.Led;

namespace TCC.App.Pages;

public sealed partial class SettingsPage : TccPage
{
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var style in Enum.GetValues<LedStyle>())
            SimStyleCombo.Items.Add(new ComboBoxItem { Content = LedModelRegistry.Styles[style].Description is { Length: > 0 } d ? $"{style} — {d}" : style.ToString(), Tag = style });
    }

    protected override void OnShown()
    {
        _loading = true;
        var s = App.Core.Settings.Current;
        Select(StartupCombo, StartupRegistration.Current.ToString());
        StartMinimizedToggle.IsOn = s.StartMinimized;
        TrayToggle.IsOn = s.ShowTrayIcon;
        Select(CloseCombo, s.CloseBehavior.ToString());
        ConflictToggle.IsOn = s.WarnAboutConflictingSoftware;
        Select(IntervalCombo, s.MonitoringIntervalMs.ToString());
        UnitToggle.IsOn = s.TemperatureUnit == TemperatureUnit.Fahrenheit;
        ExperimentalLcdToggle.IsOn = s.ExperimentalLcdProtocols;
        SimulatorToggle.IsOn = s.SimulatorEnabled;
        SimStyleCombo.SelectedItem = SimStyleCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (LedStyle)i.Tag == s.SimulatedLedStyle);
        SimLcdToggle.IsOn = s.SimulatedLcdEnabled;
        Select(SimLcdResCombo, s.SimulatedLcdResolution);
        VerboseToggle.IsOn = s.VerboseLogging;
        SimulatorOptions.Visibility = s.SimulatorEnabled ? Visibility.Visible : Visibility.Collapsed;

        var paths = App.Core.Paths;
        DataText.Text = $"Settings: {paths.Roaming}\nLogs and caches: {paths.Local}\nMode: {(paths.IsPortable ? "portable (data next to the executable)" : "installed")}. " +
                        "Settings are kept outside the program folder, so updates and reinstalls preserve them.";
        ElevateButton.Visibility = Elevation.IsElevated ? Visibility.Collapsed : Visibility.Visible;
        InstallDriverButton.Visibility = Elevation.IsPawnIoInstalled ? Visibility.Collapsed : Visibility.Visible;
        ElevationText.Text = $"{(Elevation.IsElevated ? "Running with administrator rights" : "Running with standard rights")} · " +
                             $"PawnIO driver {(Elevation.IsPawnIoInstalled ? "installed" : "not installed")}. CPU temperature and fan control need both.";
        AboutText.Text = $"{ProductInfo.ProductName} {ProductInfo.Version}\n" +
                         "An independent, open-source control application for Thermalright coolers and displays. Not affiliated with or endorsed by Thermalright.\n" +
                         "Device protocols are based on the reverse-engineering work of the thermalright-trcc-linux project (GPL-3.0). " +
                         "Sensors via LibreHardwareMonitor (MPL-2.0). Rendering via SkiaSharp (MIT).";
        UpdateStartupNote();
        _loading = false;
    }

    private static void Select(ComboBox combo, string tag) =>
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? combo.Items.FirstOrDefault();

    private static string SelectedTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void UpdateStartupNote()
    {
        StartupNote.Text = SelectedTag(StartupCombo) switch
        {
            "Elevated" => "Creates a scheduled task that starts the application with administrator rights at sign-in, without a UAC prompt each time. Creating or removing it requires administrator rights once.",
            "Normal" => "Adds an entry under your user account's Run key.",
            _ => "",
        };
        StartupNote.Visibility = StartupNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void StartupCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdateStartupNote();
        var mode = Enum.Parse<StartupMode>(SelectedTag(StartupCombo));
        try
        {
            StartupRegistration.Apply(mode);
        }
        catch (Exception ex)
        {
            await Ui.ShowMessageAsync(XamlRoot, "Could not change startup", ex.Message);
            _loading = true;
            Select(StartupCombo, StartupRegistration.Current.ToString());
            _loading = false;
        }
    }

    private void General_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Core.Settings.Update("general", s =>
        {
            s.StartMinimized = StartMinimizedToggle.IsOn;
            s.ShowTrayIcon = TrayToggle.IsOn;
            s.CloseBehavior = Enum.Parse<CloseBehavior>(SelectedTag(CloseCombo) is { Length: > 0 } t ? t : nameof(CloseBehavior.MinimizeToTray));
            s.WarnAboutConflictingSoftware = ConflictToggle.IsOn;
        });
    }

    private void General_Changed(object sender, SelectionChangedEventArgs e) => General_Changed(sender, (RoutedEventArgs)e);

    private void Monitoring_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Core.Settings.Update("monitoring", s =>
        {
            if (int.TryParse(SelectedTag(IntervalCombo), out var ms)) s.MonitoringIntervalMs = ms;
            s.TemperatureUnit = UnitToggle.IsOn ? TemperatureUnit.Fahrenheit : TemperatureUnit.Celsius;
        });
    }

    private void Monitoring_Changed(object sender, SelectionChangedEventArgs e) => Monitoring_Changed(sender, (RoutedEventArgs)e);

    private async void Devices_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, ExperimentalLcdToggle) && ExperimentalLcdToggle.IsOn &&
            !await Ui.ConfirmAsync(XamlRoot, "Enable experimental LCD support?",
                "LCD panels will receive their documented identification and frame commands. These protocols have not been verified on real hardware yet. " +
                "If a panel misbehaves, turn this off and unplug/replug it.", "Enable"))
        {
            _loading = true;
            ExperimentalLcdToggle.IsOn = false;
            _loading = false;
            return;
        }
        SimulatorOptions.Visibility = SimulatorToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        App.Core.Settings.Update("devices", s =>
        {
            s.ExperimentalLcdProtocols = ExperimentalLcdToggle.IsOn;
            s.SimulatorEnabled = SimulatorToggle.IsOn;
            if (SimStyleCombo.SelectedItem is ComboBoxItem { Tag: LedStyle style }) s.SimulatedLedStyle = style;
            s.SimulatedLcdEnabled = SimLcdToggle.IsOn;
            if (SelectedTag(SimLcdResCombo) is { Length: > 0 } res) s.SimulatedLcdResolution = res;
        });
    }

    private void Devices_Changed(object sender, SelectionChangedEventArgs e) => Devices_Changed(sender, (RoutedEventArgs)e);

    private void Verbose_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        LoggingSetup.SetVerbose(VerboseToggle.IsOn);
        App.Core.Settings.Update("logging", s => s.VerboseLogging = VerboseToggle.IsOn);
    }

    private async void InstallDriver_Click(object sender, RoutedEventArgs e)
    {
        await PawnIoDialog.ShowAsync(XamlRoot);
        InstallDriverButton.Visibility = Elevation.IsPawnIoInstalled ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (await Ui.ConfirmAsync(XamlRoot, "Restart with full sensor access?", "Windows will show a UAC prompt.", "Restart"))
            await App.Current.RestartElevatedAsync();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Paths.Roaming);
    private void OpenLogs_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Paths.LogsDirectory);

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync(XamlRoot, "Reset all settings?",
                "Lighting, LCD, fan, automation and window settings return to defaults. Themes and profiles you created are kept. A backup of the current settings file is kept as settings.json.bak.", "Reset"))
            return;
        App.Core.Settings.Update("reset", s =>
        {
            var fresh = new AppSettings { FirstRunCompleted = true };
            foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite)) p.SetValue(s, p.GetValue(fresh));
        });
        App.Core.Settings.SaveNow();
        App.Core.Led.ReloadAll();
        App.Core.Lcd.ReloadAll();
        App.Core.Fans?.ReloadSettings();
        await App.Core.Devices.ApplyOptionsAsync(App.Core.BuildDeviceOptions());
        OnShown();
    }

    private void Project_Click(object sender, RoutedEventArgs e) => Ui.OpenUrl(ProductInfo.ProjectUrl);

    private async void License_Click(object sender, RoutedEventArgs e) => await ShowDocAsync("LICENSE", "License");
    private async void Notices_Click(object sender, RoutedEventArgs e) => await ShowDocAsync("THIRD-PARTY-NOTICES.md", "Third-party notices");

    private async Task ShowDocAsync(string file, string title)
    {
        var path = Path.Combine(AppContext.BaseDirectory, file);
        var text = File.Exists(path) ? await File.ReadAllTextAsync(path) : $"{file} is included in the installation folder and the source repository.";
        await Ui.ShowMessageAsync(XamlRoot, title, text.Length > 20000 ? text[..20000] + "\n…" : text);
    }
}
