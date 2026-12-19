using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Painter;

/// <summary>Small helpers for building panels (colors come from the theme, icon-heavy).</summary>
public static class U
{
    static Brush R(string k) => (Brush)Application.Current.Resources["C." + k];
    public static Brush Ink => R("Ink");
    public static Brush Sub => R("Sub");
    public static Brush Line => R("Line");
    public static Brush Accent => R("Accent");
    public static Brush AccentTint => R("Tint");
    public static Brush Hover => R("Hover");
    public static Brush Card => R("Card");
    public static Brush BtnBg => R("Btn");
    public static Brush Panel => R("Panel");

    public static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFrom(hex);
        b.Freeze();
        return b;
    }

    public static Style S(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Title(string t) => new() { Text = t, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 0, 0, 12) };
    public static TextBlock Hint(string t) => new() { Text = t, FontSize = 12, Foreground = Sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 17 };

    public static StackPanel IconText(string icon, string text, double iconSize = 16)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon != null) sp.Children.Add(Icons.Get(icon, iconSize));
        if (text != null) sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(icon != null ? 7 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    public static Button Btn(string text, string icon, Action click, bool primary = false, string tip = null)
    {
        var b = new Button { Style = S(primary ? "PrimaryBtn" : "FlatBtn"), Content = IconText(icon, text), ToolTip = tip };
        b.Click += (s, e) => click();
        return b;
    }

    public static Button IconBtn(string icon, string tip, Action click, double size = 18)
    {
        var b = new Button { Style = S("IconBtn"), Content = Icons.Get(icon, size), ToolTip = tip };
        b.Click += (s, e) => click();
        return b;
    }

    /// <summary>Square icon button in the panel.</summary>
    public static Button Sq(string icon, string tip, Action click, double size = 20)
    {
        var b = new Button { Style = S("SqBtn"), Content = Icons.Get(icon, size), ToolTip = tip };
        b.Click += (s, e) => click();
        return b;
    }

    public static ToggleButton SqToggle(string icon, string tip, bool on, Action click, double size = 20)
    {
        var b = new ToggleButton { Style = S("SqBtn"), Content = Icons.Get(icon, size), ToolTip = tip, IsChecked = on };
        b.Click += (s, e) => click();
        return b;
    }

    /// <summary>Single-choice icon group.</summary>
    public static UniformGrid Pick(int cols, (string icon, string tip)[] items, int selected, Action<int> pick)
    {
        var g = new UniformGrid { Columns = cols };
        var list = new List<ToggleButton>();
        for (int i = 0; i < items.Length; i++)
        {
            int k = i;
            var t = new ToggleButton { Style = S("SqBtn"), Content = Icons.Get(items[i].icon, 20), ToolTip = items[i].tip, IsChecked = i == selected };
            t.Click += (s, e) => { foreach (var o in list) o.IsChecked = o == t; pick(k); };
            list.Add(t);
            g.Children.Add(t);
        }
        return g;
    }

    public static UniformGrid Row(int cols, params UIElement[] items)
    {
        var g = new UniformGrid { Columns = cols };
        foreach (var i in items) g.Children.Add(i);
        return g;
    }

    /// <summary>Icon + slider + value, in one row.</summary>
    public static (FrameworkElement row, Slider slider, TextBlock value) IconSlider(string icon, string tip, double min, double max, double v, Func<double, string> fmt, Action<double> changed)
    {
        var g = new System.Windows.Controls.Grid { Margin = new Thickness(0, 4, 0, 4), ToolTip = tip, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        var ic = new ContentControl { Content = Icons.Get(icon, 18), Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
        var s = new Slider { Minimum = min, Maximum = max, Value = v, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { Text = fmt(v), FontSize = 12.5, Foreground = Sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Controls.Grid.SetColumn(s, 1); System.Windows.Controls.Grid.SetColumn(val, 2);
        g.Children.Add(ic); g.Children.Add(s); g.Children.Add(val);
        s.ValueChanged += (o, e) => { val.Text = fmt(s.Value); changed(s.Value); };
        return (g, s, val);
    }

    public static WrapPanel Chips(string[] labels, int selected, Action<int> pick)
    {
        var wp = new WrapPanel();
        var list = new List<ToggleButton>();
        for (int i = 0; i < labels.Length; i++)
        {
            int k = i;
            var t = new ToggleButton { Style = S("Chip"), Content = labels[i], IsChecked = i == selected };
            t.Click += (s, e) => { foreach (var o in list) o.IsChecked = o == t; pick(k); };
            list.Add(t);
            wp.Children.Add(t);
        }
        return wp;
    }

    public static Border Sep(double top = 10, double bottom = 10) => new() { Height = 1, Background = Line, Margin = new Thickness(0, top, 0, bottom) };
}
