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
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4), ToolTip = tip, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        var ic = new ContentControl { Content = Icons.Get(icon, 18), Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
        var s = new Slider { Minimum = min, Maximum = max, Value = v, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { Text = fmt(v), FontSize = 12.5, Foreground = Sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(s, 1); Grid.SetColumn(val, 2);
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

    /// <summary>A gradient with evenly spaced colors; the angle is in degrees (0 = left to right, 90 = top to bottom).</summary>
    public static Brush Grad(Color a, Color b, double angle) => Grad(new[] { a, b }, angle);
    public static Brush Grad(Color[] c, double angle)
    {
        double r = angle * Math.PI / 180;
#if MAC
        var g = new Avalonia.Media.LinearGradientBrush { StartPoint = Avalonia.RelativePoint.TopLeft, EndPoint = new Avalonia.RelativePoint(Math.Cos(r), Math.Sin(r), Avalonia.RelativeUnit.Relative) };
#else
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(Math.Cos(r), Math.Sin(r)) };
#endif
        for (int i = 0; i < c.Length; i++) g.GradientStops.Add(new GradientStop(c[i], i / (double)(c.Length - 1)));
        g.Freeze();
        return g;
    }

    /// <summary>White/gray squares behind transparent pictures; tile = size of two squares.</summary>
    public static Brush CheckerBrush(double tile, string gray)
    {
        double h = tile / 2;
#if MAC
        var g = new Avalonia.Media.DrawingGroup();
        void Sq(Brush b, double x, double y, double s) => g.Children.Add(new Avalonia.Media.GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(x, y, s, s)) });
        Sq(Brushes.White, 0, 0, tile); Sq(B(gray), 0, 0, h); Sq(B(gray), h, h, h);
        var all = new Avalonia.RelativeRect(0, 0, tile, tile, Avalonia.RelativeUnit.Absolute);
        return new DrawingBrush(g) { TileMode = Avalonia.Media.TileMode.Tile, SourceRect = all, DestinationRect = all };
#else
        var g = new DrawingGroup();
        void Sq(Brush b, double x, double y, double s) => g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(x, y, s, s))));
        Sq(Brushes.White, 0, 0, tile); Sq(B(gray), 0, 0, h); Sq(B(gray), h, h, h);
        var br = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, tile, tile), ViewportUnits = BrushMappingMode.Absolute };
        br.Freeze();
        return br;
#endif
    }

#if MAC
    /// <summary>Mouse pointer over things to click: a Mac keeps the arrow.</summary>
    public static Cursor Click => Cursors.Arrow;
    /// <summary>A path the way people see it: ~/Pictures instead of /Users/name/Pictures.</summary>
    public static string ShowPath(string p) { var h = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return p != null && h.Length > 1 && (p == h || p.StartsWith(h + Path.DirectorySeparatorChar)) ? "~" + p[h.Length..] : p; }
    /// <summary>The interface's own font for texts drawn on the canvas (names in the 3D view).</summary>
    public static readonly SkiaSharp.SKTypeface Face = LoadFace();
    static SkiaSharp.SKTypeface LoadFace() { using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-SemiBold.ttf")); return SkiaSharp.SKTypeface.FromStream(s); }
    /// <summary>A point in parts of the element (0.5, 0.5 = its center), for RenderTransformOrigin.</summary>
    public static Avalonia.RelativePoint Rel(double x, double y) => new(x, y, Avalonia.RelativeUnit.Relative);
    public static Point At(Visual from, Point p, Visual to) => Avalonia.VisualExtensions.TranslatePoint(from, p, to) ?? default;
    public static RadialGradientBrush Radial(double ox, double oy, double cx, double cy, double r) => new() { GradientOrigin = Rel(ox, oy), Center = Rel(cx, cy), RadiusX = new(r, Avalonia.RelativeUnit.Relative), RadiusY = new(r, Avalonia.RelativeUnit.Relative) };
    public static BitmapSource AppPicture() => new(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Painter/Assets/painter-icon.png")));
    public static DependencyObject ParentOf(DependencyObject d) => VisualTreeHelper.GetParent(d);
#else
    /// <summary>Mouse pointer over things to click.</summary>
    public static System.Windows.Input.Cursor Click => System.Windows.Input.Cursors.Hand;
    /// <summary>A path the way people see it.</summary>
    public static string ShowPath(string p) => p;
    /// <summary>The interface's own font for texts drawn on the canvas (names in the 3D view).</summary>
    public static readonly SkiaSharp.SKTypeface Face = SkiaSharp.SKTypeface.FromFamilyName("Segoe UI", SkiaSharp.SKFontStyle.Bold);
    /// <summary>A point in parts of the element (0.5, 0.5 = its center), for RenderTransformOrigin.</summary>
    public static Point Rel(double x, double y) => new(x, y);
    /// <summary>Where a point of one element lies in another.</summary>
    public static Point At(UIElement from, Point p, UIElement to) => from.TranslatePoint(p, to);
    /// <summary>A round gradient without colors yet: light point, center and radius in parts of the element.</summary>
    public static RadialGradientBrush Radial(double ox, double oy, double cx, double cy, double r) => new() { GradientOrigin = new Point(ox, oy), Center = new Point(cx, cy), RadiusX = r, RadiusY = r };
    public static ImageSource AppPicture() => new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/docs/painter-icon.png"));
    public static DependencyObject ParentOf(DependencyObject d) => d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
#endif

    public static Border Sep(double top = 10, double bottom = 10) => new() { Height = 1, Background = Line, Margin = new Thickness(0, top, 0, bottom) };
}
