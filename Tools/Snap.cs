using System.Windows;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Magnet and grid: while moving/resizing, snaps when close to the canvas edges, center and corners and to other objects'
/// edges/centers (a thin guide line appears). With the grid on, movement proceeds in grid steps.
/// Snapping is off while Alt is held.
/// </summary>
public static class Snap
{
    public static readonly List<(bool vertical, float pos)> Guides = new();
    const float ThrDip = 8;

    static (List<float> xs, List<float> ys) Targets(Doc d, Layer except)
    {
        var xs = new List<float> { 0, d.W / 2f, d.W };
        var ys = new List<float> { 0, d.H / 2f, d.H };
        foreach (var L in d.Layers)
        {
            if (L == except || !L.Visible || L.IsBackground) continue;
            var b = L.ContentDocBounds();
            if (b.IsEmpty || (b.Width >= d.W * 0.98f && b.Height >= d.H * 0.98f)) continue;
            xs.Add(b.Left); xs.Add(b.MidX); xs.Add(b.Right);
            ys.Add(b.Top); ys.Add(b.MidY); ys.Add(b.Bottom);
        }
        return (xs, ys);
    }

    static float Best(float[] edges, List<float> targets, float thr, out float guide)
    {
        float best = float.MaxValue, corr = 0; guide = float.NaN;
        foreach (var e in edges)
            foreach (var t in targets)
            {
                float dd = t - e;
                if (Math.Abs(dd) < thr && Math.Abs(dd) < Math.Abs(best)) { best = dd; corr = dd; guide = t; }
            }
        return best == float.MaxValue ? 0 : corr;
    }

    static float GridQ(float v, int g) => MathF.Round(v / g) * g;

    /// <summary>Correction for moving the box (document units).</summary>
    public static SKPoint MoveBox(MainWindow w, Doc d, Layer except, SKRect box, double dipPerDoc)
    {
        Guides.Clear();
        var s = w.Settings;
        float dx = 0, dy = 0;
        if (s.Grid && s.GridSize > 1)
        {
            dx = GridQ(box.Left, s.GridSize) - box.Left;
            dy = GridQ(box.Top, s.GridSize) - box.Top;
        }
        if (s.Magnet)
        {
            float thr = (float)(ThrDip / dipPerDoc);
            var (xs, ys) = Targets(d, except);
            var b = box; b.Offset(dx, dy);
            float cx = Best(new[] { b.Left, b.MidX, b.Right }, xs, thr, out var gx);
            float cy = Best(new[] { b.Top, b.MidY, b.Bottom }, ys, thr, out var gy);
            if (!float.IsNaN(gx)) { dx += cx; Guides.Add((true, gx)); }
            if (!float.IsNaN(gy)) { dy += cy; Guides.Add((false, gy)); }
        }
        return new SKPoint(dx, dy);
    }

    /// <summary>Snaps a single point (corner handle, selection corner).</summary>
    public static SKPoint Point(MainWindow w, Doc d, Layer except, SKPoint p, double dipPerDoc)
    {
        Guides.Clear();
        var s = w.Settings;
        if (s.Grid && s.GridSize > 1) p = new SKPoint(GridQ(p.X, s.GridSize), GridQ(p.Y, s.GridSize));
        if (s.Magnet)
        {
            float thr = (float)(ThrDip / dipPerDoc);
            var (xs, ys) = Targets(d, except);
            float cx = Best(new[] { p.X }, xs, thr, out var gx);
            float cy = Best(new[] { p.Y }, ys, thr, out var gy);
            if (!float.IsNaN(gx)) { p.X += cx; Guides.Add((true, gx)); }
            if (!float.IsNaN(gy)) { p.Y += cy; Guides.Add((false, gy)); }
        }
        return p;
    }

    public static void Clear() => Guides.Clear();

    static readonly Pen GuidePen = MakePen();
    static Pen MakePen() { var p = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x2D, 0x87)), 1); p.Freeze(); return p; }

    public static void Draw(DrawingContext dc, CanvasView V)
    {
        if (Guides.Count == 0 || V.Doc == null) return;
        var a = V.DocToDip(new SKPoint(0, 0)); var b = V.DocToDip(new SKPoint(V.Doc.W, V.Doc.H));
        foreach (var (vert, pos) in Guides)
        {
            var q = V.DocToDip(new SKPoint(pos, pos));
            if (vert) dc.DrawLine(GuidePen, new Point(q.X, a.Y - 4000), new Point(q.X, b.Y + 4000));
            else dc.DrawLine(GuidePen, new Point(a.X - 4000, q.Y), new Point(b.X + 4000, q.Y));
        }
    }
}
