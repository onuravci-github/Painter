using SkiaSharp;

namespace Painter;

public sealed class CollageCell
{
    /// <summary>Cell area as 0..1 relative to the canvas (before the gap is applied).</summary>
    public SKRect N;
    public SKBitmap Src;
    public float Zoom = 1;
    public SKPoint Pan;
    public Layer L;
    public CollageCell Clone() => (CollageCell)MemberwiseClone();
}

public sealed class Collage
{
    public int Template;
    public float Gap = 24, Radius = 18;
    public SKColor Bg = SKColors.White;
    public List<CollageCell> Cells = new();

    public Collage Clone() { var c = (Collage)MemberwiseClone(); c.Cells = Cells.Select(x => x.Clone()).ToList(); return c; }

    static SKRect R(float l, float t, float r, float b) => new(l, t, r, b);
    const float T3 = 1f / 3, T23 = 2f / 3;

    public static readonly SKRect[][] Templates =
    {
        new[] { R(0, 0, .5f, 1), R(.5f, 0, 1, 1) },
        new[] { R(0, 0, 1, .5f), R(0, .5f, 1, 1) },
        new[] { R(0, 0, T3, 1), R(T3, 0, T23, 1), R(T23, 0, 1, 1) },
        new[] { R(0, 0, .6f, 1), R(.6f, 0, 1, .5f), R(.6f, .5f, 1, 1) },
        new[] { R(0, 0, 1, .6f), R(0, .6f, .5f, 1), R(.5f, .6f, 1, 1) },
        new[] { R(0, 0, .5f, .5f), R(.5f, 0, 1, .5f), R(0, .5f, .5f, 1), R(.5f, .5f, 1, 1) },
        new[] { R(0, 0, 1, .62f), R(0, .62f, T3, 1), R(T3, .62f, T23, 1), R(T23, .62f, 1, 1) },
        new[] { R(0, 0, .5f, T23), R(.5f, 0, 1, T3), R(.5f, T3, 1, T23), R(0, T23, .5f, 1), R(.5f, T23, 1, 1) },
        new[] { R(0, 0, T3, T3), R(T3, 0, T23, T3), R(T23, 0, 1, T3), R(0, T3, T3, T23), R(T3, T3, T23, T23), R(T23, T3, 1, T23), R(0, T23, T3, 1), R(T3, T23, T23, 1), R(T23, T23, 1, 1) },
    };

    public SKRect CellRect(int w, int h, CollageCell c)
    {
        var n = c.N;
        float g = Gap;
        float l = n.Left * w + (n.Left <= 0.001f ? g : g / 2), t = n.Top * h + (n.Top <= 0.001f ? g : g / 2);
        float r = n.Right * w - (n.Right >= 0.999f ? g : g / 2), b = n.Bottom * h - (n.Bottom >= 0.999f ? g : g / 2);
        return new SKRect(MathF.Round(l), MathF.Round(t), MathF.Round(Math.Max(l + 2, r)), MathF.Round(Math.Max(t + 2, b)));
    }
}

public static class CollageOps
{
    /// <summary>
    /// Collage photos are scaled down to what the collage can use: the long side is at most 1.5× the canvas' long side
    /// (room to zoom in), never more than 4096 px. A 24 MP photo (~96 MB in RAM) becomes ~4–9 MB.
    /// The given bitmap is disposed if a smaller copy is made.
    /// </summary>
    public static SKBitmap FitSource(SKBitmap b, int docW, int docH)
    {
        if (b == null) return null;
        int limit = (int)Math.Min(4096, Math.Max(docW, docH) * 1.5f);
        int side = Math.Max(b.Width, b.Height);
        if (limit <= 0 || side <= limit) return b;
        float k = limit / (float)side;
        int w = Math.Max(1, (int)MathF.Round(b.Width * k)), h = Math.Max(1, (int)MathF.Round(b.Height * k));
        var small = Pix.New(w, h);
        using (var c = new SKCanvas(small))
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true, BlendMode = SKBlendMode.Src })
            c.DrawBitmap(b, new SKRect(0, 0, w, h), p);
        b.Dispose();
        return small;
    }

    public static Doc NewDoc(int w, int h, int template, Collage keep = null)
    {
        var d = new Doc(w, h);
        var col = keep?.Clone() ?? new Collage();
        var bg = new Layer { Name = Loc.T("doc.background"), Bmp = Pix.New(w, h, col.Bg), IsBackground = true, BgColor = col.Bg };
        d.Layers.Add(bg);
        d.Collage = col;
        Relayout(d, template);
        d.Active = d.Layers[^1];
        BakeAll(d);
        return d;
    }

    /// <summary>Changes the template; the old photos move into the new cells in order.</summary>
    public static void Relayout(Doc d, int template)
    {
        var col = d.Collage;
        var srcs = col.Cells.Where(c => c.Src != null).Select(c => (c.Src, c.Zoom, c.Pan)).ToList();
        foreach (var c in col.Cells) if (c.L != null) d.Layers.Remove(c.L);
        col.Template = template;
        col.Cells = new List<CollageCell>();
        var t = Collage.Templates[template];
        for (int i = 0; i < t.Length; i++)
        {
            var c = new CollageCell { N = t[i], L = new Layer { Name = Loc.F("collage.photo_n", i + 1), Bmp = Pix.New(1, 1) } };
            if (i < srcs.Count) { c.Src = srcs[i].Src; c.Zoom = srcs[i].Zoom; c.Pan = srcs[i].Pan; }
            col.Cells.Add(c);
            d.Layers.Add(c.L);
        }
        if (!d.Layers.Contains(d.Active)) d.Active = d.Layers[^1];
    }

    public static void Bake(Doc d, CollageCell c)
    {
        var col = d.Collage;
        if (!d.Layers.Contains(c.L))
        {
            c.L = new Layer { Name = Loc.T("collage.photo"), Bmp = Pix.New(1, 1) };
            d.Layers.Insert(Math.Min(1, d.Layers.Count), c.L);
        }
        var r = col.CellRect(d.W, d.H, c);
        if (c.Src == null) { c.L.Bmp = Pix.New(1, 1); c.L.Xf = DocOps.T(r.Left, r.Top); c.L.TouchAll(); return; }
        int cw = (int)r.Width, ch = (int)r.Height;
        var bmp = Pix.New(cw, ch);
        float s = Math.Max(cw / (float)c.Src.Width, ch / (float)c.Src.Height) * c.Zoom;
        ClampPan(c, cw, ch, s);
        using (var cv = new SKCanvas(bmp))
        using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High })
        {
            using var rr = new SKRoundRect(new SKRect(0, 0, cw, ch), Math.Min(col.Radius, Math.Min(cw, ch) / 2f));
            cv.ClipRoundRect(rr, SKClipOperation.Intersect, true);
            cv.Translate(cw / 2f + c.Pan.X, ch / 2f + c.Pan.Y);
            cv.Scale(s);
            cv.DrawBitmap(c.Src, -c.Src.Width / 2f, -c.Src.Height / 2f, p);
        }
        c.L.Bmp = bmp; c.L.Xf = DocOps.T(r.Left, r.Top); c.L.TouchAll();
    }

    public static void ClampPan(CollageCell c, float cw, float ch, float s)
    {
        float mx = Math.Max(0, (c.Src.Width * s - cw) / 2), my = Math.Max(0, (c.Src.Height * s - ch) / 2);
        c.Pan = new SKPoint(Math.Clamp(c.Pan.X, -mx, mx), Math.Clamp(c.Pan.Y, -my, my));
    }

    public static float Scale(Doc d, CollageCell c)
    {
        var r = d.Collage.CellRect(d.W, d.H, c);
        return Math.Max(r.Width / c.Src.Width, r.Height / c.Src.Height) * c.Zoom;
    }

    public static void BakeAll(Doc d)
    {
        var col = d.Collage;
        var bg = d.Layers.FirstOrDefault(l => l.IsBackground);
        if (bg != null) { bg.BgColor = col.Bg; bg.Bmp = Pix.New(d.W, d.H, col.Bg); bg.Xf = SKMatrix.Identity; bg.TouchAll(); }
        foreach (var c in col.Cells) Bake(d, c);
    }

    /// <summary>An undoable change to the collage.</summary>
    public static void Change(Doc d, string name, Action change, CollageCell only = null)
    {
        var before = d.Capture();
        change();
        if (only != null) Bake(d, only); else BakeAll(d);
        DocOps.Commit(d, name, before);
    }
}
