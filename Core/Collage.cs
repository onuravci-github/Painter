using SkiaSharp;

namespace Painter;

public sealed class CollageCell
{
    /// <summary>Cell area as 0..1 relative to the canvas (before the gap is applied).</summary>
    public SKRect N;
    public SKBitmap Src;
    public float Zoom = 1;
    /// <summary>Pan of the photo inside the cell (cell pixels, from the cell's center).</summary>
    public SKPoint Pan;
    /// <summary>Rotation of the photo inside the cell, degrees (old projects: 0).</summary>
    public float Rot;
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
        var srcs = col.Cells.Where(c => c.Src != null).Select(c => (c.Src, c.Zoom, c.Pan, c.Rot)).ToList();
        foreach (var c in col.Cells) if (c.L != null) d.Layers.Remove(c.L);
        col.Template = template;
        col.Cells = new List<CollageCell>();
        var t = Collage.Templates[template];
        for (int i = 0; i < t.Length; i++)
        {
            var c = new CollageCell { N = t[i], L = new Layer { Name = Loc.F("collage.photo_n", i + 1), Bmp = Pix.New(1, 1) } };
            if (i < srcs.Count) { c.Src = srcs[i].Src; c.Zoom = srcs[i].Zoom; c.Pan = srcs[i].Pan; c.Rot = srcs[i].Rot; }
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
        float s = CoverScale(c, cw, ch) * c.Zoom;
        ClampPan(c, cw, ch, s);
        using (var cv = new SKCanvas(bmp))
        using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High })
        {
            using var rr = new SKRoundRect(new SKRect(0, 0, cw, ch), Math.Min(col.Radius, Math.Min(cw, ch) / 2f));
            cv.ClipRoundRect(rr, SKClipOperation.Intersect, true);
            cv.Translate(cw / 2f + c.Pan.X, ch / 2f + c.Pan.Y);
            if (c.Rot != 0) cv.RotateDegrees(c.Rot);
            cv.Scale(s);
            cv.DrawBitmap(c.Src, -c.Src.Width / 2f, -c.Src.Height / 2f, p);
        }
        c.L.Bmp = bmp; c.L.Xf = DocOps.T(r.Left, r.Top); c.L.TouchAll();
    }

    /// <summary>Smallest scale at which the (rotated) photo covers the whole cell.</summary>
    public static float CoverScale(CollageCell c, float cw, float ch)
    {
        float a = c.Rot * MathF.PI / 180, co = MathF.Abs(MathF.Cos(a)), si = MathF.Abs(MathF.Sin(a));
        return Math.Max((cw * co + ch * si) / c.Src.Width, (cw * si + ch * co) / c.Src.Height);
    }

    /// <summary>Keeps the pan so that the (rotated, scaled) photo still covers the whole cell.</summary>
    public static void ClampPan(CollageCell c, float cw, float ch, float s)
    {
        float a = c.Rot * MathF.PI / 180, co = MathF.Cos(a), si = MathF.Sin(a);
        float aco = MathF.Abs(co), asi = MathF.Abs(si);
        // the cell's half extents seen in the photo's (rotated) frame
        float ax = (cw * aco + ch * asi) / 2, ay = (cw * asi + ch * aco) / 2;
        float mx = Math.Max(0, c.Src.Width * s / 2 - ax), my = Math.Max(0, c.Src.Height * s / 2 - ay);
        // pan in the photo's frame (rotate by -a), clamp, rotate back
        float ux = c.Pan.X * co + c.Pan.Y * si, uy = -c.Pan.X * si + c.Pan.Y * co;
        ux = Math.Clamp(ux, -mx, mx); uy = Math.Clamp(uy, -my, my);
        c.Pan = new SKPoint(ux * co - uy * si, ux * si + uy * co);
    }

    public static float Scale(Doc d, CollageCell c)
    {
        var r = d.Collage.CellRect(d.W, d.H, c);
        return CoverScale(c, r.Width, r.Height) * c.Zoom;
    }

    /// <summary>The area that can be drawn on in a collage: the cells (with their rounded corners), in document pixels; null if the document is not a collage.</summary>
    public static SKPath DrawArea(Doc d)
    {
        var col = d?.Collage;
        if (col == null || col.Cells.Count == 0) return null;
        var p = new SKPath();
        foreach (var c in col.Cells)
        {
            var r = col.CellRect(d.W, d.H, c);
            float rad = Math.Min(col.Radius, Math.Min(r.Width, r.Height) / 2f);
            p.AddRoundRect(r, rad, rad);
        }
        return p;
    }

    /// <summary>The selection combined with the collage cells: drawing (brush, fill) only reaches inside both. Returns d.Sel unchanged if the document is not a collage.</summary>
    public static SKPath DrawClip(Doc d)
    {
        using var area = DrawArea(d);
        if (area == null) return d.Sel;
        if (d.Sel == null) return new SKPath(area);
        return d.Sel.Op(area, SKPathOp.Intersect) ?? new SKPath();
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

/// <summary>The collage layout in a project file (document.json "collage"); the photos are PNGs in the zip (collage_photo_N.png).
/// Projects without it (older versions, or no collage) load as plain layers; a cell without "rot" loads with 0°.</summary>
public sealed class CollageMeta
{
    public int Template;
    public float Gap, Radius;
    public string Bg;
    public List<CollageCellMeta> Cells = new();
}

public sealed class CollageCellMeta
{
    public float[] N;
    /// <summary>Zip entry of the photo (null = empty cell).</summary>
    public string Src;
    public float Zoom = 1, PanX, PanY, Rot;
    /// <summary>Index of the cell's layer in the project's layer list (-1 = none).</summary>
    public int Layer = -1;
}

public static class CollageFile
{
    static string PhotoEntry(int i) => $"collage_photo_{i}.png";

    /// <summary>For a save snapshot: a copy of the layout (photos copied if <paramref name="copy"/>) and the layer index of each cell.</summary>
    public static (Collage col, int[] layers) Snap(Doc d, bool copy)
    {
        if (d.Collage == null) return (null, null);
        var col = d.Collage.Clone();
        var idx = col.Cells.Select(c => c.L == null ? -1 : d.Layers.IndexOf(c.L)).ToArray();
        foreach (var c in col.Cells) { c.L = null; if (copy && c.Src != null) c.Src = c.Src.Copy(); }
        return (col, idx);
    }

    public static void DisposeCopies(Collage col) { if (col != null) foreach (var c in col.Cells) c.Src?.Dispose(); }

    /// <summary>Writes the photos into the zip and returns the layout for document.json.</summary>
    public static CollageMeta Write(Collage col, int[] layers, System.IO.Compression.ZipArchive zip)
    {
        if (col == null) return null;
        var m = new CollageMeta { Template = col.Template, Gap = col.Gap, Radius = col.Radius, Bg = col.Bg.ToString() };
        for (int i = 0; i < col.Cells.Count; i++)
        {
            var c = col.Cells[i];
            var cm = new CollageCellMeta { N = new[] { c.N.Left, c.N.Top, c.N.Right, c.N.Bottom }, Zoom = c.Zoom, PanX = c.Pan.X, PanY = c.Pan.Y, Rot = c.Rot, Layer = layers != null && i < layers.Length ? layers[i] : -1 };
            if (c.Src != null)
            {
                cm.Src = PhotoEntry(i);
                var e = zip.CreateEntry(cm.Src, System.IO.Compression.CompressionLevel.NoCompression);
                using var es = e.Open();
                Pix.SavePng(c.Src, es, 3);
            }
            m.Cells.Add(cm);
        }
        return m;
    }

    /// <summary>Rebuilds the collage of a loaded project (its layers are already in <paramref name="d"/>). Broken data: no collage (the layers stay).</summary>
    public static void Read(CollageMeta m, System.IO.Compression.ZipArchive zip, Doc d)
    {
        if (m?.Cells == null || m.Cells.Count == 0) return;
        try
        {
            var col = new Collage { Template = Math.Clamp(m.Template, 0, Collage.Templates.Length - 1), Gap = m.Gap, Radius = m.Radius, Bg = SKColor.TryParse(m.Bg ?? "", out var bg) ? bg : SKColors.White };
            foreach (var cm in m.Cells)
            {
                var c = new CollageCell
                {
                    N = cm.N is { Length: 4 } n ? new SKRect(n[0], n[1], n[2], n[3]) : new SKRect(0, 0, 1, 1),
                    Zoom = Math.Clamp(cm.Zoom <= 0 ? 1 : cm.Zoom, 1, 6), Pan = new SKPoint(cm.PanX, cm.PanY), Rot = float.IsFinite(cm.Rot) ? cm.Rot : 0,
                    L = cm.Layer >= 0 && cm.Layer < d.Layers.Count ? d.Layers[cm.Layer] : null
                };
                if (cm.Src != null && zip.GetEntry(cm.Src) is { } e)
                    using (var es = e.Open())
                    {
                        var ms = new MemoryStream(); es.CopyTo(ms); ms.Position = 0;
                        c.Src = Pix.Load(ms);
                    }
                col.Cells.Add(c);
            }
            d.Collage = col;
        }
        catch { d.Collage = null; }
    }
}
