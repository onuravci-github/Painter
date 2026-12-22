using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace System.Windows
{
    public readonly record struct Int32Rect(int X, int Y, int Width, int Height);
}

namespace System.Windows.Media
{
    public static class PixelFormats { public static PixelFormat Pbgra32 => PixelFormat.Bgra8888; public static PixelFormat Bgra32 => PixelFormat.Bgra8888; }

    /// <summary>WPF's drawing calls on Avalonia's; remembers what was pushed, for Pop().</summary>
    public sealed class DrawingContext(Avalonia.Media.DrawingContext d)
    {
        readonly Stack<Avalonia.Media.DrawingContext.PushedState> pushed = new();
        public void DrawRectangle(Brush b, Pen p, Rect r) => d.DrawRectangle(b, p, r);
        public void DrawRoundedRectangle(Brush b, Pen p, Rect r, double rx, double ry) => d.DrawRectangle(b, p, r, rx, ry);
        public void DrawEllipse(Brush b, Pen p, Point c, double rx, double ry) => d.DrawEllipse(b, p, c, rx, ry);
        public void DrawLine(Pen p, Point a, Point b) => d.DrawLine(p, a, b);
        public void DrawGeometry(Brush b, Pen p, Geometry g) => d.DrawGeometry(b, p, g);
        public void DrawImage(BitmapSource i, Rect r) => d.DrawImage(i, r);
        public void DrawText(FormattedText t, Point at) => d.DrawText(t, at);
        public void PushOpacity(double o) => pushed.Push(d.PushOpacity(o));
        public void Pop() => pushed.Pop().Dispose();
    }

#pragma warning disable CS9113 // parameters WPF needs and Avalonia doesn't
    public sealed class FormattedText(string text, Globalization.CultureInfo culture, FlowDirection flow, Typeface face, double size, Brush ink, double pixelsPerDip)
        : Avalonia.Media.FormattedText(text, culture, flow, face, size, ink);

    public sealed class StreamGeometry : Avalonia.Media.StreamGeometry
    {
        public new StreamGeometryContext Open() => new(base.Open());
    }

    public enum SweepDirection { Counterclockwise, Clockwise }

    public sealed class StreamGeometryContext(Avalonia.Media.StreamGeometryContext c) : IDisposable
    {
        bool open, closed;
        void End() { if (open) c.EndFigure(closed); open = false; }
        public void BeginFigure(Point p, bool filled, bool isClosed) { End(); c.BeginFigure(p, filled); open = true; closed = isClosed; }
        public void LineTo(Point p, bool stroked, bool smooth) => c.LineTo(p, stroked);
        public void QuadraticBezierTo(Point a, Point p, bool stroked, bool smooth) => c.QuadraticBezierTo(a, p, stroked);
        public void BezierTo(Point a, Point b, Point p, bool stroked, bool smooth) => c.CubicBezierTo(a, b, p, stroked);
        public void ArcTo(Point p, Size r, double angle, bool large, SweepDirection s, bool stroked, bool smooth) =>
            c.ArcTo(p, r, angle, large, s == SweepDirection.Clockwise ? Avalonia.Media.SweepDirection.Clockwise : Avalonia.Media.SweepDirection.CounterClockwise, stroked);
        public void Dispose() { End(); c.Dispose(); }
    }

    public enum BitmapScalingMode { NearestNeighbor, HighQuality }
    public static class RenderOptions
    {
        public static void SetBitmapScalingMode(Visual v, BitmapScalingMode m) =>
            Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(v, m == BitmapScalingMode.HighQuality ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None);
    }

    public readonly record struct DpiScale(double DpiScaleX) { public double PixelsPerDip => DpiScaleX; }
    public static class VisualTreeHelper
    {
        /// <summary>2 on Retina screens.</summary>
        public static DpiScale GetDpi(Visual v) => new((Avalonia.Controls.TopLevel.GetTopLevel(v) ?? Painter.App.AnyWindow)?.RenderScaling ?? 1);
        public static AvaloniaObject GetParent(AvaloniaObject o) => o is Visual v ? Avalonia.VisualTree.VisualExtensions.GetVisualParent(v) ?? (v as Avalonia.StyledElement)?.Parent : null;
    }

    public static class ColorConverter { public static object ConvertFromString(string hex) => Color.Parse(hex); }
    public sealed class BrushConverter { public object ConvertFrom(string hex) => new SolidColorBrush(Color.Parse(hex)); }

    public sealed class RenderingEventArgs(TimeSpan t) : EventArgs { public TimeSpan RenderingTime => t; }

    /// <summary>Called once per screen refresh while someone listens.</summary>
    public static class CompositionTarget
    {
        static readonly List<EventHandler> who = new();
        static int request; static bool asked; static DispatcherTimer guard; static readonly Diagnostics.Stopwatch clock = Diagnostics.Stopwatch.StartNew(); static TimeSpan last;
        public static event EventHandler Rendering { add { who.Add(value); Ask(); } remove => who.Remove(value); }

        static void Ask()
        {
            if (who.Count == 0) { guard?.Stop(); return; }
            // a hidden or minimized window gets no frames: the timer keeps work from waiting forever
            if (guard == null) { guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) }; guard.Tick += (_, _) => { if (clock.Elapsed - last > guard.Interval) { asked = false; request++; Frame(); } }; }
            if (!guard.IsEnabled) { last = clock.Elapsed; guard.Start(); }
            if (asked || Painter.App.AnyWindow is not { } w) return;
            asked = true;
            int mine = ++request; // a frame that comes after the timer has already stepped in is ignored
            w.RequestAnimationFrame(_ => { if (mine != request) return; asked = false; Frame(); });
        }
        static void Frame()
        {
            last = clock.Elapsed;
            var e = new RenderingEventArgs(last);
            foreach (var f in who.ToArray()) f(null, e);
            Ask();
        }
    }
}

#pragma warning disable CS9113
namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// A bitmap written to directly (premultiplied BGRA). The element that shows it calls InvalidateVisual after Unlock.
    /// Always 96 dpi: with a Retina dpi Avalonia would draw only a part of it; the place it is drawn into sets the size.
    /// </summary>
    public sealed class WriteableBitmap(int w, int h, double dpiX, double dpiY, PixelFormat format, object palette)
        : Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), format, Avalonia.Platform.AlphaFormat.Premul)
    {
        ILockedFramebuffer fb;
        public new void Lock() => fb = base.Lock();
        public void Unlock() { fb?.Dispose(); fb = null; }
        public IntPtr BackBuffer => fb.Address;
        public int BackBufferStride => fb.RowBytes;
        public void AddDirtyRect(Int32Rect r) { }
    }
    public static class BitmapExtensions
    {
        extension(BitmapSource b) { public int PixelWidth => b.PixelSize.Width; public int PixelHeight => b.PixelSize.Height; }
    }
}

namespace System.Windows.Threading
{
    // full names used where a shared file has another "DispatcherTimer" or "Dispatcher" in sight
    public sealed class DispatcherTimer : Avalonia.Threading.DispatcherTimer
    {
        public DispatcherTimer() { }
        public DispatcherTimer(Avalonia.Threading.DispatcherPriority p, Avalonia.Threading.Dispatcher d) : base(p, d) { }
    }
    public static class DispatcherPriority
    {
        public static Avalonia.Threading.DispatcherPriority Background => Avalonia.Threading.DispatcherPriority.Background;
        public static Avalonia.Threading.DispatcherPriority Input => Avalonia.Threading.DispatcherPriority.Input;
        public static Avalonia.Threading.DispatcherPriority Normal => Avalonia.Threading.DispatcherPriority.Normal;
    }
    public static class Dispatcher { public static Avalonia.Threading.Dispatcher CurrentDispatcher => Avalonia.Threading.Dispatcher.UIThread; }
}
