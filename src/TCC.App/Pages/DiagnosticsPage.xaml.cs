using System.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TCC.App.Controls;
using TCC.Core;
using TCC.Core.Devices;
using TCC.DeviceDiscovery;
using TCC.Infrastructure;
using TCC.Runtime;
using Windows.ApplicationModel.DataTransfer;

namespace TCC.App.Pages;

public sealed partial class DiagnosticsPage : TccPage
{
    private const int MaxRows = 600;
    private readonly List<LogEntry> _shown = new();
    private long _seen;
    private IReadOnlyList<LogEntry> _all = [];

    public DiagnosticsPage()
    {
        InitializeComponent();
        LevelCombo.SelectedIndex = 0;

    }

    protected override void OnShown()
    {
        _seen = -1;
        RefreshInfo();
        RefreshLog(force: true);
    }

    protected override void OnTick()
    {
        RefreshInfo();
        if (PauseToggle.IsChecked != true) RefreshLog(force: false);
    }

    private void RefreshInfo()
    {
        var core = App.Core;
        var env = new StringBuilder();
        env.AppendLine($"Version        {ProductInfo.Version}");
        env.AppendLine($"Windows        {Environment.OSVersion.Version}  ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        env.AppendLine($"Rights         {(Elevation.IsElevated ? "administrator" : "standard user")}");
        env.AppendLine($"PawnIO driver  {(Elevation.IsPawnIoInstalled ? "installed" : "not installed")}");
        env.AppendLine($"Mode           {(core.Paths.IsPortable ? "portable" : "installed")}");
        env.AppendLine($"Sensor sources {string.Join(", ", core.Monitor.SourceNames)}");
        env.AppendLine($"Simulator      {(core.Settings.Current.SimulatorEnabled ? "ON (simulated devices are labelled)" : "off")}");
        env.AppendLine($"Experimental   LCD protocols {(core.Settings.Current.ExperimentalLcdProtocols ? "enabled" : "disabled")}");
        env.Append($"Conflicts      {(core.Devices.ConflictingSoftware.Count == 0 ? "none detected" : string.Join(", ", core.Devices.ConflictingSoftware))}");
        if (core.PreviousSessionCrashed) env.Append("\nLast session   did not close normally");
        EnvText.Text = env.ToString();

        var dev = new StringBuilder();
        var devices = core.Devices.Devices;
        if (devices.Count == 0) dev.Append("No Thermalright devices detected.");
        foreach (var d in devices)
        {
            QueueStatistics? stats = (d.Device as IQueueStatisticsSource)?.Statistics;
            dev.AppendLine($"{(d.IsSimulated ? "[SIM] " : "")}{d.DisplayName}");
            dev.AppendLine($"  {d.Key} · {d.Family} · {(d.StatusText.StartsWith(d.Status.ToString(), StringComparison.Ordinal) ? d.StatusText : string.IsNullOrEmpty(d.StatusText) ? d.Status.ToString() : $"{d.Status} — {d.StatusText}")}");
            if (stats is { } s)
                dev.AppendLine($"  frames sent {s.FramesSent:N0} · dropped (superseded) {s.FramesDropped:N0} · commands {s.CommandsRun:N0} · errors {s.Errors:N0}");
            if (d.Error is { } err) dev.AppendLine($"  last error: {err}");
        }
        foreach (var s in core.Lcd.Sessions)
            dev.AppendLine($"LCD {s.Key}: {s.Controller.NativeWidth}×{s.Controller.NativeHeight}, rendered {s.Controller.FramesRendered:N0}, sent {s.Controller.FramesSubmitted:N0}");
        DeviceText.Text = dev.ToString().TrimEnd();

        var notes = core.Monitor.AvailabilityNotes;
        SensorNotesText.Text = notes.Count == 0
            ? "All standard sensors are available."
            : string.Join("\n", notes.Select(n => $"• {n.Area}: {n.Message}{(n.Remedy is null ? "" : $" — {n.Remedy}")}"));
    }

    private void RefreshLog(bool force)
    {
        _all = LoggingSetup.Memory.Snapshot();
        var last = _all.Count == 0 ? 0 : _all[^1].Timestamp.UtcTicks ^ _all.Count;
        if (!force && last == _seen) return;
        _seen = last;

        var filter = FilterBox.Text.Trim();
        var level = (LevelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var rows = _all.Where(e => Matches(e, level, filter)).TakeLast(MaxRows).ToList();

        var atBottom = IsScrolledToBottom();
        LogList.Items.Clear();
        _shown.Clear();
        foreach (var e in rows)
        {
            _shown.Add(e);
            LogList.Items.Add(Row(e));
        }
        if ((atBottom || force) && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private bool IsScrolledToBottom()
    {
        var sv = FindScrollViewer(LogList);
        return sv is null || sv.VerticalOffset >= sv.ScrollableHeight - 4;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private static bool Matches(LogEntry e, string level, string filter)
    {
        if (level == "Warning" && e.Level is not ("Warning" or "Error" or "Fatal")) return false;
        if (level == "Error" && e.Level is not ("Error" or "Fatal")) return false;
        if (filter.Length == 0) return true;
        return e.Message.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               e.Source.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               (e.Exception?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static FrameworkElement Row(LogEntry e)
    {
        var color = e.Level switch
        {
            "Error" or "Fatal" => Ui.Danger,
            "Warning" => Ui.Warning,
            "Debug" or "Verbose" => Ui.Muted,
            _ => Microsoft.UI.Colors.Gainsboro,
        };
        var text = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = false,
        };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{e.Timestamp:HH:mm:ss.fff} ", Foreground = Ui.MutedBrush });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{Short(e.Level)} ", Foreground = new SolidColorBrush(color), FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{e.Source}: ", Foreground = Ui.AccentBrush });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = e.Message, Foreground = new SolidColorBrush(color) });
        if (e.Exception is { } ex)
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "\n" + FirstLines(ex, 6), Foreground = Ui.MutedBrush });
        return text;
    }

    private static string Short(string level) => level switch
    {
        "Information" => "INF", "Warning" => "WRN", "Error" => "ERR", "Fatal" => "FTL", "Debug" => "DBG", "Verbose" => "VRB", _ => level,
    };

    private static string FirstLines(string s, int n)
    {
        var lines = s.Split('\n');
        return lines.Length <= n ? s.TrimEnd() : string.Join('\n', lines.Take(n)).TrimEnd() + "\n   …";
    }

    private static string Format(LogEntry e) =>
        $"{e.Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Short(e.Level)}] {e.Source}: {e.Message}{(e.Exception is null ? "" : Environment.NewLine + e.Exception)}";

    private void Filter_Changed(object sender, object e)
    {
        if (!IsLoaded) return;
        RefreshLog(force: true);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var selected = LogList.SelectedItems.Count > 0
            ? LogList.SelectedItems.Select(i => _shown[LogList.Items.IndexOf(i)])
            : _shown;
        var package = new DataPackage();
        package.SetText(TCC.Diagnostics.Redaction.ForCurrentUser().Apply(string.Join(Environment.NewLine, selected.Select(Format))));
        Clipboard.SetContent(package);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b) b.IsEnabled = false;
        try { await App.Core.Devices.RescanAsync(readDescriptors: true); }
        catch (Exception ex) { await Ui.ShowMessageAsync(XamlRoot, "Rescan failed", ex.Message); }
        finally { if (sender is Button b2) b2.IsEnabled = true; }
        RefreshInfo();
    }

    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        var path = await Ui.PickSaveFileAsync($"hardware-report-{DateTime.Now:yyyyMMdd-HHmmss}", "Markdown report", ".md");
        if (path is null) return;
        try
        {
            var report = await Task.Run(DiagnosticsService.BuildHardwareReport);
            await File.WriteAllTextAsync(path, report.ToMarkdown());
            await File.WriteAllTextAsync(Path.ChangeExtension(path, ".json"), report.ToJson());
            await Ui.ShowMessageAsync(XamlRoot, "Report saved", $"{path}\n{Path.ChangeExtension(path, ".json")}");
        }
        catch (Exception ex)
        {
            await Ui.ShowMessageAsync(XamlRoot, "Could not create the report", ex.Message);
        }
    }

    private async void Bundle_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var include = SerialsCheck.IsChecked == true;
            var path = await Task.Run(() => DiagnosticsService.CreateBundle(App.Core, include));
            if (await Ui.ConfirmAsync(XamlRoot, "Support bundle created",
                    $"{Path.GetFileName(path)}\n\nSaved to the reports folder. Review its contents before sharing it with anyone.", "Show in folder", "Close"))
                Ui.OpenFolder(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex)
        {
            await Ui.ShowMessageAsync(XamlRoot, "Could not create the bundle", ex.Message);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Paths.LogsDirectory);
    private void OpenReports_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Paths.ReportsDirectory);
    private void OpenCrash_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Paths.CrashDirectory);
}
