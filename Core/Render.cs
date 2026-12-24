using SkiaSharp;

namespace Painter;

/// <summary>A 2^k downscaled copy of the layer so it looks clean when zoomed out.</summary>
sealed class LevelCache : IDisposable
{
    public SKBitmap Src, Bmp; public int K;
    public SKRectI Dirty; public bool HasDirty;
    public void MarkDirty(SKRectI r) { Dirty = HasDirty ? Pix.Union(Dirty, r) : r; HasDirty = true; }
    public void Reset() { Src = null; HasDirty = false; }
    public void Dispose() { Bmp?.Dispose(); Bmp = null; Src = null; }
}

public static class Render
{
    internal static SKBitmap Level(Layer L, int k)
    {
        if (k <= 0) return L.Bmp;
        var c = L.Levels ??= new LevelCache();
        int n = 1 << k;
        int lw = Math.Max(1, (L.Bmp.Width + n - 1) / n), lh = Math.Max(1, (L.Bmp.Height + n - 1) / n);
        if (c.Src != L.Bmp || c.K != k || c.Bmp == null || c.Bmp.Width != lw || c.Bmp.Height != lh)
        {
            c.Bmp?.Dispose();
            c.Bmp = Pix.New(lw, lh);
            c.Src = L.Bmp; c.K = k;
            Pix.Downsample(L.Bmp, k, c.Bmp, new SKRectI(0, 0, lw, lh));
            c.HasDirty = false;
        }
        else if (c.HasDirty)
        {
            var d = c.Dirty;
            var r = new SKRectI(d.Left >> k, d.Top >> k, (d.Right + n - 1) >> k, (d.Bottom + n - 1) >> k);
            Pix.Downsample(L.Bmp, k, c.Bmp, r);
            c.HasDirty = false;
        }
        return c.Bmp;
    }

    public static int PickLevel(Layer L, float devPerDoc, int maxDim = 0)
    {
        float s = devPerDoc * L.Scale;
        int k = 0;
        if (s < 1f) k = Math.Clamp((int)MathF.Floor(MathF.Log2(1f / s)), 0, 7);
        if (maxDim > 0) while (Math.Max(L.Bmp.Width, L.Bmp.Height) >> k > maxDim) k++;
        while (k > 0 && (Math.Min(L.Bmp.Width, L.Bmp.Height) >> k) < 2) k--;
        return k;
    }

    /// <summary>Draws the layer with the docToTarget transform.</summary>
    public static void DrawLayer(SKCanvas c, Layer L, SKMatrix docToTarget, float devPerDoc, bool pixelated, SKPaint p, float? opacity = null, bool ignoreVisible = false, int maxDim = 0)
    {
        if (!ignoreVisible && !L.Visible) return;
        if (L.EditHidden) return;
        float op = opacity ?? L.Opacity;
        if (op <= 0) return;
        if (L.Obj3D != null) { DocScene.Draw(c, new[] { L }, docToTarget, op, true); return; }
        int k = PickLevel(L, devPerDoc, maxDim);
        var b = Level(L, k);
        var m = SKMatrix.Concat(docToTarget, L.Xf);
        if (k > 0) m = SKMatrix.Concat(m, SKMatrix.CreateScale(L.Bmp.Width / (float)b.Width, L.Bmp.Height / (float)b.Height));
        p.Shader = null; p.MaskFilter = null;
        p.Color = new SKColor(255, 255, 255, (byte)Math.Round(op * 255));
        p.BlendMode = SKBlendMode.SrcOver;
        p.FilterQuality = pixelated ? SKFilterQuality.None : SKFilterQuality.Low;
        p.IsAntialias = true;
        c.Save();
        c.Concat(ref m);
        c.DrawBitmap(b, 0, 0, p);
        c.Restore();
    }

    /// <summary>Draws all layers; 3D objects next to each other are drawn as one scene. clip: when given, pictures and drawings end there (the
    /// canvas edge), the objects don't. view: see DocScene.Draw.</summary>
    public static void DrawLayers(SKCanvas c, Doc d, SKMatrix docToTarget, float devPerDoc, bool pixelated, SKPaint p, SKRect? clip = null, SKRectI? view = null)
    {
        for (int i = 0; i < d.Layers.Count; i++)
        {
            if (d.Layers[i].Obj3D != null) { int j = i; while (j + 1 < d.Layers.Count && d.Layers[j + 1].Obj3D != null) j++; DocScene.Draw(c, d.Layers.GetRange(i, j - i + 1), docToTarget, view: view, canvas: !d.Transparent); i = j; continue; }
            if (clip is SKRect r) { c.Save(); c.ClipRect(r); DrawLayer(c, d.Layers[i], docToTarget, devPerDoc, pixelated, p); c.Restore(); } else DrawLayer(c, d.Layers[i], docToTarget, devPerDoc, pixelated, p);
        }
    }

    /// <summary>Flattens all visible layers at document size.</summary>
    public static SKBitmap Flatten(Doc d, SKColor? bg = null, Layer only = null, float scale = 1f)
    {
        int w = Math.Max(1, (int)MathF.Round(d.W * scale)), h = Math.Max(1, (int)MathF.Round(d.H * scale));
        var b = Pix.New(w, h, bg ?? (only == null && !d.Transparent ? d.Paper : SKColors.Transparent));
        using var c = new SKCanvas(b);
        using var p = new SKPaint();
        var m = SKMatrix.CreateScale(scale, scale);
        if (only != null) DrawLayer(c, only, m, scale, false, p, 1f, true); else DrawLayers(c, d, m, scale, false, p);
        return b;
    }

    /// <summary>Thumbnail for the layer list (within the canvas area).</summary>
    public static SKBitmap Thumb(Doc d, Layer L, int maxW, int maxH)
    {
        float s = Math.Min(maxW / (float)d.W, maxH / (float)d.H);
        int w = Math.Max(1, (int)MathF.Round(d.W * s)), h = Math.Max(1, (int)MathF.Round(d.H * s));
        var b = Pix.New(w, h);
        using var c = new SKCanvas(b);
        using var p = new SKPaint();
        DrawLayer(c, L, SKMatrix.CreateScale(s, s), s, false, p, 1f, true);
        return b;
    }

    /// <summary>Little picture of objects, as large as they fit.</summary>
    public static SKBitmap ObjectsThumb(List<Layer> objects, int w, int h)
    {
        var b = Pix.New(w, h); var r = SKRect.Empty; foreach (var L in objects) if (L.Visible || objects.Count == 1) { var q = L.Xf.MapRect(DocScene.Box(L)); r = r.IsEmpty ? q : SKRect.Union(r, q); } if (r.IsEmpty) return b;
        float s = MathF.Min((w - 6) / MathF.Max(r.Width, 1e-3f), (h - 6) / MathF.Max(r.Height, 1e-3f)); using var c = new SKCanvas(b);
        DocScene.Draw(c, Enumerable.Reverse(objects), new SKMatrix(s, 0, w / 2f - r.MidX * s, 0, s, h / 2f - r.MidY * s, 0, 0, 1), objects.Count == 1 ? 1 : null, objects.Count == 1); return b;
    }

    public static SKBitmap DocThumb(Doc d, int max)
    {
        float s = Math.Min(1f, Math.Min(max / (float)d.W, max / (float)d.H));
        return Flatten(d, null, null, s);
    }

    /// <summary>Color of the visible image at a point.</summary>
    public static SKColor Sample(Doc d, SKPoint pt, Layer only = null)
    {
        int x = (int)MathF.Floor(pt.X), y = (int)MathF.Floor(pt.Y);
        using var b = Pix.New(1, 1);
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint())
        {
            var m = SKMatrix.CreateTranslation(-x, -y);
            if (only != null) DrawLayer(c, only, m, 1f, true, p); else DrawLayers(c, d, m, 1f, true, p);
        }
        return b.GetPixel(0, 0);
    }
}
