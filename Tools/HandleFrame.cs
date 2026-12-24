using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Painter;

/// <summary>Places for the round buttons around a frame.</summary>
public enum Side { Top, Right, Bottom, Left, Corner }

/// <summary>
/// The frame around whatever is selected, laid out like in Paint 3D: a thin frame with square handles on the corners (resize) and on the
/// edges (widen), and round buttons outside it, each on a short stem. A 3D object has turn / tilt / spin / depth around it; a selection,
/// picture, text or shape has rotate on top, and next to it what can be done with it. One look and one hit test for all tools, flat and in 3D.
/// All positions are on the screen (DIP).
/// </summary>
public sealed class HandleFrame
{
    public readonly record struct Btn(Side Side, string Icon, string Tip);

    /// <summary>Corners: top left, top right, bottom right, bottom left (the frame may be rotated).</summary>
    readonly Point[] c; readonly CanvasView v;
    public bool Dashed;
    /// <summary>Only the round buttons (lines and curves show their own points).</summary>
    public bool Bare;
    public readonly List<Btn> Buttons = new();

    const double R = 15, Stem = 17; // button radius, visible length of the stem
    /// <summary>What Hit returns for a round button: Button + side.</summary>
    public const int Button = 100;
    public static int Of(Side s) => Button + (int)s;

    public HandleFrame(CanvasView view, params Point[] corners)
    {
        v = view; c = (Point[])corners.Clone();
        // a tiny object still gets a frame that can be grabbed
        Grow(0, 1, 3, 2); Grow(0, 3, 1, 2);
        void Grow(int a, int b, int d, int e)
        {
            Vector w = c[b] - c[a]; double l = w.Length; const double min = 26; if (l >= min) return;
            if (l < 1e-3) { w = b == 1 ? new Vector(1, 0) : new Vector(0, 1); l = 0; } else w /= l;
            var o = w * ((min - l) / 2); c[a] -= o; c[d] -= o; c[b] += o; c[e] += o;
        }
    }

    public HandleFrame With(Side s, string icon, string tip) { Buttons.Add(new Btn(s, icon, tip)); return this; }

    public Point Center => new((c[0].X + c[2].X) / 2, (c[0].Y + c[2].Y) / 2);
    static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    /// <summary>Square handles, clockwise from the top left (like Handles.P).</summary>
    public Point Handle(int i) => i % 2 == 0 ? c[i / 2] : Mid(c[i / 2], c[(i / 2 + 1) % 4]);
    double Edge(int i) => (c[(i / 2 + 1) % 4] - c[i / 2]).Length;
    /// <summary>The handles on the edges are left out where they would touch the corner ones.</summary>
    bool Has(int i) => !Bare && (i % 2 == 0 || Edge(i) >= 40);

    /// <summary>Middle of a round button and the point of the frame its stem comes from. A button that would be off the view or under one of
    /// the floating panels moves inwards, so it can always be reached.</summary>
    (Point p, Point from) Place(Side s)
    {
        var m = Center; Point e; Vector n;
        if (s == Side.Corner) { e = c[1]; n = e - m; n = n.Length < 1e-3 ? new Vector(1, -1) : n; }
        else { int i = 1 + 2 * (int)s; e = Handle(i); var a = c[i / 2]; var b = c[(i / 2 + 1) % 4]; n = new Vector(b.Y - a.Y, a.X - b.X); if (n.X * (e.X - m.X) + n.Y * (e.Y - m.Y) < 0) n = new Vector(-n.X, -n.Y); if (n.Length < 1e-3) n = new Vector(0, -1); }
        n /= n.Length; var p = e + n * (Stem + R);
        double w = v.ActualWidth, h = v.ActualHeight, pad = R + 6; if (w < 80 || h < 80) return (p, e);
        var covers = v.Win?.Covers(); bool Free(Point a) => a.X >= pad && a.Y >= pad && a.X <= w - pad && a.Y <= h - pad && (covers == null || !covers.Any(r => a.X > r.X - pad && a.X < r.X + r.Width + pad && a.Y > r.Y - pad && a.Y < r.Y + r.Height + pad));
        if (Free(p)) return (p, e);
        // the closest free spot
        var q = new Point(Math.Clamp(p.X, pad, w - pad), Math.Clamp(p.Y, pad, h - pad)); if (Free(q)) return (q, e);
        for (double d = 8; d < 700; d += 8) for (int k = 0; k < 24; k++) { double a = k * Math.PI / 12; var t = new Point(q.X + Math.Cos(a) * d, q.Y + Math.Sin(a) * d); if (Free(t)) return (t, e); }
        return (q, e);
    }
    public Point ButtonAt(Side s) => Place(s).p;

    /// <summary>0..7: a square handle, Button + side: a round button, -1: neither.</summary>
    public int Hit(Point p)
    {
        foreach (var b in Buttons) if ((Place(b.Side).p - p).Length < R + 3) return Of(b.Side);
        int best = -1; double bd = 10;
        for (int i = 0; i < 8; i++) { if (!Has(i)) continue; double d = (Handle(i) - p).Length - (i % 2 == 0 ? 1 : 0); if (d < bd) { bd = d; best = i; } }
        if (best >= 0 || Bare) return best;
        // an edge can be grabbed anywhere along its line
        for (int i = 1; i < 8; i += 2) { var a = c[i / 2]; var b = c[(i / 2 + 1) % 4]; Vector ab = b - a; double l = ab.Length; if (l < 40) continue; double t = ((p - a).X * ab.X + (p - a).Y * ab.Y) / l; if (t > 12 && t < l - 12 && Math.Abs((p - a).X * ab.Y - (p - a).Y * ab.X) / l < 4) return i; }
        return -1;
    }

    /// <summary>Is the point inside the frame?</summary>
    public bool Contains(Point p)
    {
        int s = 0; for (int i = 0; i < 4; i++) { var a = c[i]; var b = c[(i + 1) % 4]; double z = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X); if (z == 0) continue; int q = z > 0 ? 1 : -1; if (s == 0) s = q; else if (s != q) return false; } return s != 0;
    }

    public Cursor CursorFor(int hit) => hit >= Button ? Cursors.Hand : Handles.CursorFor(Center, Handle(hit));

    // ---------------- drawing ----------------

    static T Frz<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static readonly Color Ink = Color.FromRgb(0x2B, 0x30, 0x3B);
    static readonly Pen LineHalo = Frz(new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 3));
    static readonly Pen Line = Frz(new Pen(new SolidColorBrush(Color.FromArgb(235, 0x2B, 0x30, 0x3B)), 1.2));
    static readonly Pen LineDash = Frz(new Pen(new SolidColorBrush(Color.FromArgb(235, 0x2B, 0x30, 0x3B)), 1.2) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) });
    static readonly Pen Box = Frz(new Pen(new SolidColorBrush(Color.FromArgb(255, 0x2B, 0x30, 0x3B)), 1.3));
    static readonly Brush BoxShade = Frz(new SolidColorBrush(Color.FromArgb(46, 10, 14, 24)));

    /// <summary>hot: the part under the pointer; held: the part being dragged (only that one stays, so it doesn't cover what is changing), -1: none.
    /// text: size or angle shown while dragging.</summary>
    public void Draw(DrawingContext dc, int hot, int held = -1, string text = null, bool tips = true)
    {
        if (!Bare)
        {
            var g = new StreamGeometry(); using (var x = g.Open()) { x.BeginFigure(c[0], false, true); x.LineTo(c[1], true, false); x.LineTo(c[2], true, false); x.LineTo(c[3], true, false); }
            g.Freeze(); dc.DrawGeometry(null, LineHalo, g); dc.DrawGeometry(null, Dashed ? LineDash : Line, g);
        }
        foreach (var b in Buttons)
        {
            if (held >= 0 && held != Of(b.Side)) continue;
            var (p, from) = Place(b.Side); Vector d = p - from; double l = d.Length; if (l > R + 1 && l < R + Stem + 14 && !Bare) { var q = from + d * ((l - R) / l); dc.DrawLine(LineHalo, from, q); dc.DrawLine(Line, from, q); }
        }
        for (int i = 0; i < 8; i++)
        {
            if (!Has(i) || (held >= Button)) continue; var p = Handle(i); double s = i == hot || i == held ? 5.6 : 4.4;
            dc.DrawRoundedRectangle(BoxShade, null, new Rect(p.X - s - 1, p.Y - s, 2 * s + 2, 2 * s + 2.4), 2, 2);
            dc.DrawRoundedRectangle(i == hot || i == held ? OverlayView.Accent : Brushes.White, Box, new Rect(p.X - s, p.Y - s, 2 * s, 2 * s), 1.5, 1.5);
        }
        foreach (var b in Buttons)
        {
            if (held >= 0 && held != Of(b.Side)) continue;
            bool on = hot == Of(b.Side) || held == Of(b.Side); var (p, _) = Place(b.Side); var im = Face(b.Icon, on, v.Dpi); double k = Pic / 2;
            dc.DrawImage(im, new Rect(p.X - k, p.Y - k, Pic, Pic));
        }
        if (text != null) OverlayView.Pill(dc, v, text, held >= Button ? Beside(ButtonAt((Side)(held - Button))) : new Point(Center.X, Math.Min(c.Max(q => q.Y) + 24, v.ActualHeight - 20)));
        else if (tips && held < 0 && hot >= Button) foreach (var b in Buttons) if (Of(b.Side) == hot) OverlayView.Pill(dc, v, b.Tip, Beside(ButtonAt(b.Side)));
    }
    /// <summary>Text next to a round button, on the side away from the frame.</summary>
    Point Beside(Point p) => p.Y < Center.Y - 4 && p.Y > 60 ? new Point(p.X, p.Y - R - 17) : p.Y + R + 34 < v.ActualHeight ? new Point(p.X, p.Y + R + 17) : new Point(p.X, p.Y - R - 17);

    // the round buttons are drawn once per look and screen scale
    const double Pic = 42; static readonly Dictionary<(string, bool, int, SKColor), BitmapSource> faces = new();
    static BitmapSource Face(string icon, bool on, double dpi)
    {
        int n = (int)Math.Round(Pic * dpi); var acc = Theme.Current.Sk("Accent"); if (faces.TryGetValue((icon, on, n, acc), out var bs)) return bs;
        using var b = Pix.New(n, n); using (var c = new SKCanvas(b))
        {
            float k = n / (float)Pic, m = n / 2f, r = (float)R * k; using var p = new SKPaint { IsAntialias = true };
            using (var sh = new SKPaint { IsAntialias = true, Color = new SKColor(10, 14, 24, 90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.2f * k) }) c.DrawCircle(m, m + 1.4f * k, r, sh);
            p.Color = on ? acc : SKColors.White; c.DrawCircle(m, m, r, p);
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 1.4f * k; p.Color = on ? SKColors.White : new SKColor(0x2B, 0x30, 0x3B); c.DrawCircle(m, m, r, p);
            using var path = SKPath.ParseSvgPathData(Icons.Data(icon)); float s = 18.5f * k / 24; path.Transform(SKMatrix.CreateScaleTranslation(s, s, m - 12 * s, m - 12 * s));
            p.StrokeCap = SKStrokeCap.Round; p.StrokeJoin = SKStrokeJoin.Round; p.StrokeWidth = 1.7f * k; c.DrawPath(path, p);
        }
        if (faces.Count > 60) faces.Clear();
        return faces[(icon, on, n, acc)] = Pix.ToBitmapSource(b);
    }

    /// <summary>Angle after a drag: whole 15° steps with Shift, otherwise it clicks softly into 45° steps.</summary>
    public static float Snap(float deg, bool steps, bool soft = true)
    {
        if (steps) return MathF.Round(deg / 15) * 15; if (!soft) return deg; float n = MathF.Round(deg / 45) * 45; return MathF.Abs(deg - n) < 2.5f ? n : deg;
    }
}
