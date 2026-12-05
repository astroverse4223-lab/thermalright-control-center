using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TCC.App.Controls;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.DeviceDiscovery;
using TCC.Infrastructure;
using TCC.Protocols.Led;
using TCC.Runtime;

namespace TCC.App.Pages;

public sealed partial class DevicesPage : TccPage
{
    private string? _selectedKey;
    private string _listSignature = "";
    private string _detailSignature = "";

    public DevicesPage()
    {
        InitializeComponent();
    }

    protected override void OnTick()
    {
        var devices = App.Core.Devices.Devices;
        var signature = string.Join("|", devices.Select(d => $"{d.Key}:{d.Status}:{d.StatusText}"));
        if (signature != _listSignature)
        {
            _listSignature = signature;
            DeviceListView.Items.Clear();
            foreach (var d in devices) DeviceListView.Items.Add(ListItem(d));
            var index = devices.ToList().FindIndex(d => d.Key == _selectedKey);
            DeviceListView.SelectedIndex = index >= 0 ? index : devices.Count > 0 ? 0 : -1;
        }
        var selected = devices.FirstOrDefault(d => d.Key == _selectedKey);
        var detailSig = selected is null ? "none" : $"{selected.Key}:{selected.Status}:{selected.StatusText}:{(selected.Device as IQueueStatisticsSource)?.Statistics}";
        if (detailSig != _detailSignature)
        {
            _detailSignature = detailSig;
            BuildDetails(selected);
        }
    }

    private static FrameworkElement ListItem(ManagedDevice d)
    {
        var grid = new Grid { Padding = new Thickness(4, 8, 4, 8), ColumnSpacing = 10, Tag = d.Key };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon { Glyph = d.Family == DeviceFamily.HidLed ? "" : "", FontSize = 22, Foreground = new SolidColorBrush(StatusColor(d.Status)) });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = d.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = $"{d.Discovery?.UsbId.ToString() ?? "simulated"} · {d.StatusText}", Style = (Style)Application.Current.Resources["CaptionStyle"], MaxLines = 2 });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private static Windows.UI.Color StatusColor(ManagedDeviceStatus s) => s switch
    {
        ManagedDeviceStatus.Connected => Ui.Success,
        ManagedDeviceStatus.Error => Ui.Danger,
        ManagedDeviceStatus.Unsupported => Ui.Muted,
        _ => Ui.Warning,
    };

    private void DeviceListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceListView.SelectedItem is FrameworkElement { Tag: string key } && key != _selectedKey)
        {
            _selectedKey = key;
            _detailSignature = "";
            OnTick();
        }
    }

    private void BuildDetails(ManagedDevice? d)
    {
        Details.Children.Clear();
        if (d is null)
        {
            Details.Children.Add(new TextBlock { Text = "No Thermalright devices detected.", FontSize = 16 });
            Details.Children.Add(Caption("Connect the device's USB cable to a motherboard header or port. Devices appear automatically. " +
                                         "Enable the simulator in Settings to explore the application without hardware."));
            return;
        }

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new TextBlock { Text = d.DisplayName, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        header.Children.Add(Ui.Pill(d.Status.ToString(), new SolidColorBrush(StatusColor(d.Status)), StatusColor(d.Status).WithAlpha(40)));
        if (d.IsSimulated) header.Children.Add(Ui.Pill("SIMULATED", new SolidColorBrush(Ui.Warning), Ui.Warning.WithAlpha(40)));
        Details.Children.Add(header);
        Details.Children.Add(Caption(d.StatusText + (d.Error is { } err && !d.StatusText.Contains(err) ? $" — {err}" : "")));

        // Support / verification
        var led = d.Device as HidLedDevice;
        var modelCode = led?.Model?.ModelCode ?? d.Led?.Layout?.ModelCode;
        if (modelCode is not null && KnownDevices.HardwareVerifiedLedModels.TryGetValue(modelCode, out var verifiedNote) && !d.IsSimulated)
            Details.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Success, Title = "Hardware-verified model", Message = verifiedNote });
        else if (d.Discovery?.Catalog is { } cat)
            Details.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false,
                Severity = cat.Support == SupportLevel.NotImplemented ? InfoBarSeverity.Warning : InfoBarSeverity.Informational,
                Title = cat.Support switch
                {
                    SupportLevel.HardwareVerified => "Hardware-verified",
                    SupportLevel.ImplementedUnverified => "Implemented from protocol documentation — not yet verified on this exact model",
                    _ => "Recognized, but not supported yet",
                },
                Message = cat.Notes,
            });

        // Properties
        var rows = new List<(string, string?)>();
        if (d.Discovery is { } disc)
        {
            rows.Add(("USB ID", disc.UsbId.ToString()));
            rows.Add(("Family", disc.Family.ToString()));
            rows.Add(("Detection confidence", $"{disc.Confidence} — {disc.ConfidenceReason}"));
            rows.Add(("Driver", $"{(string.IsNullOrEmpty(disc.DriverService) ? "none" : disc.DriverService)} — {disc.DriverNote}"));
            rows.Add(("Product string", disc.Descriptors?.Product ?? disc.HidCollections.FirstOrDefault()?.Product));
            rows.Add(("Manufacturer string", disc.Descriptors?.Manufacturer ?? disc.HidCollections.FirstOrDefault()?.Manufacturer));
            rows.Add(("USB version", disc.Descriptors?.UsbVersionText));
            rows.Add(("Location", disc.Location));
            if (disc.ControlCollection?.Capabilities is { } cc)
                rows.Add(("Control interface", $"HID usage page 0x{cc.UsagePage:X4}, in/out {cc.InputReportLength}/{cc.OutputReportLength} bytes"));
            foreach (var w in disc.Warnings) rows.Add(("Warning", w));
        }
        if (d.Led?.Layout is { } layout)
        {
            rows.Add(("Model", $"{layout.DisplayName} ({layout.ModelCode})"));
            rows.Add(("LEDs / zones", $"{layout.LedCount} / {layout.ZoneCount}"));
            rows.Add(("Identified by", layout.FromCache ? "cached handshake result (the device answers once per power cycle)" : "identification handshake"));
            rows.Add(("PM / SUB bytes", $"0x{layout.PmByte:X2} / 0x{layout.SubByte:X2}"));
        }
        if (led?.LastHandshake is { } hs) rows.Add(("Handshake header", Convert.ToHexString(hs.Header)));
        if (d.Device is IQueueStatisticsSource q && q.Statistics is var st)
            rows.Add(("Command queue", $"{st.FramesSent:N0} frames sent · {st.FramesDropped:N0} superseded · {st.CommandsRun:N0} commands · {st.Errors:N0} errors"));
        if (d.Lcd is { } lcd) rows.Add(("Panel", $"{lcd.Width} × {lcd.Height}"));
        Details.Children.Add(PropertyTable(rows));

        // Actions
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var reconnect = new Button { Content = "Reconnect" };
        reconnect.Click += async (_, _) => await App.Core.Devices.ReconnectAsync(d.Key);
        actions.Children.Add(reconnect);
        if (d.Led is not null && d.Status == ManagedDeviceStatus.Connected)
        {
            var identify = new Button { Content = "Identify (flash white)" };
            identify.Click += (_, _) => App.Core.Led.Identify(d.Key);
            actions.Children.Add(identify);
            var test = new Button { Content = "Color test" };
            test.Click += async (_, _) => await ColorTestAsync(d.Key);
            actions.Children.Add(test);
        }
        Details.Children.Add(actions);

        // Manual model (only meaningful for LED controllers)
        if (d.Family == DeviceFamily.HidLed && !d.IsSimulated)
            Details.Children.Add(ManualModelPanel(d));
    }

    private static async Task ColorTestAsync(string key)
    {
        var session = App.Core.Led.Sessions.FirstOrDefault(s => s.Key == key);
        if (session is null) return;
        foreach (var c in new[] { new Rgb(255, 0, 0), new Rgb(0, 255, 0), new Rgb(0, 0, 255), Rgb.White })
        {
            session.Controller.ShowOverride(c, TimeSpan.FromSeconds(1.2));
            await Task.Delay(1200);
        }
    }

    private FrameworkElement ManualModelPanel(ManagedDevice d)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Model override", Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
        panel.Children.Add(Caption("Only needed if identification fails (for example, after the handshake was consumed by other software and no cached result exists). " +
                                   "Choosing the wrong model only affects which LEDs light up; colors are never written outside the documented data packet."));
        var combo = new ComboBox { MinWidth = 320, PlaceholderText = "Automatic (recommended)" };
        combo.Items.Add(new ComboBoxItem { Content = "Automatic (recommended)", Tag = "" });
        foreach (var m in LedModelRegistry.AllModels.DistinctBy(m => m.ModelCode))
            combo.Items.Add(new ComboBoxItem { Content = $"{m.DisplayName} ({m.ModelCode})", Tag = m.ModelCode });
        var current = App.Core.Settings.Current.ManualLedModels.GetValueOrDefault(d.Key) ?? "";
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current);
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem { Tag: string code }) return;
            App.Core.Settings.Update("devices-manual", s =>
            {
                if (code.Length == 0) s.ManualLedModels.Remove(d.Key);
                else s.ManualLedModels[d.Key] = code;
            });
            await App.Core.Devices.ReconnectAsync(d.Key);
        };
        panel.Children.Add(combo);
        return panel;
    }

    private static TextBlock Caption(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["CaptionStyle"] };

    private static FrameworkElement PropertyTable(IEnumerable<(string Name, string? Value)> rows)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var r = 0;
        foreach (var (name, value) in rows.Where(x => !string.IsNullOrWhiteSpace(x.Value)))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = new TextBlock { Text = name, Foreground = Ui.MutedBrush };
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(n, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(n);
            grid.Children.Add(v);
            r++;
        }
        return grid;
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await App.Core.Devices.RescanAsync(readDescriptors: true);

    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        var path = await Ui.PickSaveFileAsync($"tcc-hardware-report-{DateTime.Now:yyyyMMdd-HHmmss}", "Markdown report", ".md");
        if (path is null) return;
        var report = await Task.Run(() => DiagnosticsService.BuildHardwareReport());
        await File.WriteAllTextAsync(path, report.ToMarkdown());
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".json"), report.ToJson());
        await Ui.ShowMessageAsync(XamlRoot, "Report saved", $"{path}\n{Path.ChangeExtension(path, ".json")}");
    }
}
