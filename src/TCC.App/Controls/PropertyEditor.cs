using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TCC.Core.Color;

namespace TCC.App.Controls;

/// <summary>
/// Generates an editor form for a settings object (widgets, backgrounds…) from its public properties.
/// Supported: string, bool, int, double (and nullable numbers), enums and <see cref="Rgb"/> colors.
/// </summary>
public sealed partial class PropertyEditor : StackPanel
{
    private object? _target;

    public PropertyEditor()
    {
        Spacing = 10;
    }

    /// <summary>Raised after a property was changed by the user.</summary>
    public event Action<string>? PropertyChanged;

    public ISet<string> Hidden { get; } = new HashSet<string> { "Id", "Kind", "IsBuiltIn" };

    public object? Target
    {
        get => _target;
        set
        {
            _target = value;
            Build();
        }
    }

    private static int Depth(Type? t)
    {
        var d = 0;
        while (t is not null) { d++; t = t.BaseType; }
        return d;
    }

    private void Build()
    {
        Children.Clear();
        if (_target is null) return;
        var props = _target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && !Hidden.Contains(p.Name) && p.GetIndexParameters().Length == 0)
            .Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)
            .OrderBy(p => Depth(p.DeclaringType))
            .ThenBy(p => p.MetadataToken);
        foreach (var p in props)
        {
            var editor = CreateEditor(p);
            if (editor is null) continue;
            Children.Add(editor);
        }
    }

    public static string Friendly(string name) => MyRegex().Replace(name, " $1").Trim() switch
    {
        var s => char.ToUpper(s[0]) + s[1..].ToLowerInvariant(),
    };

    private FrameworkElement? CreateEditor(PropertyInfo p)
    {
        var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        var nullable = Nullable.GetUnderlyingType(p.PropertyType) is not null;
        var label = Friendly(p.Name);
        var value = p.GetValue(_target);

        void Set(object? v)
        {
            p.SetValue(_target, v);
            PropertyChanged?.Invoke(p.Name);
        }

        if (type == typeof(string))
        {
            var box = new TextBox { Header = label, Text = (string?)value ?? "" };
            box.TextChanged += (_, _) => Set(box.Text.Length == 0 && p.Name != "Text" ? null : box.Text);
            return box;
        }
        if (type == typeof(bool))
        {
            var toggle = new ToggleSwitch { Header = label, IsOn = (bool)(value ?? false) };
            toggle.Toggled += (_, _) => Set(toggle.IsOn);
            return toggle;
        }
        if (type == typeof(double) || type == typeof(int))
        {
            var box = new NumberBox
            {
                Header = label,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                SmallChange = type == typeof(int) ? 1 : 1,
                LargeChange = 10,
                PlaceholderText = nullable ? "Auto" : "",
                Value = value is null ? double.NaN : Convert.ToDouble(value),
                AcceptsExpression = true,
            };
            if (type == typeof(double)) box.NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter { FractionDigits = 0, IsDecimalPointAlwaysDisplayed = false, NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = 0.01 } };
            box.ValueChanged += (_, e) =>
            {
                if (double.IsNaN(e.NewValue))
                {
                    if (nullable) Set(null);
                    return;
                }
                Set(type == typeof(int) ? (int)Math.Round(e.NewValue) : e.NewValue);
            };
            return box;
        }
        if (type.IsEnum)
        {
            var combo = new ComboBox { Header = label, MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Stretch };
            var names = Enum.GetNames(type);
            foreach (var n in names) combo.Items.Add(new ComboBoxItem { Content = EnumLabel(type, n), Tag = n });
            if (value is not null) combo.SelectedIndex = Array.IndexOf(names, value.ToString());
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem { Tag: string n }) Set(Enum.Parse(type, n));
            };
            return combo;
        }
        if (type == typeof(Rgb))
            return ColorEditor(label, (Rgb?)value, nullable, Set);
        return null;
    }

    /// <summary>Friendly names for enum values (MetricId gets the catalog name).</summary>
    public static string EnumLabel(Type type, string name)
    {
        if (type == typeof(Core.Sensors.MetricId) && Enum.TryParse<Core.Sensors.MetricId>(name, out var id))
            return Core.Sensors.MetricCatalog.Get(id).Name;
        return Friendly(name);
    }

    public static FrameworkElement ColorEditor(string label, Rgb? value, bool nullable, Action<object?> set)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var swatch = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Ui.Resource("GraphiteStrokeBrush") };
        var hex = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas") };
        void Show(Rgb? c)
        {
            swatch.Background = c is { } v ? v.Brush() : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            hex.Text = c?.ToHex() ?? "none";
        }
        Show(value);

        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            Color = (value ?? Rgb.White).ToColor(),
        };
        picker.ColorChanged += (_, e) =>
        {
            var c = e.NewColor.ToRgb();
            Show(c);
            set(c);
        };
        var button = new Button { Content = row, Padding = new Thickness(6, 4, 10, 4), Flyout = new Flyout { Content = picker } };
        row.Children.Add(swatch);
        row.Children.Add(hex);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(button);
        if (nullable)
        {
            var clear = new Button { Content = "None" };
            clear.Click += (_, _) => { Show(null); set(null); };
            line.Children.Add(clear);
        }
        panel.Children.Add(line);
        return panel;
    }

    [GeneratedRegex("([A-Z])")]
    private static partial Regex MyRegex();
}
