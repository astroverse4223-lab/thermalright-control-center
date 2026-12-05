using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TCC.App.Controls;
using TCC.Core.Sensors;
using TCC.FanControl;
using TCC.Infrastructure;
using TCC.Runtime;
using Windows.Foundation;

namespace TCC.App.Pages;

public sealed partial class FansPage : TccPage
{
    private bool _loading;
    private string _channelSig = "";
    private readonly Dictionary<string, TextBlock> _statusTexts = new();

    public FansPage()
    {
        InitializeComponent();
    }

    private FanService? Fans => App.Core.Fans;

    protected override void OnShown()
    {
        _loading = true;
        var s = App.Core.Settings.Current.Fans;
        MasterToggle.IsOn = s.Enabled;
        EmergencyBox.Value = s.EmergencyTemperature;
        _loading = false;
        _channelSig = "";
    }

    protected override void OnTick()
    {
        var snap = App.Core.Monitor.Current;
        IReadOnlyList<FanChannel> channels = [];
        try { channels = Fans?.Backend.GetChannels() ?? []; } catch { /* sensors still opening */ }
        var status = Fans?.Controller.Status ?? [];
        var writable = channels.Where(c => !c.IsGpu).ToList();

        // Status banner
        if (Fans is null)
            SetStatus(InfoBarSeverity.Informational, "Fan control unavailable", "Hardware sensors are not active in this session.");
        else if (!Elevation.IsElevated)
            SetStatus(InfoBarSeverity.Informational, "Read-only mode",
                "Motherboard fan headers can only be controlled with administrator rights and the PawnIO driver. Without them Windows exposes no fan control interface, so nothing is written. " +
                "Restart with full sensor access from Hardware Monitor to check whether your board's controller is supported.");
        else if (writable.Count == 0)
            SetStatus(InfoBarSeverity.Warning, "No writable fan interface found",
                Elevation.IsPawnIoInstalled
                    ? "LibreHardwareMonitor found no controllable fan headers on this motherboard. Fans stay under BIOS control; use the BIOS fan settings instead."
                    : "Install the PawnIO driver (Hardware Monitor → Install PawnIO driver) so LibreHardwareMonitor can reach the motherboard's Super I/O controller.");
        else if (Fans.Controller.PreviousSessionNotRestored)
            SetStatus(InfoBarSeverity.Warning, "The previous session ended while controlling fans", "Restart Windows to guarantee BIOS defaults, or re-enable control below.");
        else
            SetStatus(InfoBarSeverity.Success, $"{writable.Count} controllable header(s) found", "Run the write test on a header, then enable its curve.");

        var sig = string.Join("|", writable.Select(c => c.Id)) + Elevation.IsElevated;
        if (sig != _channelSig)
        {
            _channelSig = sig;
            BuildChannels(writable);
        }
        foreach (var st in status)
            if (_statusTexts.TryGetValue(st.Channel.Id, out var t))
                t.Text = $"{st.Description} · {(st.Channel.Rpm is { } r ? $"{r:0} RPM" : "-- RPM")} · duty {st.Channel.CurrentPercent?.ToString("0") ?? "--"} %";

        ReadOnlyFans.Children.Clear();
        if (snap.Fans.Count == 0)
            ReadOnlyFans.Children.Add(new TextBlock { Text = "No fan tachometers are readable on this system" + (Elevation.IsElevated ? "." : " without full sensor access."), Foreground = Ui.MutedBrush });
        foreach (var f in snap.Fans)
            ReadOnlyFans.Children.Add(new TextBlock { Text = $"{(f.Name.StartsWith(f.HardwareName, StringComparison.OrdinalIgnoreCase) ? f.Name : $"{f.HardwareName} · {f.Name}")}: {(f.Rpm is { } rpm ? $"{rpm:0} RPM" : "--")}{(f.ControlPercent is { } c ? $" · {c:0} %" : "")}" });
    }

    private void SetStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
    }

    private void BuildChannels(IReadOnlyList<FanChannel> channels)
    {
        Channels.Children.Clear();
        _statusTexts.Clear();
        foreach (var ch in channels) Channels.Children.Add(ChannelCard(ch));
    }

    private FrameworkElement ChannelCard(FanChannel ch)
    {
        var settings = App.Core.Settings.Current.Fans.Clone();
        var cfg = settings.For(ch.Id);
        if (ch.IsPump && cfg.MinimumPercent < FanCurveEngine.PumpMinimumPercent) cfg.MinimumPercent = FanCurveEngine.PumpMinimumPercent;
        var blocker = Fans!.Controller.BlockerFor(ch, settings);

        var panel = new StackPanel { Spacing = 10 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = $"{ch.Name}{(ch.IsPump ? " (pump)" : "")}", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        title.Children.Add(new TextBlock { Text = ch.HardwareName, Foreground = Ui.MutedBrush, VerticalAlignment = VerticalAlignment.Center });
        if (cfg.VerifiedAt is { } v) title.Children.Add(Ui.Pill($"WRITE-VERIFIED {v:d}", new SolidColorBrush(Ui.Success), Ui.Success.WithAlpha(40)));
        panel.Children.Add(title);
        var statusText = new TextBlock { Foreground = Ui.MutedBrush };
        _statusTexts[ch.Id] = statusText;
        panel.Children.Add(statusText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var test = new Button { Content = cfg.VerifiedAt is null ? "Run write test" : "Re-run write test" };
        test.Click += async (_, _) =>
        {
            if (!await Ui.ConfirmAsync(XamlRoot, "Run the fan write test?",
                    "The header is briefly switched to software control at its CURRENT speed (so the fan speed does not change), read back, and returned to BIOS control. Continue?", "Run test"))
                return;
            test.IsEnabled = false;
            var result = await Fans.VerifyAsync(ch.Id);
            test.IsEnabled = true;
            await Ui.ShowMessageAsync(XamlRoot, result.Success ? "Write test passed" : "Write test failed", result.Message);
            _channelSig = "";
        };
        buttons.Children.Add(test);
        var control = new ToggleSwitch { Header = "Apply curve to this header", IsOn = cfg.Controlled, IsEnabled = cfg.VerifiedAt is not null && settings.Enabled };
        control.Toggled += (_, _) =>
        {
            var s = App.Core.Settings.Current.Fans.Clone();
            s.For(ch.Id).Controlled = control.IsOn;
            Fans.Apply(s);
        };
        panel.Children.Add(buttons);
        panel.Children.Add(control);
        if (blocker is FanWriteBlocker.NotEnabledByUser) panel.Children.Add(new TextBlock { Text = "Turn on “Allow the application to control fans” above to enable curves.", Foreground = Ui.MutedBrush });

        // Curve editor
        var curveRow = new Grid { ColumnSpacing = 16 };
        curveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        curveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var editor = new StackPanel { Spacing = 8 };
        var graph = new Canvas { Height = 180, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 14, 16, 20)) };

        void Persist()
        {
            var s = App.Core.Settings.Current.Fans.Clone();
            var c = s.For(ch.Id);
            c.Curve = cfg.Curve.Clone();
            c.MinimumPercent = cfg.MinimumPercent;
            Fans.Apply(s);
            DrawCurve(graph, cfg.Curve, cfg.MinimumPercent);
        }

        var preset = new ComboBox { Header = "Preset", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in FanCurve.Presets) preset.Items.Add(p.Name);
        preset.Items.Add("Custom");
        preset.SelectedItem = FanCurve.Presets.Any(p => p.Name == cfg.Curve.Name) ? cfg.Curve.Name : "Custom";
        preset.SelectionChanged += (_, _) =>
        {
            if (_loading || preset.SelectedItem is not string name || name == "Custom") return;
            var source = cfg.Curve.Source;
            cfg.Curve = FanCurve.Presets.First(p => p.Name == name);
            cfg.Curve.Source = source;
            Persist();
            _channelSig = "";
        };
        editor.Children.Add(preset);
        var source = new ComboBox { Header = "Temperature source", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var id in new[] { MetricId.CpuTemperature, MetricId.GpuTemperature, MetricId.MotherboardTemperature })
            source.Items.Add(new ComboBoxItem { Content = MetricCatalog.Get(id).Name + (App.Core.Monitor.Current.Has(id) ? "" : " (unavailable)"), Tag = id });
        source.SelectedItem = source.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (MetricId)i.Tag == cfg.Curve.Source);
        source.SelectionChanged += (_, _) =>
        {
            if (source.SelectedItem is ComboBoxItem { Tag: MetricId id }) { cfg.Curve.Source = id; Persist(); }
        };
        editor.Children.Add(source);
        var min = new NumberBox { Header = $"Minimum duty (%){(ch.IsPump ? " — pumps ≥ 60" : "")}", Value = cfg.MinimumPercent, Minimum = ch.IsPump ? 60 : 0, Maximum = 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        min.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { cfg.MinimumPercent = e.NewValue; Persist(); } };
        editor.Children.Add(min);
        editor.Children.Add(new TextBlock { Text = "Curve points (°C → %)", Margin = new Thickness(0, 4, 0, 0) });
        foreach (var point in cfg.Curve.Points.OrderBy(x => x.Temperature))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var t = new NumberBox { Value = point.Temperature, Width = 110, Minimum = 0, Maximum = 110, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var d = new NumberBox { Value = point.Percent, Width = 110, Minimum = 0, Maximum = 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            t.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { point.Temperature = e.NewValue; cfg.Curve.Name = "Custom"; Persist(); } };
            d.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { point.Percent = e.NewValue; cfg.Curve.Name = "Custom"; Persist(); } };
            row.Children.Add(t);
            row.Children.Add(new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(d);
            editor.Children.Add(row);
        }
        curveRow.Children.Add(editor);
        Grid.SetColumn(graph, 1);
        curveRow.Children.Add(graph);
        graph.SizeChanged += (_, _) => DrawCurve(graph, cfg.Curve, cfg.MinimumPercent);
        panel.Children.Add(curveRow);

        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Child = panel };
    }

    private static void DrawCurve(Canvas canvas, FanCurve curve, double minimum)
    {
        canvas.Children.Clear();
        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Point Map(double temp, double pct) => new(temp / 100 * w, h - pct / 100 * h);
        for (var t = 0; t <= 100; t += 20)
        {
            var x = t / 100.0 * w;
            canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 255, 255)) });
            var label = new TextBlock { Text = $"{t}°", FontSize = 10, Foreground = Ui.MutedBrush };
            Canvas.SetLeft(label, x + 2);
            Canvas.SetTop(label, h - 14);
            canvas.Children.Add(label);
        }
        var line = new Polyline { Stroke = Ui.AccentBrush, StrokeThickness = 2 };
        for (var t = 0; t <= 100; t += 2)
            line.Points.Add(Map(t, Math.Max(minimum, FanCurveEngine.Interpolate(curve.Points, t))));
        canvas.Children.Add(line);
        foreach (var p in curve.Points)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Ui.AccentBrush };
            var pt = Map(p.Temperature, p.Percent);
            Canvas.SetLeft(dot, pt.X - 4);
            Canvas.SetTop(dot, pt.Y - 4);
            canvas.Children.Add(dot);
        }
    }

    private async void MasterToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || Fans is null) return;
        if (MasterToggle.IsOn && !await Ui.ConfirmAsync(XamlRoot, "Allow fan control?",
                "The application will drive only headers that passed the write test and that you enable individually. " +
                "BIOS control is restored on exit, sleep, crash or sensor loss. You remain responsible for adequate cooling.", "Allow"))
        {
            _loading = true;
            MasterToggle.IsOn = false;
            _loading = false;
            return;
        }
        var s = App.Core.Settings.Current.Fans.Clone();
        s.Enabled = MasterToggle.IsOn;
        Fans.Apply(s);
        _channelSig = "";
    }

    private void EmergencyBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || Fans is null || double.IsNaN(args.NewValue)) return;
        var s = App.Core.Settings.Current.Fans.Clone();
        s.EmergencyTemperature = Math.Clamp(args.NewValue, 60, 105);
        Fans.Apply(s);
    }
}
