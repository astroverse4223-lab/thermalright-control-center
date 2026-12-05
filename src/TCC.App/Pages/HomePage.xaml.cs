using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TCC.App.Controls;
using TCC.Core.Sensors;
using TCC.DeviceDiscovery;
using TCC.Display;
using TCC.Infrastructure;
using TCC.Lighting;
using TCC.Runtime;

namespace TCC.App.Pages;

public sealed partial class HomePage : TccPage
{
    private LedDeviceSession? _ledSession;
    private LcdDeviceSession? _lcdSession;
    private WriteableBitmap? _lcdBitmap;
    private bool _updatingProfiles;
    private string _noticeKey = "";

    public HomePage()
    {
        InitializeComponent();
        CpuSpark.Stroke = Ui.Accent;
        GpuSpark.Stroke = Ui.Success;
    }

    private bool Fahrenheit => App.Core.Settings.Current.TemperatureUnit == Lighting.Segments.TemperatureUnit.Fahrenheit;

    protected override void OnShown()
    {
        App.Core.Led.FrameRendered += OnLedFrame;
        App.Core.Profiles.ActiveChanged += OnProfileChanged;
        LoadProfiles();
    }

    protected override void OnHidden()
    {
        App.Core.Led.FrameRendered -= OnLedFrame;
        App.Core.Profiles.ActiveChanged -= OnProfileChanged;
        if (_lcdSession is not null) _lcdSession.Controller.PreviewRendered -= OnLcdFrame;
        _lcdSession = null;
    }

    private void OnProfileChanged() => OnUi(LoadProfiles);

    private void LoadProfiles()
    {
        _updatingProfiles = true;
        var profiles = App.Core.Profiles.Store.List();
        ProfileCombo.ItemsSource = profiles.Select(p => p.Name).ToList();
        var active = App.Core.Settings.Current.ActiveProfileId;
        ProfileCombo.SelectedIndex = profiles.ToList().FindIndex(p => p.Id == active);
        var profile = profiles.FirstOrDefault(p => p.Id == active);
        var rule = App.Core.Profiles.ActiveRule;
        ProfileInfo.Text = (profile?.Description ?? "") + (rule is not null ? $"\nActivated by automation rule “{rule.Name}”." : "");
        LightsToggle.IsOn = !App.Core.Led.LightsOff;
        _updatingProfiles = false;
    }

    protected override void OnTick()
    {
        var snap = App.Core.Monitor.Current;
        var f = Fahrenheit;
        Subtitle.Text = snap.Timestamp == DateTimeOffset.MinValue
            ? "Starting hardware monitoring…"
            : $"Live overview · updated {snap.Timestamp:T}";

        CpuName.Text = snap.CpuName ?? "CPU";
        CpuTemp.Text = MetricCatalog.Format(MetricId.CpuTemperature, snap.Get(MetricId.CpuTemperature), true, f);
        CpuLoad.Text = MetricCatalog.Format(MetricId.CpuLoad, snap.Get(MetricId.CpuLoad));
        CpuClock.Text = snap.Get(MetricId.CpuClock) is { } clk ? $"{clk / 1000:0.00} GHz" : "--";
        GpuName.Text = snap.GpuName ?? "GPU";
        GpuTemp.Text = MetricCatalog.Format(MetricId.GpuTemperature, snap.Get(MetricId.GpuTemperature), true, f);
        GpuLoad.Text = MetricCatalog.Format(MetricId.GpuLoad, snap.Get(MetricId.GpuLoad));
        GpuPower.Text = MetricCatalog.Format(MetricId.GpuPower, snap.Get(MetricId.GpuPower));
        CpuSpark.SetValues(App.Core.Monitor.History.Get(MetricId.CpuLoad, 120), 0, 100);
        GpuSpark.SetValues(App.Core.Monitor.History.Get(MetricId.GpuLoad, 120), 0, 100);
        RamText.Text = snap.Get(MetricId.RamUsed) is { } used && snap.RamTotalMb is { } total
            ? $"{used / 1024:0.0} / {total / 1024:0.0} GB ({snap.Get(MetricId.RamLoad):0} %)"
            : "--";

        UpdateDevices();
        UpdatePreviews();
        UpdateNotices(snap);
    }

    private void UpdateDevices()
    {
        DeviceList.Children.Clear();
        var devices = App.Core.Devices.Devices;
        if (devices.Count == 0)
        {
            DeviceList.Children.Add(new TextBlock { Text = "No Thermalright devices detected.", Style = (Style)Application.Current.Resources["CaptionStyle"] });
            return;
        }
        foreach (var d in devices)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var color = d.Status switch
            {
                ManagedDeviceStatus.Connected => Ui.Success,
                ManagedDeviceStatus.Error => Ui.Danger,
                ManagedDeviceStatus.Unsupported => Ui.Muted,
                _ => Ui.Warning,
            };
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = d.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = d.StatusText, Style = (Style)Application.Current.Resources["CaptionStyle"] });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            DeviceList.Children.Add(row);
        }
    }

    private void UpdatePreviews()
    {
        var led = App.Core.Led.Sessions.FirstOrDefault();
        if (!ReferenceEquals(led, _ledSession))
        {
            _ledSession = led;
            LedPreview.SetLayout(led?.Layout);
        }
        // Name the reading on the digits: the display rotates through several, and a bare "33" is easily misread.
        var reading = led?.Controller.LastFrame?.PageName;
        LedCaption.Text = led is null
            ? "No LED device connected."
            : $"{led.Name} · {(led.IsConnected ? "live" : "device offline — preview only")}"
              + (string.IsNullOrEmpty(reading) ? "" : $" · showing {reading}");

        var lcd = App.Core.Lcd.Sessions.FirstOrDefault();
        if (!ReferenceEquals(lcd, _lcdSession))
        {
            if (_lcdSession is not null) _lcdSession.Controller.PreviewRendered -= OnLcdFrame;
            _lcdSession = lcd;
            if (lcd is not null) lcd.Controller.PreviewRendered += OnLcdFrame;
            else LcdPreview.Source = null;
        }
        LcdFrame.Visibility = lcd is null ? Visibility.Collapsed : Visibility.Visible;
        LcdCaption.Text = lcd is null
            ? "No LCD panel connected. Design themes in LCD Studio; they will be sent when a panel is connected."
            : $"{lcd.Name} · {lcd.Controller.NativeWidth}×{lcd.Controller.NativeHeight} · {lcd.ContentDescription}";
    }

    private void OnLedFrame(string key, LedFrame frame)
    {
        if (_ledSession?.Key != key) return;
        OnUiPreview(() => LedPreview.Update(frame));
    }

    private void OnLcdFrame(PreviewFrame frame) => OnUiPreview(() =>
    {
        _lcdBitmap = Ui.UpdateBitmap(_lcdBitmap, frame.Bgra, frame.Width, frame.Height);
        if (!ReferenceEquals(LcdPreview.Source, _lcdBitmap)) LcdPreview.Source = _lcdBitmap;
    });

    private void UpdateNotices(HardwareSnapshot snap)
    {
        var notices = new List<(InfoBarSeverity, string, string, string?)>();
        if (App.SessionCrashReport is { } crash)
            notices.Add((InfoBarSeverity.Error, "An error was recovered", $"Details were saved to {Path.GetFileName(crash)}. Create a diagnostic bundle in Diagnostics to report it.", "diagnostics"));
        else if (App.Core.PreviousSessionCrashed)
            notices.Add((InfoBarSeverity.Warning, "The previous session did not close normally", "Settings were preserved. If something misbehaves, create a diagnostic bundle in Diagnostics.", "diagnostics"));
        if (App.Core.Devices.ConflictingSoftware.Count > 0)
            notices.Add((InfoBarSeverity.Warning, "Thermalright software is running",
                $"{string.Join(", ", App.Core.Devices.ConflictingSoftware)} can fight over the device. Close it for reliable operation (its installation is not modified).", null));
        if (App.Core.Fans?.Controller.PreviousSessionNotRestored == true)
            notices.Add((InfoBarSeverity.Warning, "Fan control was interrupted", "The last session ended while controlling fans. Restart Windows to guarantee BIOS fan defaults.", "fans"));
        if (!snap.Has(MetricId.CpuTemperature) && snap.Timestamp != DateTimeOffset.MinValue)
            notices.Add((InfoBarSeverity.Informational, "CPU temperature unavailable",
                Elevation.IsElevated
                    ? "No CPU temperature sensor is accessible. Installing the PawnIO driver enables it on most systems."
                    : "Windows only exposes CPU temperature to administrator-level sensor drivers. Enable full sensor access in Hardware Monitor.", "monitor"));
        if (App.Core.Devices.Devices.Any(d => d.IsSimulated))
            notices.Add((InfoBarSeverity.Informational, "Simulator enabled", "Simulated devices are shown alongside real hardware and are labelled “(simulated)”.", "settings"));

        var key = string.Join("|", notices.Select(n => n.Item2 + n.Item3));
        if (key == _noticeKey) return;
        _noticeKey = key;
        Notices.Children.Clear();
        foreach (var (severity, title, message, target) in notices)
        {
            var bar = new InfoBar { Severity = severity, Title = title, Message = message, IsOpen = true, IsClosable = true };
            if (target is not null)
            {
                var button = new Button { Content = "Open" };
                button.Click += (_, _) => App.Current.NavigateTo(target);
                bar.ActionButton = button;
            }
            Notices.Children.Add(bar);
        }
    }

    private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingProfiles || ProfileCombo.SelectedIndex < 0) return;
        var profile = App.Core.Profiles.Store.List()[ProfileCombo.SelectedIndex];
        App.Core.Profiles.Activate(profile.Id);
    }

    private void LightsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingProfiles) return;
        App.Core.Led.SetLightsOff(!LightsToggle.IsOn);
        App.Core.Lcd.SetOff(!LightsToggle.IsOn);
    }

    private void ManageDevices_Click(object sender, RoutedEventArgs e) => App.Current.NavigateTo("devices");
    private void EditLighting_Click(object sender, RoutedEventArgs e) => App.Current.NavigateTo("lighting");
    private void OpenStudio_Click(object sender, RoutedEventArgs e) => App.Current.NavigateTo("studio");
}
