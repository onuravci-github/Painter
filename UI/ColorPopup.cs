using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkiaSharp;

namespace Painter;

/// <summary>Custom color picker: saturation/brightness square + hue strip + hex code.</summary>
public sealed class ColorPopup
{
    readonly Popup pop;
    readonly Image sv;
    readonly Border hue;
    readonly Ellipse svMark;
    readonly Border hueMark;
    readonly TextBox hex;
    readonly Border preview;
    readonly WriteableBitmap svBmp;
    double h, s, v;
    const int SW = 232, SH = 150;
    public event Action<SKColor> Changed;
    public event Action<SKColor> Closed;
    bool updating;

    public ColorPopup()
    {
        svBmp = new WriteableBitmap(SW, SH, 96, 96, PixelFormats.Bgra32, null);
        sv = new Image { Source = svBmp, Width = SW, Height = SH, Stretch = Stretch.Fill, Cursor = Cursors.Cross };
        svMark = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false, Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.6 } };
        var svCanvas = new Canvas { Width = SW, Height = SH, ClipToBounds = true };
        var svClip = new Border { CornerRadius = new CornerRadius(8), Width = SW, Height = SH, ClipToBounds = true, Child = svCanvas };
        svCanvas.Children.Add(sv); svCanvas.Children.Add(svMark);
        sv.Clip = new RectangleGeometry(new Rect(0, 0, SW, SH), 8, 8);

        var hues = Enumerable.Range(0, 7).Select(i => FromHsv(i * 60, 1, 1)).ToArray();
        hue = new Border { Height = 14, CornerRadius = new CornerRadius(7), Background = U.Grad(hues, 0), Cursor = U.Click, Margin = new Thickness(0, 12, 0, 0) };
        hueMark = new Border { Width = 8, Height = 18, CornerRadius = new CornerRadius(4), Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0xB9, 0xBF, 0xCA)), BorderThickness = new Thickness(1), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -2, 0, -2) };
        var hueGrid = new Grid { Width = SW };
        hueGrid.Children.Add(hue);
        var markHost = new Canvas { IsHitTestVisible = false, Margin = new Thickness(0, 12, 0, 0) };
        markHost.Children.Add(hueMark);
        hueGrid.Children.Add(markHost);

        preview = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), BorderBrush = U.Line, BorderThickness = new Thickness(1) };
        hex = new TextBox { Width = 110, Margin = new Thickness(10, 0, 0, 0), FontFamily = new FontFamily("Consolas, Menlo"), FontSize = 13.5 };
        hex.TextChanged += (o, e) =>
        {
            if (updating) return;
            var t = hex.Text.Trim(); if (!t.StartsWith("#")) t = "#" + t;
            if ((t.Length == 7 || t.Length == 9) && SKColor.TryParse(t, out var c)) { Set(c, false); Changed?.Invoke(Current); }
        };
        var ok = U.Btn(Loc.T("common.ok"), null, () => pop.IsOpen = false, true);
        ok.Margin = new Thickness(10, 0, 0, 0);
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(preview); row.Children.Add(hex);
        DockPanel.SetDock(ok, Dock.Right); row.Children.Insert(0, ok);

        var root = new StackPanel();
        root.Children.Add(svClip); root.Children.Add(hueGrid); root.Children.Add(row);
        var card = new Border
        {
            Background = U.Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(14), BorderBrush = U.Line, BorderThickness = new Thickness(1),
            Child = root, Margin = new Thickness(12),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.18 }
        };
        pop = new Popup { Child = card, StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };
        pop.Closed += (o, e) => Closed?.Invoke(Current);

        MouseButtonEventHandler svDown = (o, e) => { sv.CaptureMouse(); SvAt(e.GetPosition(sv)); };
        sv.MouseLeftButtonDown += svDown;
        sv.MouseMove += (o, e) => { if (sv.IsMouseCaptured) SvAt(e.GetPosition(sv)); };
        sv.MouseLeftButtonUp += (o, e) => sv.ReleaseMouseCapture();
        hue.MouseLeftButtonDown += (o, e) => { hue.CaptureMouse(); HueAt(e.GetPosition(hue)); };
        hue.MouseMove += (o, e) => { if (hue.IsMouseCaptured) HueAt(e.GetPosition(hue)); };
        hue.MouseLeftButtonUp += (o, e) => hue.ReleaseMouseCapture();
    }

    public SKColor Current { get { var c = FromHsv(h, s, v); return new SKColor(c.R, c.G, c.B); } }

    static ColorPopup shown;
    /// <summary>Esc closes the open color picker. False if none is open.</summary>
    public static bool CloseOpen() { if (shown?.pop.IsOpen != true) return false; shown.pop.IsOpen = false; return true; }

    public void Open(UIElement target, SKColor c)
    {
        shown = this;
        Set(c, true);
        pop.PlacementTarget = target;
        pop.IsOpen = true;
    }

    void Set(SKColor c, bool updateHex)
    {
        ToHsv(c, out var nh, out s, out v);
        if (s > 0.001 && v > 0.001) h = nh;
        DrawSv(); Marks();
        if (updateHex) { updating = true; hex.Text = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}"; updating = false; }
        preview.Background = new SolidColorBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
    }

    void SvAt(Point p)
    {
        s = Math.Clamp(p.X / SW, 0, 1); v = Math.Clamp(1 - p.Y / SH, 0, 1);
        Apply();
    }

    void HueAt(Point p)
    {
        h = Math.Clamp(p.X / SW, 0, 1) * 360;
        DrawSv();
        Apply();
    }

    void Apply()
    {
        Marks();
        var c = Current;
        updating = true; hex.Text = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}"; updating = false;
        preview.Background = new SolidColorBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
        Changed?.Invoke(c);
    }

    void Marks()
    {
        Canvas.SetLeft(svMark, s * SW - 7); Canvas.SetTop(svMark, (1 - v) * SH - 7);
        Canvas.SetLeft(hueMark, h / 360 * SW - 4);
    }

    unsafe void DrawSv()
    {
        svBmp.Lock();
        byte* p = (byte*)svBmp.BackBuffer; int st = svBmp.BackBufferStride;
        var full = FromHsv(h, 1, 1);
        for (int y = 0; y < SH; y++)
        {
            double vv = 1 - y / (double)(SH - 1);
            byte* r = p + y * st;
            for (int x = 0; x < SW; x++)
            {
                double ss = x / (double)(SW - 1);
                double R = (1 - ss + ss * full.R / 255.0) * vv, G = (1 - ss + ss * full.G / 255.0) * vv, B = (1 - ss + ss * full.B / 255.0) * vv;
                r[x * 4] = (byte)(B * 255); r[x * 4 + 1] = (byte)(G * 255); r[x * 4 + 2] = (byte)(R * 255); r[x * 4 + 3] = 255;
            }
        }
        svBmp.AddDirtyRect(new Int32Rect(0, 0, SW, SH));
        svBmp.Unlock();
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        double r, g, b;
        if (h < 60) (r, g, b) = (c, x, 0); else if (h < 120) (r, g, b) = (x, c, 0); else if (h < 180) (r, g, b) = (0, c, x);
        else if (h < 240) (r, g, b) = (0, x, c); else if (h < 300) (r, g, b) = (x, 0, c); else (r, g, b) = (c, 0, x);
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    static void ToHsv(SKColor c, out double h, out double s, out double v)
    {
        double r = c.Red / 255.0, g = c.Green / 255.0, b = c.Blue / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max; s = max <= 0 ? 0 : d / max;
        if (d <= 0) h = 0;
        else if (max == r) h = 60 * (((g - b) / d) % 6);
        else if (max == g) h = 60 * ((b - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }
}
