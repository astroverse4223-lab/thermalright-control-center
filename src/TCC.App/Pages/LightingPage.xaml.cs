using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TCC.App.Controls;
using TCC.Core.Color;
using TCC.Core.Devices;
using TCC.Lighting;
using TCC.Lighting.Segments;
using TCC.Runtime;

namespace TCC.App.Pages;

public sealed partial class LightingPage : TccPage
{
    private LedDeviceSession? _session;
    private LedDeviceSettings _settings = new();
    private string _zoneId = "";
    private string _sessionsSig = "";
    private bool _loading;
    private CheckBox? _textPageCheck;

    public LightingPage()
    {
        InitializeComponent();
    }

    protected override void OnShown()
    {
        App.Core.Led.FrameRendered += OnFrame;
        App.Core.Profiles.ActiveChanged += OnProfileChanged;
        RefreshDevices(force: true);
    }

    protected override void OnHidden()
    {
        App.Core.Led.FrameRendered -= OnFrame;
        App.Core.Profiles.ActiveChanged -= OnProfileChanged;
    }

    // A profile switch (from Home, the tray or automation) replaces the stored settings: show those, so an edit made
    // afterwards does not write back the values from before the switch.
    private void OnProfileChanged() => DispatcherQueue.TryEnqueue(() => { if (_session is not null) Load(_session); });

    protected override void OnTick()
    {
        RefreshDevices(force: false);
        if (_session is not null)
        {
            var last = _session.Controller.LastFrame;
            PageText.Text = string.IsNullOrEmpty(last?.PageName) ? "" : $"Showing: {last.PageName}";
            DeviceInfo.Text = DeviceDescription(_session);
        }
    }

    private void OnFrame(string key, LedFrame frame)
    {
        if (_session?.Key == key) OnUiPreview(() => Preview.Update(frame));
    }

    private void RefreshDevices(bool force)
    {
        var sessions = App.Core.Led.Sessions;
        var sig = string.Join("|", sessions.Select(s => s.Key + s.IsConnected));
        if (!force && sig == _sessionsSig) return;
        _sessionsSig = sig;
        _loading = true;
        DeviceCombo.Items.Clear();
        foreach (var s in sessions)
            DeviceCombo.Items.Add(new ComboBoxItem { Content = s.Name + (s.IsConnected ? "" : " (offline)"), Tag = s.Key });
        // Keep the chosen device; otherwise start with real hardware rather than the simulator.
        var keep = sessions.FirstOrDefault(s => s.Key == _session?.Key)
                   ?? sessions.FirstOrDefault(s => s is { IsSimulated: false, IsConnected: true })
                   ?? sessions.FirstOrDefault(s => !s.IsSimulated)
                   ?? sessions.FirstOrDefault();
        DeviceCombo.SelectedItem = DeviceCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == keep?.Key);
        _loading = false;
        EmptyState.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!ReferenceEquals(keep, _session) || force) Load(keep);
    }

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var key = (DeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        Load(App.Core.Led.Sessions.FirstOrDefault(s => s.Key == key));
    }

    private static string DeviceDescription(LedDeviceSession s)
    {
        var l = s.DeviceLayout;
        var model = l is null ? s.Layout.Style.ToString() : $"{l.DisplayName} · {l.LedCount} LEDs";
        return $"{model} · {(s.IsConnected ? "streaming" : "offline — preview only")}{(s.IsSimulated ? " · simulated" : "")}";
    }

    private void Load(LedDeviceSession? session)
    {
        _session = session;
        if (session is null) return;
        _settings = App.Core.Settings.Current.LedFor(session.Key).Clone();
        _zoneId = session.Layout.Zones.FirstOrDefault()?.Id ?? "";
        Preview.SetLayout(session.Layout);
        DeviceTitle.Text = session.Name;
        DeviceInfo.Text = DeviceDescription(session);
        var code = session.DeviceLayout?.ModelCode;
        VerifiedPill.Child = session.IsSimulated
            ? Ui.Pill("SIMULATED", new SolidColorBrush(Ui.Warning), Ui.Warning.WithAlpha(40))
            : code is not null && KnownDevices.HardwareVerifiedLedModels.ContainsKey(code)
                ? Ui.Pill("HARDWARE-VERIFIED", new SolidColorBrush(Ui.Success), Ui.Success.WithAlpha(40))
                : Ui.Pill("UNVERIFIED MODEL", new SolidColorBrush(Ui.Warning), Ui.Warning.WithAlpha(40));
        BuildSettings();
    }

    private void Save()
    {
        if (_session is null) return;
        _settings.Normalize();
        App.Core.Led.Apply(_session.Key, _settings);
    }

    private ZoneLighting CurrentZone()
    {
        if (!_settings.PerZone) return _settings.Global;
        if (!_settings.Zones.TryGetValue(_zoneId, out var z))
        {
            z = _settings.Global.Clone();
            _settings.Zones[_zoneId] = z;
        }
        return z;
    }

    private static TextBlock Header(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["SectionHeaderStyle"] };
    private static TextBlock Caption(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["CaptionStyle"] };

    private void BuildSettings()
    {
        var p = SettingsPanel;
        p.Children.Clear();
        if (_session is null) return;
        var layout = _session.Layout;

        // Master
        p.Children.Add(Header("Output"));
        var enabled = new ToggleSwitch { Header = "Lighting", IsOn = _settings.Enabled, OnContent = "On", OffContent = "Off (all LEDs dark)" };
        enabled.Toggled += (_, _) => { _settings.Enabled = enabled.IsOn; Save(); };
        p.Children.Add(enabled);
        p.Children.Add(SliderRow("Master brightness", _settings.Brightness, 0, 100, v => { _settings.Brightness = (int)v; Save(); }, "%"));

        // Zones
        if (layout.Zones.Count > 1)
        {
            var perZone = new ToggleSwitch { Header = "Zones", IsOn = _settings.PerZone, OnContent = "Individual effect per zone", OffContent = "All zones synchronized" };
            perZone.Toggled += (_, _) => { _settings.PerZone = perZone.IsOn; Save(); BuildSettings(); };
            p.Children.Add(perZone);
            if (_settings.PerZone)
            {
                var zones = new ComboBox { Header = "Zone", HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var z in layout.Zones) zones.Items.Add(new ComboBoxItem { Content = $"{z.Name} ({z.Leds.Count()} LEDs)", Tag = z.Id });
                zones.SelectedItem = zones.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _zoneId) ?? zones.Items[0];
                zones.SelectionChanged += (_, _) =>
                {
                    if (zones.SelectedItem is ComboBoxItem { Tag: string id }) { _zoneId = id; BuildSettings(); }
                };
                p.Children.Add(zones);
            }
        }

        // Effect
        var zone = CurrentZone();
        p.Children.Add(Header(_settings.PerZone ? $"Effect — {layout.Zones.FirstOrDefault(z => z.Id == _zoneId)?.Name}" : "Effect"));
        var modes = new ComboBox { Header = "Mode", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var m in Enum.GetValues<LedEffectMode>()) modes.Items.Add(new ComboBoxItem { Content = ModeLabel(m), Tag = m });
        modes.SelectedItem = modes.Items.OfType<ComboBoxItem>().First(i => (LedEffectMode)i.Tag == zone.Mode);
        modes.SelectionChanged += (_, _) =>
        {
            if (modes.SelectedItem is ComboBoxItem { Tag: LedEffectMode m }) { zone.Mode = m; Save(); BuildSettings(); }
        };
        p.Children.Add(modes);
        p.Children.Add(Caption(ModeDescription(zone.Mode)));

        if (zone.Mode is LedEffectMode.Static or LedEffectMode.Breathing)
        {
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var c in EffectEngine.Presets)
            {
                var b = new Button { Width = 30, Height = 30, Padding = new Thickness(0), Background = c.Brush(), CornerRadius = new CornerRadius(15) };
                b.Click += (_, _) => { zone.Color = c; Save(); BuildSettings(); };
                swatches.Children.Add(b);
            }
            p.Children.Add(swatches);
            p.Children.Add(PropertyEditor.ColorEditor("Color", zone.Color, false, v => { zone.Color = (Rgb)v!; Save(); }));
        }
        if (zone.Mode is not LedEffectMode.Off)
            p.Children.Add(SliderRow("Zone brightness", zone.Brightness, 0, 100, v => { zone.Brightness = (int)v; Save(); }, "%"));
        if (zone.Mode is LedEffectMode.Breathing or LedEffectMode.ColorCycle or LedEffectMode.Rainbow)
            p.Children.Add(SliderRow("Speed", zone.Speed, 0.25, 4, v => { zone.Speed = v; Save(); }, "×", 0.25));
        if (zone.Mode is LedEffectMode.TemperatureLinked or LedEffectMode.LoadLinked)
        {
            var src = new ComboBox { Header = "Follows", HorizontalAlignment = HorizontalAlignment.Stretch };
            src.Items.Add(new ComboBoxItem { Content = "CPU", Tag = LinkedSource.Cpu });
            src.Items.Add(new ComboBoxItem { Content = "GPU", Tag = LinkedSource.Gpu });
            src.SelectedIndex = zone.LinkedSource == LinkedSource.Cpu ? 0 : 1;
            src.SelectionChanged += (_, _) => { zone.LinkedSource = src.SelectedIndex == 0 ? LinkedSource.Cpu : LinkedSource.Gpu; Save(); };
            p.Children.Add(src);
            var snap = App.Core.Monitor.Current;
            var metric = zone.Mode == LedEffectMode.TemperatureLinked
                ? (zone.LinkedSource == LinkedSource.Cpu ? Core.Sensors.MetricId.CpuTemperature : Core.Sensors.MetricId.GpuTemperature)
                : (zone.LinkedSource == LinkedSource.Cpu ? Core.Sensors.MetricId.CpuLoad : Core.Sensors.MetricId.GpuLoad);
            if (!snap.Has(metric))
                p.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = "Sensor unavailable",
                    Message = $"{Core.Sensors.MetricCatalog.Get(metric).Name} is not readable on this system, so this effect shows its lowest color. Choose the GPU or enable full sensor access." });
        }

        // Segment display
        _textPageCheck = null;
        NextPageButton.IsEnabled = true;
        if (layout.HasDigits)
        {
            p.Children.Add(Header("Digital display"));
            var show = new ToggleSwitch { Header = "Show live readings on the digits", IsOn = _settings.ShowMetrics };
            show.Toggled += (_, _) => { _settings.ShowMetrics = show.IsOn; Save(); BuildSettings(); };
            p.Children.Add(show);
            if (_settings.ShowMetrics)
            {
                var unit = new ToggleSwitch { Header = "Temperature unit", IsOn = _settings.Unit == TemperatureUnit.Fahrenheit, OnContent = "°F", OffContent = "°C" };
                unit.Toggled += (_, _) => { _settings.Unit = unit.IsOn ? TemperatureUnit.Fahrenheit : TemperatureUnit.Celsius; Save(); };
                p.Children.Add(unit);
                AddCpuReading(p);
                p.Children.Add(SliderRow("Smooth readings", _settings.ReadingSmoothing, 0, 30, v => { _settings.ReadingSmoothing = v; Save(); }, " s", 1,
                    v => v < 0.5 ? "Off" : $"{v:0} s"));
                p.Children.Add(Caption("CPU temperature can spike 20 °C for a second whenever a program starts. With smoothing, the digits (and " +
                                       "temperature- or load-linked colors) follow the trend instead, a degree or two at a time. Higher is steadier " +
                                       "but slower to follow a real change; Off shows every reading as measured."));
                if (layout.Pages.Count > 1) AddPageChoice(p, layout);
                if (layout.TextCells > 0) AddScrollingText(p);
            }
        }
    }

    private void AddCpuReading(StackPanel p)
    {
        var snap = App.Core.Monitor.Current;
        var choices = new List<(CpuTemperatureReading Reading, string Label)>();
        if (snap.Has(Core.Sensors.MetricId.MotherboardCpuTemperature) || _settings.CpuTemperature == CpuTemperatureReading.Motherboard)
            choices.Add((CpuTemperatureReading.Motherboard, snap.Has(Core.Sensors.MetricId.MotherboardCpuTemperature)
                ? "Motherboard CPU sensor, steady (as TRCC shows)"
                : "Motherboard CPU sensor (not found: shows the package)"));
        choices.Add((CpuTemperatureReading.Package, "Hottest point (CPU package)"));
        if (snap.Has(Core.Sensors.MetricId.CpuCoreAverageTemperature) || _settings.CpuTemperature == CpuTemperatureReading.CoreAverage)
            choices.Add((CpuTemperatureReading.CoreAverage, "Average of the cores"));
        if (!snap.Has(Core.Sensors.MetricId.CpuTemperature) && choices.Count == 1) return; // no CPU temperature without full sensor access

        var cpu = new ComboBox { Header = "CPU temperature reading", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (reading, label) in choices) cpu.Items.Add(new ComboBoxItem { Content = label, Tag = reading });
        cpu.SelectedItem = cpu.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (CpuTemperatureReading)i.Tag == _settings.CpuTemperature) ?? cpu.Items[0];
        cpu.SelectionChanged += (_, _) =>
        {
            if (cpu.SelectedItem is not ComboBoxItem { Tag: CpuTemperatureReading r }) return;
            _settings.CpuTemperature = r;
            Save();
        };
        p.Children.Add(cpu);
        p.Children.Add(Caption("A CPU has several temperatures. The motherboard sensor sits at the CPU socket: it reads lower and barely moves, " +
                               "but follows a real change slowly. TRCC shows it when the board has one. The package is the hottest point " +
                               "inside the chip, what most monitoring tools call CPU temperature. The core average is in between."));
    }

    /// <summary>The page the digits stay on, or null while they rotate (also for a page id this layout does not have).</summary>
    private DisplayPage? FixedPage(SegmentLayout layout) =>
        _settings.FixedPage == "" ? null : layout.Pages.FirstOrDefault(x => x.Id == _settings.FixedPage);

    private void AddPageChoice(StackPanel p, SegmentLayout layout)
    {
        var input = SegmentInput.From(App.Core.Monitor.Current, _settings.Unit) with { ScrollText = _settings.ScrollText };
        string Unavailable(DisplayPage page) =>
            page.IsAvailable(input) ? "" : page.Id == DisplayPage.TextPageId ? " — type a message below" : " — sensor unavailable";

        var fixedPage = FixedPage(layout);
        var choice = new ComboBox { Header = "Digits show", HorizontalAlignment = HorizontalAlignment.Stretch };
        choice.Items.Add(new ComboBoxItem { Content = "Rotate through pages", Tag = "" });
        foreach (var page in layout.Pages)
            choice.Items.Add(new ComboBoxItem { Content = page.Name + Unavailable(page), Tag = page.Id });
        choice.SelectedItem = choice.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == (fixedPage?.Id ?? ""));
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            _settings.FixedPage = id;
            Save();
            BuildSettings();
        };
        p.Children.Add(choice);
        NextPageButton.IsEnabled = fixedPage is null;

        if (fixedPage is not null)
        {
            p.Children.Add(Caption(fixedPage.Id == DisplayPage.TextPageId
                ? "The digits stay on the scrolling text: the message runs again after each pass."
                : $"The digits stay on {fixedPage.Name}. Choose Rotate through pages to cycle through readings again."));
            return;
        }

        p.Children.Add(Caption("Pages in rotation"));
        foreach (var page in layout.Pages)
        {
            var cb = new CheckBox
            {
                Content = page.Name + Unavailable(page),
                IsChecked = _settings.EnabledPages.Count == 0 || _settings.EnabledPages.Contains(page.Id),
            };
            if (page.Id == DisplayPage.TextPageId) _textPageCheck = cb;
            cb.Click += (_, _) =>
            {
                var all = layout.Pages.Select(x => x.Id).ToList();
                var current = _settings.EnabledPages.Count == 0 ? all : _settings.EnabledPages.ToList();
                if (cb.IsChecked == true) { if (!current.Contains(page.Id)) current.Add(page.Id); }
                else current.Remove(page.Id);
                _settings.EnabledPages = current.Count == all.Count ? [] : current;
                Save();
            };
            p.Children.Add(cb);
        }
        p.Children.Add(SliderRow("Seconds per page", _settings.PageSeconds, 1, 30, v => { _settings.PageSeconds = v; Save(); }, " s", 1));
        var skip = new ToggleSwitch { Header = "Skip pages whose sensor is unavailable", IsOn = _settings.SkipUnavailablePages };
        skip.Toggled += (_, _) => { _settings.SkipUnavailablePages = skip.IsOn; Save(); };
        p.Children.Add(skip);
    }

    private void AddScrollingText(StackPanel p)
    {
        p.Children.Add(Header("Scrolling text"));
        var box = new TextBox
        {
            Header = "Message",
            PlaceholderText = "e.g. GAME ON",
            Text = _settings.ScrollText,
            MaxLength = SegmentText.MaxLength,
        };
        var note = Caption("");
        void Describe()
        {
            var text = _settings.ScrollText;
            var gaps = text.Where(c => !SegmentText.CanShow(c)).Distinct().ToArray();
            var fixedPage = FixedPage(_session!.Layout);
            var shown = fixedPage is null
                ? _settings.EnabledPages.Count == 0 || _settings.EnabledPages.Contains(DisplayPage.TextPageId)
                : fixedPage.Id == DisplayPage.TextPageId;
            var hint = fixedPage is not null && !shown
                ? " To show it, choose Scrolling text or Rotate through pages under Digits show."
                : shown ? "" : " Tick “Scrolling text” above to show it.";
            note.Text =
                (string.IsNullOrWhiteSpace(text)
                    ? "Type a message and it scrolls across the digits as one page of the rotation. To show only the text, choose Scrolling text under Digits show."
                    : $"One pass takes {SegmentText.Steps(text, _session.Layout.TextCells) / _settings.ScrollSpeed:0.#} s." + hint)
                + " Letters use seven-segment shapes, so K, M, V, W and X are approximations."
                + (gaps.Length == 0 ? "" : $" Shown as a gap: {string.Join(" ", gaps)}");
        }
        box.TextChanged += (_, _) =>
        {
            _settings.ScrollText = box.Text;
            Save();
            Describe();
            // Relabel in place: rebuilding the panel would take focus away from the box while typing.
            if (_textPageCheck is not null)
                _textPageCheck.Content = "Scrolling text" + (string.IsNullOrWhiteSpace(_settings.ScrollText) ? " — type a message below" : "");
        };
        p.Children.Add(box);
        p.Children.Add(SliderRow("Scroll speed", _settings.ScrollSpeed, 1, 8, v => { _settings.ScrollSpeed = v; Save(); Describe(); }, " chars/s", 0.5));
        Describe();
        p.Children.Add(note);
    }

    private static string ModeLabel(LedEffectMode m) => m switch
    {
        LedEffectMode.ColorCycle => "Color cycle",
        LedEffectMode.TemperatureLinked => "Temperature-linked",
        LedEffectMode.LoadLinked => "Load-linked",
        _ => m.ToString(),
    };

    private static string ModeDescription(LedEffectMode m) => m switch
    {
        LedEffectMode.Static => "One fixed color.",
        LedEffectMode.Breathing => "The color fades in and out.",
        LedEffectMode.ColorCycle => "All LEDs move through the color wheel together.",
        LedEffectMode.Rainbow => "A rainbow travels across the LEDs.",
        LedEffectMode.TemperatureLinked => "Blue when cool, through green and yellow to red when hot (30 → 90 °C).",
        LedEffectMode.LoadLinked => "Color follows usage from blue (idle) to red (full load).",
        LedEffectMode.Off => "These LEDs stay dark.",
        _ => "",
    };

    private static FrameworkElement SliderRow(string label, double value, double min, double max, Action<double> changed, string suffix, double step = 1,
        Func<double, string>? format = null)
    {
        var panel = new StackPanel();
        var header = new Grid();
        header.Children.Add(new TextBlock { Text = label });
        var valueText = new TextBlock { Text = Format(value), HorizontalAlignment = HorizontalAlignment.Right, Foreground = Ui.MutedBrush };
        header.Children.Add(valueText);
        panel.Children.Add(header);
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = value, TickPlacement = TickPlacement.None };
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = Format(e.NewValue);
            changed(e.NewValue);
        };
        panel.Children.Add(slider);
        return panel;

        string Format(double v) => format?.Invoke(v) ?? (step < 1 ? $"{v:0.##}{suffix}" : $"{v:0}{suffix}");
    }

    private void NextPage_Click(object sender, RoutedEventArgs e) => _session?.Controller.NextPage();
    private void Identify_Click(object sender, RoutedEventArgs e) { if (_session is not null) App.Core.Led.Identify(_session.Key); }
    private void OpenSettings_Click(object sender, RoutedEventArgs e) => App.Current.NavigateTo("settings");
}
