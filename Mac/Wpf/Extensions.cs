using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;

namespace System.Windows
{
    public enum Visibility { Visible, Hidden, Collapsed }

    /// <summary>A named style: on the Mac a style class in App.axaml ("IconBtn", "Chip"…).</summary>
    public sealed class Style(string name) { public string Name => name; }

    public static class FontWeights
    {
        public static Avalonia.Media.FontWeight Normal => Avalonia.Media.FontWeight.Normal;
        public static Avalonia.Media.FontWeight SemiBold => Avalonia.Media.FontWeight.SemiBold;
        public static Avalonia.Media.FontWeight Bold => Avalonia.Media.FontWeight.Bold;
    }
    public static class FontStyles
    {
        public static Avalonia.Media.FontStyle Normal => Avalonia.Media.FontStyle.Normal;
        public static Avalonia.Media.FontStyle Italic => Avalonia.Media.FontStyle.Italic;
    }
    public static class FontStretches { public static Avalonia.Media.FontStretch Normal => Avalonia.Media.FontStretch.Normal; }

    public static class SystemParameters
    {
        /// <summary>False when "Reduce motion" is on (System Settings → Accessibility).</summary>
        public static bool ClientAreaAnimation => !Painter.MacNative.ReduceMotion;
        static Avalonia.Platform.Screen Screen
        {
            get
            {
                try { var s = Painter.App.AnyWindow?.Screens; return s?.ScreenFromWindow(Painter.App.AnyWindow) ?? s?.Primary; } catch { return null; }
            }
        }
        // macOS gives screen places in points (DesktopScaling 1), Windows in pixels
        static double K => Painter.App.AnyWindow?.DesktopScaling ?? 1;
        public static Rect WorkArea => Screen is { } s ? new Rect(s.WorkingArea.X / K, s.WorkingArea.Y / K, s.WorkingArea.Width / K, s.WorkingArea.Height / K) : new Rect(0, 0, 1440, 875);
        public static double PrimaryScreenWidth => Screen is { } s ? s.Bounds.Width / K : 1440;
        public static double PrimaryScreenHeight => Screen is { } s ? s.Bounds.Height / K : 900;
    }

    public static class WpfExtensions
    {
        static readonly ConditionalWeakTable<Visual, object> hiddenOnes = new();

        extension(Visual v)
        {
            public Visibility Visibility
            {
                get => !v.IsVisible ? Visibility.Collapsed : hiddenOnes.TryGetValue(v, out _) ? Visibility.Hidden : Visibility.Visible;
                set
                {
                    v.IsVisible = value != Visibility.Collapsed;
                    bool was = hiddenOnes.TryGetValue(v, out _), hide = value == Visibility.Hidden;
                    if (hide == was) return;
                    // hidden: keeps its place, but neither visible nor clickable
                    if (hide) { hiddenOnes.Add(v, v); v.Opacity = 0; } else { hiddenOnes.Remove(v); v.Opacity = 1; }
                    if (v is Avalonia.Input.InputElement ie) ie.IsHitTestVisible = !hide;
                }
            }
            public double ActualWidth => v.Bounds.Width;
            public double ActualHeight => v.Bounds.Height;
            public Size RenderSize => v.Bounds.Size;
        }

        extension(Control c)
        {
            public object ToolTip { get => Avalonia.Controls.ToolTip.GetTip(c); set => Avalonia.Controls.ToolTip.SetTip(c, value); }
            public Style Style { get => null; set { if (value != null && !c.Classes.Contains(value.Name)) c.Classes.Add(value.Name); } }
            public bool AllowDrop { get => Avalonia.Input.DragDrop.GetAllowDrop(c); set => Avalonia.Input.DragDrop.SetAllowDrop(c, value); }
            public bool IsMouseOver => c.IsPointerOver;
            public bool SnapsToDevicePixels { get => true; set { } }
            /// <summary>Scales the element together with the space it takes (ScaleBorder / ScaleGrid).</summary>
            public ScaleTransform LayoutTransform { get => (c as Painter.IScaled)?.LayoutScale; set { if (c is Painter.IScaled s) s.LayoutScale = value; else throw new NotSupportedException("Use ScaleBorder or ScaleGrid"); } }
            public void SetResourceReference(AvaloniaProperty p, object key) => c[!p] = new DynamicResourceExtension(key);
        }

        extension(ScrollViewer s)
        {
            public double VerticalOffset => s.Offset.Y;
            public double ScrollableHeight => Math.Max(0, s.Extent.Height - s.Viewport.Height);
            public void ScrollToVerticalOffset(double y) => s.Offset = new Vector(s.Offset.X, y);
        }

        extension(Shape s)
        {
            public PenLineCap StrokeStartLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineCap StrokeEndLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineJoin StrokeLineJoin { get => s.StrokeJoin; set => s.StrokeJoin = value; }
        }

        extension(ToggleButton t)
        {
            public CheckHook Checked { get => new(t, true); set { } }
            public CheckHook Unchecked { get => new(t, false); set { } }
        }

        extension(Point p) { public double Length => Math.Sqrt(p.X * p.X + p.Y * p.Y); }
        extension(Point p) { public double LengthSquared => p.X * p.X + p.Y * p.Y; }
        extension(Vector v) { public double LengthSquared => v.SquaredLength; }
        extension(Pen p)
        {
            public PenLineCap StartLineCap { get => p.LineCap; set => p.LineCap = value; }
            public PenLineCap EndLineCap { get => p.LineCap; set => p.LineCap = value; }
        }
        extension(Brush b) { public void Freeze() { } }
        extension(SolidColorBrush b) { public void Freeze() { } }
        extension(GradientBrush b) { public void Freeze() { } }

        extension(AvaloniaObject o)
        {
            public bool CanFreeze => false;
            /// <summary>WPF speeds up unchanging objects this way; Avalonia needs nothing.</summary>
            public void Freeze() { }
        }

        public static DispatcherOperation BeginInvoke(this Dispatcher d, Action a) => d.InvokeAsync(a, DispatcherPriority.Normal);
        public static DispatcherOperation BeginInvoke(this Dispatcher d, Action a, DispatcherPriority p) => d.InvokeAsync(a, p);
        public static DispatcherOperation BeginInvoke(this Dispatcher d, DispatcherPriority p, Action a) => d.InvokeAsync(a, p);

        /// <summary>Icons take the text color of the button they are in (WPF: a binding to the ancestor's Foreground).</summary>
        public static void FollowInk(Shape s, AvaloniaProperty target) => s.Bind(target, s.GetObservable(TextElement.ForegroundProperty));
    }

    public readonly struct CheckHook(ToggleButton t, bool on)
    {
        readonly ToggleButton t = t; readonly bool on = on;
        public static CheckHook operator +(CheckHook h, EventHandler<RoutedEventArgs> f) { h.t.IsCheckedChanged += (s, e) => { if (h.t.IsChecked == h.on) f(s, e); }; return h; }
    }
}

namespace System.Windows.Controls
{
    public static class ToolTipService
    {
        public static void SetInitialShowDelay(Control c, int ms) => Avalonia.Controls.ToolTip.SetShowDelay(c, ms);
        public static void SetIsEnabled(Control c, bool on) => Avalonia.Controls.ToolTip.SetServiceEnabled(c, on);
    }
    public static class Panel { public static void SetZIndex(Control c, int z) => c.ZIndex = z; }
}
