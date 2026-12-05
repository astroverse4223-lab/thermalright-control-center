using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TCC.App.Controls;
using TCC.Display;
using TCC.LcdStudio;
using TCC.Profiles;

namespace TCC.App.Pages;

public sealed partial class ThemesPage : TccPage
{
    private bool _loading;

    public ThemesPage()
    {
        InitializeComponent();
    }

    protected override TimeSpan TickInterval => TimeSpan.FromSeconds(5);

    protected override void OnShown()
    {
        RefreshTargets();
        _ = ReloadAsync();
    }

    protected override void OnTick() => RefreshTargets();

    private string _targetsSig = "";

    private void RefreshTargets()
    {
        var sessions = App.Core.Lcd.Sessions;
        var sig = string.Join("|", sessions.Select(s => s.Key));
        if (sig == _targetsSig && TargetCombo.Items.Count > 0) return;
        _targetsSig = sig;
        _loading = true;
        TargetCombo.Items.Clear();
        foreach (var s in sessions)
            TargetCombo.Items.Add(new ComboBoxItem { Content = $"{s.Name} · {s.Controller.NativeWidth}×{s.Controller.NativeHeight}", Tag = s.Key });
        if (sessions.Count == 0) TargetCombo.Items.Add(new ComboBoxItem { Content = "No LCD connected (preview)", Tag = "" });
        TargetCombo.SelectedIndex = 0;
        _loading = false;
    }

    private Runtime.LcdDeviceSession? Target =>
        TargetCombo.SelectedItem is ComboBoxItem { Tag: string key } && key.Length > 0 ? App.Core.Lcd.Sessions.FirstOrDefault(s => s.Key == key) : null;

    private (int W, int H) PanelSize => Target?.Controller.LogicalSize ?? AppSettings.ParseResolution(App.Core.Settings.Current.StudioResolution, (320, 320));

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        var (w, h) = PanelSize;
        var entries = App.Core.Themes.List(w, h);
        var activeId = Target is { } t ? App.Core.Settings.Current.LcdFor(t.Key) is { Content: LcdContentKind.Theme } cfg ? cfg.ThemeId : null : null;
        Subtitle.Text = $"{entries.Count(e => e.IsBuiltIn)} built-in and {entries.Count(e => !e.IsBuiltIn)} custom themes · previews at {w}×{h} with live sensor data";
        var cards = new List<FrameworkElement>();
        foreach (var entry in entries) cards.Add(Card(entry, entry.Id == activeId));
        Repeater.ItemsSource = cards;

        // Render previews off the UI thread.
        foreach (var (entry, card) in entries.Zip(cards))
        {
            var frame = await Task.Run(() => RenderPreview(entry));
            if (frame is null) continue;
            if (FindImage(card) is { } img) img.Source = Ui.UpdateBitmap(null, frame.Bgra, frame.Width, frame.Height);
        }
    }

    private static Image? FindImage(FrameworkElement card) =>
        ((card as Border)?.Child as Grid)?.Children.OfType<Border>().FirstOrDefault()?.Child as Image;

    private static PreviewFrame? RenderPreview(ThemeEntry entry)
    {
        try
        {
            var content = App.Core.Lcd.CreateThemeContent(entry);
            var controller = new DisplayController(entry.Document.Width, entry.Document.Height);
            controller.SetContent(content);
            var frame = controller.RenderOnce();
            controller.SetContent(null);
            return frame;
        }
        catch
        {
            return null;
        }
    }

    private FrameworkElement Card(ThemeEntry entry, bool active)
    {
        var grid = new Grid { RowSpacing = 8 };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var thumb = new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 11, 12, 15)), CornerRadius = new CornerRadius(6), MinHeight = 180 };
        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(8) };
        if (entry.PreviewPath is { } pp && File.Exists(pp)) image.Source = new BitmapImage(new Uri(pp));
        thumb.Child = image;
        grid.Children.Add(thumb);

        var info = new StackPanel { Spacing = 2 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = entry.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (entry.IsBuiltIn) title.Children.Add(Ui.Pill("BUILT-IN", Ui.MutedBrush, Ui.Muted.WithAlpha(40)));
        if (active) title.Children.Add(Ui.Pill("ON PANEL", new SolidColorBrush(Ui.Success), Ui.Success.WithAlpha(40)));
        info.Children.Add(title);
        info.Children.Add(new TextBlock
        {
            Text = $"{entry.Document.Width}×{entry.Document.Height} · {entry.Document.Widgets.Count} widgets" + (entry.Document.Description is { } d ? $" · {d}" : ""),
            Style = (Style)Application.Current.Resources["CaptionStyle"], MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetRow(info, 1);
        grid.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var use = new Button { Content = "Use", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        use.Click += async (_, _) => await UseAsync(entry);
        var edit = new Button { Content = "Edit" };
        edit.Click += (_, _) =>
        {
            StudioPage.PendingThemeId = entry.Id;
            App.Current.NavigateTo("studio");
        };
        var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        var menu = new MenuFlyout();
        var dup = new MenuFlyoutItem { Text = "Duplicate" };
        dup.Click += (_, _) => { App.Core.Themes.Duplicate(entry); _ = ReloadAsync(); };
        menu.Items.Add(dup);
        var export = new MenuFlyoutItem { Text = "Export .tcctheme…", IsEnabled = !entry.IsBuiltIn };
        export.Click += async (_, _) =>
        {
            var path = await Ui.PickSaveFileAsync(entry.Name, "Theme package", ThemeLibrary.PackageExtension);
            if (path is not null) App.Core.Themes.Export(entry, path);
        };
        menu.Items.Add(export);
        if (!entry.IsBuiltIn)
        {
            var del = new MenuFlyoutItem { Text = "Delete" };
            del.Click += async (_, _) =>
            {
                if (!await Ui.ConfirmAsync(XamlRoot, $"Delete “{entry.Name}”?", "The theme and its media files will be removed from the library.", "Delete")) return;
                App.Core.Themes.Delete(entry.Id);
                _ = ReloadAsync();
            };
            menu.Items.Add(del);
        }
        more.Flyout = menu;
        actions.Children.Add(use);
        actions.Children.Add(edit);
        actions.Children.Add(more);
        Grid.SetRow(actions, 2);
        grid.Children.Add(actions);

        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = new Thickness(12), Child = grid };
    }

    private async Task UseAsync(ThemeEntry entry)
    {
        if (Target is not { } session)
        {
            await Ui.ShowMessageAsync(XamlRoot, "No LCD panel", "No LCD panel is connected. Enable the simulated LCD in Settings to try themes without hardware.");
            return;
        }
        var cfg = App.Core.Settings.Current.LcdFor(session.Key).Clone();
        cfg.Content = LcdContentKind.Theme;
        cfg.ThemeId = entry.Id;
        App.Core.Lcd.Apply(session.Key, cfg);
        await ReloadAsync();
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var path = await Ui.PickOpenFileAsync(ThemeLibrary.PackageExtension);
        if (path is null) return;
        try
        {
            var entry = App.Core.Themes.Import(path);
            await ReloadAsync();
            await Ui.ShowMessageAsync(XamlRoot, "Theme imported", $"“{entry.Name}” was added to your library.");
        }
        catch (Exception ex)
        {
            await Ui.ShowMessageAsync(XamlRoot, "Import failed", ex.Message);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Ui.OpenFolder(App.Core.Themes.Folder);
}
