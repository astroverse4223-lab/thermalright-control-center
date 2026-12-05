using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TCC.App.Controls;
using TCC.Core.Sensors;
using TCC.Infrastructure;

namespace TCC.App.Pages;

public sealed partial class MonitorPage : TccPage
{
    private sealed record MetricCard(MetricId Id, TextBlock Value, TextBlock Source, Sparkline Spark, FrameworkElement Root);

    private readonly List<MetricCard> _cards = [];
    private int _rawRefresh;

    public MonitorPage()
    {
        InitializeComponent();
        var palette = new[] { Ui.Accent, Ui.Success, Ui.Warning, Windows.UI.Color.FromArgb(255, 0xB4, 0x8C, 0xFF), Windows.UI.Color.FromArgb(255, 0x4C, 0xD6, 0xE0) };
        var groups = MetricCatalog.All.Select(m => m.Group).Distinct().ToList();
        var elements = new List<FrameworkElement>();
        foreach (var info in MetricCatalog.All)
        {
            var value = new TextBlock { Style = (Style)Application.Current.Resources["MetricValueStyle"], FontSize = 26 };
            var source = new TextBlock { Style = (Style)Application.Current.Resources["CaptionStyle"], MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
            var spark = new Sparkline { Height = 40, Capacity = 300 };
            spark.Stroke = palette[groups.IndexOf(info.Group) % palette.Length];
            var panel = new StackPanel { Spacing = 2 };
            var header = new Grid();
            header.Children.Add(new TextBlock { Text = info.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            header.Children.Add(new TextBlock { Text = info.Group.ToUpperInvariant(), FontSize = 11, Foreground = Ui.MutedBrush, HorizontalAlignment = HorizontalAlignment.Right });
            panel.Children.Add(header);
            panel.Children.Add(value);
            panel.Children.Add(source);
            panel.Children.Add(spark);
            var root = new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = new Thickness(14), Child = panel };
            _cards.Add(new MetricCard(info.Id, value, source, spark, root));
            elements.Add(root);
        }
        Cards.ItemsSource = elements;
    }

    private bool Fahrenheit => App.Core.Settings.Current.TemperatureUnit == Lighting.Segments.TemperatureUnit.Fahrenheit;

    protected override void OnTick()
    {
        var monitor = App.Core.Monitor;
        var snap = monitor.Current;
        Subtitle.Text = snap.Timestamp == DateTimeOffset.MinValue
            ? "Opening sensors…"
            : $"{snap.CpuName} · {snap.GpuName} · {snap.MotherboardName} · every {monitor.Interval.TotalSeconds:0.##} s · sources: {string.Join(", ", monitor.SourceNames)}";

        foreach (var card in _cards)
        {
            var info = MetricCatalog.Get(card.Id);
            var v = snap.Get(card.Id);
            card.Value.Text = MetricCatalog.Format(card.Id, v, true, Fahrenheit);
            card.Value.Foreground = v is null ? Ui.MutedBrush : Ui.White;
            card.Source.Text = v is null ? "Unavailable on this system" : $"Source: {snap.MetricSources.GetValueOrDefault(card.Id, "computed")}";
            var history = monitor.History.Get(card.Id, 300);
            if (info.Unit == MetricUnit.Celsius && Fahrenheit) history = history.Select(x => x * 9 / 5 + 32).ToArray();
            var (min, max) = (info.Unit == MetricUnit.Celsius && Fahrenheit ? info.Min * 9 / 5 + 32 : info.Min, info.Unit == MetricUnit.Celsius && Fahrenheit ? info.Max * 9 / 5 + 32 : info.Max);
            if (info.Unit is MetricUnit.Megabytes or MetricUnit.Rpm or MetricUnit.Watts or MetricUnit.Megahertz or MetricUnit.Duration && history.Length > 0)
                max = Math.Max(1, history.Max() * 1.15);
            card.Spark.SetValues(history, min, max);
            card.Root.Opacity = v is null ? 0.6 : 1;
        }

        // Availability notes
        var notes = monitor.AvailabilityNotes;
        var needsAccess = !snap.Has(MetricId.CpuTemperature) || notes.Any(n => n.Remedy?.Contains("administrator", StringComparison.OrdinalIgnoreCase) == true);
        AccessBar.IsOpen = needsAccess && snap.Timestamp != DateTimeOffset.MinValue;
        var pawnIo = Elevation.IsPawnIoInstalled;
        AccessBar.Message = (Elevation.IsElevated, pawnIo) switch
        {
            (true, true) => "Running with administrator rights and PawnIO installed; the remaining sensors are not exposed by this hardware.",
            (true, false) => "Running with administrator rights. CPU temperature, power and motherboard fans also need the PawnIO driver, which LibreHardwareMonitor uses for low-level sensor access.",
            (false, false) => "Windows only lets programs with administrator rights and the PawnIO driver read CPU temperature/power and motherboard fans. " +
                              "Install the driver once, then restart with full sensor access (Settings → Start with Windows can make that permanent).",
            _ => "PawnIO is installed. Windows only lets programs with administrator rights use it: restart with full sensor access " +
                 "(Settings → Start with Windows can make that permanent).",
        };
        InstallDriverButton.Visibility = pawnIo ? Visibility.Collapsed : Visibility.Visible;
        ElevateButton.Visibility = Elevation.IsElevated ? Visibility.Collapsed : Visibility.Visible;

        NotesPanel.Children.Clear();
        foreach (var n in notes)
            NotesPanel.Children.Add(new TextBlock
            {
                Text = $"• {n.Area}: {n.Message}" + (n.Remedy is null ? "" : $" — {n.Remedy}"),
                Style = (Style)Application.Current.Resources["CaptionStyle"],
            });

        FansPanel.Children.Clear();
        if (snap.Fans.Count == 0)
            FansPanel.Children.Add(new TextBlock { Text = "No fan or pump tachometers are readable" + (Elevation.IsElevated ? "." : " without full sensor access."), Foreground = Ui.MutedBrush });
        foreach (var f in snap.Fans)
            FansPanel.Children.Add(new TextBlock { Text = $"{f.HardwareName} · {f.Name}{(f.IsPump ? " (pump)" : "")}: {(f.Rpm is { } r ? $"{r:0} RPM" : "--")}{(f.ControlPercent is { } c ? $" · duty {c:0} %" : "")}" });

        if (_rawRefresh++ % 3 == 0) RefreshRaw(snap);
    }

    private void RefreshRaw(HardwareSnapshot snap)
    {
        var filter = Filter.Text?.Trim() ?? "";
        var rows = snap.Sensors
            .Where(s => filter.Length == 0 || $"{s.HardwareName} {s.Name} {s.Kind}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(600)
            .Select(s => $"{s.HardwareName,-34} {s.Kind,-12} {s.Name,-34} {(s.Value is { } v ? v.ToString("0.##") : "-"),10}   min {(s.Min?.ToString("0.#") ?? "-")} / max {(s.Max?.ToString("0.#") ?? "-")}")
            .ToList();
        RawHeader.Text = $"All sensors ({snap.Sensors.Count})";
        RawList.ItemsSource = rows.Select(r => new TextBlock { Text = r, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 }).ToList();
    }

    private void Filter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RefreshRaw(App.Core.Monitor.Current);

    private async void InstallDriver_Click(object sender, RoutedEventArgs e) => await PawnIoDialog.ShowAsync(XamlRoot);

    private async void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync(XamlRoot, "Restart with full sensor access?",
                "The application restarts with administrator rights (Windows shows a UAC prompt). Lighting and LCD output pause for a few seconds.", "Restart"))
            return;
        await App.Current.RestartElevatedAsync();
    }
}
