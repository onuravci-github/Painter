using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

/// <summary>Vector drawing over the canvas: selection marching ants and tool handles.</summary>
public sealed class OverlayView : DrawnElement
{
    public CanvasView V;
    double dash;
    readonly DispatcherTimer ants;
    SKPath geoSrc; Geometry geo; float gz, gx, gy; double gd;

    public static Brush Accent => U.Accent;
    public static Pen AccentPen => new(Accent, 1.5);
    public static readonly Pen WhitePen = Frz(new Pen(Brushes.White, 1));
    public static readonly Pen DarkPen = Frz(new Pen(new SolidColorBrush(Color.FromArgb(200, 20, 22, 28)), 1));

    static T Frz<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public OverlayView()
    {
        IsHitTestVisible = false;
        ants = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        ants.Tick += (s, e) => { dash = (dash + 1) % 8; InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (V?.Doc == null || V.V3.Visible) { ants.Stop(); if (V?.Doc != null) V.V3.Overlay(dc); return; }
        var sel = V.Doc.Sel;
        if (sel != null)
        {
            var g = SelGeometry(sel);
            dc.DrawGeometry(null, WhitePen, g);
            var dp = new Pen(new SolidColorBrush(Color.FromRgb(20, 22, 28)), 1) { DashStyle = new DashStyle(new[] { 4.0, 4.0 }, dash) };
            dc.DrawGeometry(null, dp, g);
            if (!ants.IsEnabled) ants.Start();
        }
        else ants.Stop();
        V.Tool?.Overlay(dc);
        Snap.Draw(dc, V);
    }

    Geometry SelGeometry(SKPath p)
    {
        if (geoSrc != p || gz != V.Z || gx != V.Ox || gy != V.Oy || gd != V.Dpi)
        {
            geo = ToGeometry(p, V.DocToDip);
            geoSrc = p; gz = V.Z; gx = V.Ox; gy = V.Oy; gd = V.Dpi;
        }
        return geo;
    }

    public static Geometry ToGeometry(SKPath p, Func<SKPoint, Point> map)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            using var it = p.CreateRawIterator();
            var pts = new SKPoint[4];
            SKPathVerb v;
            while ((v = it.Next(pts)) != SKPathVerb.Done)
            {
                switch (v)
                {
                    case SKPathVerb.Move: ctx.BeginFigure(map(pts[0]), false, true); break;
                    case SKPathVerb.Line: ctx.LineTo(map(pts[1]), true, false); break;
                    case SKPathVerb.Quad: ctx.QuadraticBezierTo(map(pts[1]), map(pts[2]), true, false); break;
                    case SKPathVerb.Conic:
                        var q = SKPath.ConvertConicToQuads(pts[0], pts[1], pts[2], it.ConicWeight(), 2);
                        for (int i = 1; i + 1 < q.Length; i += 2) ctx.QuadraticBezierTo(map(q[i]), map(q[i + 1]), true, false);
                        break;
                    case SKPathVerb.Cubic: ctx.BezierTo(map(pts[1]), map(pts[2]), map(pts[3]), true, false); break;
                }
            }
        }
        g.Freeze();
        return g;
    }

    // ---- shared drawing helpers for tools ----

    public static void Handle(DrawingContext dc, Point c, bool round = false, double s = 9)
    {
        if (round) dc.DrawEllipse(Brushes.White, AccentPen, c, s / 2 + 0.5, s / 2 + 0.5);
        else dc.DrawRoundedRectangle(Brushes.White, AccentPen, new Rect(c.X - s / 2, c.Y - s / 2, s, s), 2, 2);
    }

#if MAC
    static readonly Typeface Tf = new(FontFamily.Default, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
#else
    static readonly Typeface Tf = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
#endif

    public static void Pill(DrawingContext dc, Visual v, string text, Point center)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Tf, 12, Brushes.White, VisualTreeHelper.GetDpi(v).PixelsPerDip);
        var r = new Rect(center.X - ft.Width / 2 - 9, center.Y - ft.Height / 2 - 4, ft.Width + 18, ft.Height + 8);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(225, 28, 31, 38)), null, r, r.Height / 2, r.Height / 2);
        dc.DrawText(ft, new Point(r.X + 9, r.Y + 4));
    }
}
