using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TCC.App.Controls;
using TCC.Profiles;

namespace TCC.App.Pages;

public sealed partial class ProfilesPage : TccPage
{
    private bool _loading;

    public ProfilesPage()
    {
        InitializeComponent();
    }

    protected override TimeSpan TickInterval => TimeSpan.FromSeconds(2);

    protected override void OnShown()
    {
        App.Core.Profiles.ActiveChanged += OnActiveChanged;
        _loading = true;
        AutomationToggle.IsOn = App.Core.Settings.Current.AutomationEnabled;
        _loading = false;
        BuildProfiles();
        BuildRules();
    }

    protected override void OnHidden() => App.Core.Profiles.ActiveChanged -= OnActiveChanged;

    private void OnActiveChanged() => OnUi(BuildProfiles);

    protected override void OnTick()
    {
        var rule = App.Core.Profiles.ActiveRule;
        AutomationStatus.Text = !App.Core.Settings.Current.AutomationEnabled
            ? ""
            : rule is null ? "No rule is active — using your selected profile." : $"Active rule: {rule.Name}";
    }

    private void BuildProfiles()
    {
        var active = App.Core.Settings.Current.ActiveProfileId;
        var cards = new List<FrameworkElement>();
        foreach (var p in App.Core.Profiles.Store.List()) cards.Add(ProfileCard(p, p.Id == active));
        ProfileCards.ItemsSource = cards;
    }

    private FrameworkElement ProfileCard(Profile p, bool active)
    {
        var panel = new StackPanel { Spacing = 6 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new FontIcon { Glyph = p.Kind switch { ProfileKind.Silent => "", ProfileKind.Gaming => "", ProfileKind.Performance => "", ProfileKind.Balanced => "", _ => "" }, FontSize = 18, Foreground = Ui.AccentBrush });
        title.Children.Add(new TextBlock { Text = p.Name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (active) title.Children.Add(Ui.Pill("ACTIVE", new SolidColorBrush(Ui.Success), Ui.Success.WithAlpha(40)));
        if (p.IsBuiltIn) title.Children.Add(Ui.Pill("BUILT-IN", Ui.MutedBrush, Ui.Muted.WithAlpha(40)));
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock { Text = p.Description ?? Summary(p), Style = (Style)Application.Current.Resources["CaptionStyle"], MaxLines = 3 });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        var activate = new Button { Content = "Activate", IsEnabled = !active, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        activate.Click += (_, _) => App.Core.Profiles.Activate(p.Id);
        actions.Children.Add(activate);
        var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        var menu = new MenuFlyout();
        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += async (_, _) => { await action(); BuildProfiles(); };
            menu.Items.Add(item);
        }
        Add("Duplicate", () => { App.Core.Profiles.Store.Duplicate(p); return Task.CompletedTask; });
        Add("Update with current settings", () => { App.Core.Profiles.SaveCurrent(p.Name, p.Id); return Task.CompletedTask; }, !p.IsBuiltIn);
        Add("Rename…", async () =>
        {
            var name = await Ui.PromptAsync(XamlRoot, "Rename profile", p.Name, "Rename");
            if (name is null) return;
            p.Name = name;
            App.Core.Profiles.Store.Save(p);
        }, !p.IsBuiltIn);
        Add("Export…", async () =>
        {
            var path = await Ui.PickSaveFileAsync(p.Name, "Profile", ProfileStore.FileExtension);
            if (path is not null) App.Core.Profiles.Store.Export(p, path);
        });
        Add("Delete", async () =>
        {
            if (await Ui.ConfirmAsync(XamlRoot, $"Delete “{p.Name}”?", "This profile will be removed. Your current settings are not changed.", "Delete"))
                App.Core.Profiles.Store.Delete(p.Id);
        }, !p.IsBuiltIn);
        more.Flyout = menu;
        actions.Children.Add(more);
        panel.Children.Add(actions);
        return new Border { Style = (Style)Application.Current.Resources["CardStyle"], Child = panel };
    }

    private static string Summary(Profile p)
    {
        var led = p.Led.GetValueOrDefault(Profile.AnyDevice) ?? p.Led.Values.FirstOrDefault();
        var parts = new List<string>();
        if (led is not null) parts.Add($"Lighting: {led.Global.Mode}, {led.Brightness} %");
        if (p.Lcd.Count > 0) parts.Add($"LCD: {p.Lcd.Values.First().Content}");
        if (p.FanCurve is not null) parts.Add($"Fans: {p.FanCurve.Name}");
        return string.Join(" · ", parts);
    }

    private async void SaveCurrent_Click(object sender, RoutedEventArgs e)
    {
        var name = await Ui.PromptAsync(XamlRoot, "Save current settings as a profile", "My profile", "Save");
        if (name is null) return;
        App.Core.Profiles.SaveCurrent(name);
        BuildProfiles();
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var path = await Ui.PickOpenFileAsync(ProfileStore.FileExtension, ".json");
        if (path is null) return;
        try
        {
            var p = App.Core.Profiles.Store.Import(path);
            BuildProfiles();
            await Ui.ShowMessageAsync(XamlRoot, "Profile imported", $"“{p.Name}” was added.");
        }
        catch (Exception ex)
        {
            await Ui.ShowMessageAsync(XamlRoot, "Import failed", ex.Message);
        }
    }

    // ── Automation ─────────────────────────────────────────────────────────

    private void AutomationToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Core.Settings.Update("automation", s => s.AutomationEnabled = AutomationToggle.IsOn);
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        App.Core.Settings.Update("automation", s => s.AutomationRules.Add(new AutomationRule { Name = $"Rule {s.AutomationRules.Count + 1}", ProfileId = BuiltInProfiles.GamingId }));
        BuildRules();
    }

    private void BuildRules()
    {
        Rules.Children.Clear();
        var rules = App.Core.Settings.Current.AutomationRules;
        if (rules.Count == 0)
            Rules.Children.Add(new TextBlock { Text = "No rules yet. Example: activate “Gaming” while a game's process is running.", Foreground = Ui.MutedBrush });
        var profiles = App.Core.Profiles.Store.List();
        foreach (var rule in rules.ToList()) Rules.Children.Add(RuleEditor(rule, profiles));
    }

    private void Changed() => App.Core.Settings.Update("automation", _ => { });

    private FrameworkElement RuleEditor(AutomationRule rule, IReadOnlyList<Profile> profiles)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 8, Padding = new Thickness(12), CornerRadius = new CornerRadius(6), Background = Ui.Resource("GraphiteCardHoverBrush") };
        for (var i = 0; i < 5; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 4 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        var enabled = new CheckBox { Content = "", IsChecked = rule.Enabled, MinWidth = 0 };
        var name = new TextBox { Header = "Name", Text = rule.Name };
        name.TextChanged += (_, _) => { rule.Name = name.Text; Changed(); };
        enabled.Click += (_, _) => { rule.Enabled = enabled.IsChecked == true; Changed(); };

        var trigger = new ComboBox { Header = "When", HorizontalAlignment = HorizontalAlignment.Stretch };
        trigger.Items.Add(new ComboBoxItem { Content = "Program is running", Tag = AutomationTrigger.ProcessRunning });
        trigger.Items.Add(new ComboBoxItem { Content = "Time of day", Tag = AutomationTrigger.TimeOfDay });
        trigger.Items.Add(new ComboBoxItem { Content = "PC is idle", Tag = AutomationTrigger.UserIdle });
        trigger.SelectedItem = trigger.Items.OfType<ComboBoxItem>().First(i => (AutomationTrigger)i.Tag == rule.Trigger);
        trigger.SelectionChanged += (_, _) => { rule.Trigger = (AutomationTrigger)((ComboBoxItem)trigger.SelectedItem).Tag; Changed(); BuildRules(); };

        FrameworkElement condition = rule.Trigger switch
        {
            AutomationTrigger.ProcessRunning => TextField("Process name (e.g. game.exe)", rule.ProcessName ?? "", v => rule.ProcessName = v),
            AutomationTrigger.TimeOfDay => TimeRange(rule),
            _ => IdleField(rule),
        };

        var action = new ComboBox { Header = "Then", HorizontalAlignment = HorizontalAlignment.Stretch };
        action.Items.Add(new ComboBoxItem { Content = "Turn lights off", Tag = "off" });
        foreach (var p in profiles) action.Items.Add(new ComboBoxItem { Content = $"Activate “{p.Name}”", Tag = p.Id });
        action.SelectedItem = action.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
            rule.Action == AutomationAction.LightsOff ? (string)i.Tag == "off" : (string)i.Tag == rule.ProfileId);
        action.SelectionChanged += (_, _) =>
        {
            if (action.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
            if (tag == "off") rule.Action = AutomationAction.LightsOff;
            else { rule.Action = AutomationAction.ActivateProfile; rule.ProfileId = tag; }
            Changed();
        };

        var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Bottom };
        delete.Click += (_, _) =>
        {
            App.Core.Settings.Update("automation", s => s.AutomationRules.RemoveAll(r => r.Id == rule.Id));
            BuildRules();
        };

        var namePanel = new StackPanel { Orientation = Orientation.Horizontal };
        namePanel.Children.Add(enabled);
        namePanel.Children.Add(name);
        name.Width = 180;
        grid.Children.Add(namePanel);
        Place(trigger, 1);
        Place(condition, 2);
        Place(action, 3);
        Place(delete, 4);
        return grid;

        void Place(FrameworkElement e, int col) { Grid.SetColumn(e, col); grid.Children.Add(e); }
    }

    private FrameworkElement TextField(string header, string value, Action<string> set)
    {
        var box = new TextBox { Header = header, Text = value };
        box.TextChanged += (_, _) => { set(box.Text); Changed(); };
        return box;
    }

    private FrameworkElement TimeRange(AutomationRule rule)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var start = new TimePicker { Header = "From", Time = rule.Start.ToTimeSpan(), ClockIdentifier = "24HourClock", MinWidth = 0 };
        var end = new TimePicker { Header = "To", Time = rule.End.ToTimeSpan(), ClockIdentifier = "24HourClock", MinWidth = 0 };
        start.TimeChanged += (_, e) => { rule.Start = TimeOnly.FromTimeSpan(e.NewTime); Changed(); };
        end.TimeChanged += (_, e) => { rule.End = TimeOnly.FromTimeSpan(e.NewTime); Changed(); };
        panel.Children.Add(start);
        panel.Children.Add(end);
        return panel;
    }

    private FrameworkElement IdleField(AutomationRule rule)
    {
        var box = new NumberBox { Header = "Idle for (minutes)", Value = rule.IdleMinutes, Minimum = 1, Maximum = 240, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        box.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { rule.IdleMinutes = (int)e.NewValue; Changed(); } };
        return box;
    }
}
