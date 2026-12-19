using System.Numerics;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Colorful tool pictures in the right panel: brushes/tools and 3D solids. All are drawn in code (SkiaSharp) at 72×72
/// and shown at 34 DIP in the panel. Results are cached. Returns null for an unknown key (the line icon is used instead).
/// </summary>
public static partial class Art
{
    const int S = 72;
    static readonly Dictionary<string, BitmapSource> cache = new();
    static readonly object gate = new();

    public static readonly string[] BrushKeys = { "Marker", "Calligraphy", "Oil", "Watercolor", "Brush", "Pencil", "Eraser", "Pastel", "Spray", "Fill" };
    public static readonly string[] SolidKeys = { "cube", "sphere", "hemisphere", "cone", "pyramid", "cylinder", "capsule", "torus" };

    /// <summary>key: a BrushKind name (Marker, Calligraphy, Oil, Watercolor, Brush, Pencil, Eraser, Pastel, Spray) or "Fill".</summary>
    public static BitmapSource Brush(string key) => Cached("b:" + key, () => RenderBrush(key));

    /// <summary>kind: one of Obj3DRender.Kinds.</summary>
    public static BitmapSource Solid(string kind) => Cached("s:" + kind, () => RenderSolid(kind));

    static BitmapSource Cached(string k, Func<SKBitmap> make)
    {
        lock (gate)
        {
            if (cache.TryGetValue(k, out var bs)) return bs;
            try { using var b = make(); bs = b == null ? null : Pix.ToBitmapSource(b); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Art '{k}': {ex}"); bs = null; }
            cache[k] = bs;
            return bs;
        }
    }

    // ───────────────────────── color helpers ─────────────────────────

    static SKColor H(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)Math.Clamp(a.Red + (b.Red - a.Red) * t, 0, 255), (byte)Math.Clamp(a.Green + (b.Green - a.Green) * t, 0, 255),
        (byte)Math.Clamp(a.Blue + (b.Blue - a.Blue) * t, 0, 255), (byte)Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * t, 0, 255));
    static SKColor Lt(SKColor c, float t) => Mix(c, new SKColor(255, 255, 255, c.Alpha), t);
    static SKColor Dk(SKColor c, float t) => Mix(c, new SKColor(0, 0, 0, c.Alpha), t);
    static SKColor Line(SKColor c) => Dk(c, .5f).WithAlpha(215);

    /// <summary>Cylinder shading: along local x0→x1, light on the left, shadow on the right (light from the top left).</summary>
    static SKShader Cyl(float x0, float x1, SKColor c, float hi = 1f) => SKShader.CreateLinearGradient(
        new SKPoint(x0, 0), new SKPoint(x1, 0),
        new[] { Lt(c, .16f * hi), Lt(c, .38f * hi), c, Dk(c, .1f), Dk(c, .3f) },
        new[] { 0f, .27f, .55f, .8f, 1f }, SKShaderTileMode.Clamp);

    static SKShader LinY(float y0, float y1, SKColor a, SKColor b) =>
        SKShader.CreateLinearGradient(new SKPoint(0, y0), new SKPoint(0, y1), new[] { a, b }, null, SKShaderTileMode.Clamp);

    static SKPaint FillP(SKShader sh) => new() { IsAntialias = true, Shader = sh };
    static SKPaint FillP(SKColor c) => new() { IsAntialias = true, Color = c };
    static SKPaint StrokeP(SKColor c, float w) => new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w, Color = c, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };

    static void Part(SKCanvas c, SKPath p, SKShader sh, SKColor line, float w = 1.5f)
    {
        using (sh) using (var f = FillP(sh)) c.DrawPath(p, f);
        using var s = StrokeP(line, w);
        c.DrawPath(p, s);
    }
    static void Part(SKCanvas c, SKPath p, SKColor col, float x0, float x1, float hi = 1f) => Part(c, p, Cyl(x0, x1, col, hi), Line(col));

    static SKPath RR(float l, float t, float r, float b, float rad) { var p = new SKPath(); p.AddRoundRect(new SKRect(l, t, r, b), rad, rad); return p; }
    static SKPath Poly(params float[] xy)
    {
        var p = new SKPath();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        p.Close();
        return p;
    }
    /// <summary>Trapezoid with half-width w0 at y0 and w1 at y1.</summary>
    static SKPath Trap(float y0, float w0, float y1, float w1) => Poly(-w0, y0, w0, y0, w1, y1, -w1, y1);

    /// <summary>Thin gloss line along the body.</summary>
    static void Gloss(SKCanvas c, float x, float y0, float y1, float w = 2f, byte a = 150)
    {
        using var p = StrokeP(new SKColor(255, 255, 255, a), w);
        c.DrawLine(x, y0, x, y1, p);
    }

    /// <summary>Holds the tool diagonally: local +y (the tip) points to the bottom left. Local x is 1.2× wider so the bodies look full
    /// (round details compensate for this with <see cref="Dot"/>).</summary>
    static void Diag(SKCanvas c, float cx, float cy, float deg = 45) { c.Translate(cx, cy); c.RotateDegrees(deg); c.Scale(DX, DY); }
    const float DX = 1.2f, DY = .97f;
    /// <summary>Circle path that looks round on screen inside Diag.</summary>
    static SKPath Dot(float x, float y, float r) { var p = new SKPath(); p.AddOval(new SKRect(x - r / DX, y - r / DY, x + r / DX, y + r / DY)); return p; }

    /// <summary>Brush pictures are fitted into this box (leaving room at the edges for the outline and shadow).</summary>
    const float BoxW = 64, BoxH = 62, BoxCY = 35;

    // ───────────────────────── brushes / tools ─────────────────────────

    static readonly SKColor Silver = H(0xC4CCD7);
    static readonly SKColor Bristle = H(0xF3E1B8);

    public static SKBitmap RenderBrush(string key)
    {
        Action<SKCanvas> draw = key switch
        {
            "Marker" => Marker, "Calligraphy" => FountainPen, "Oil" => OilBrush, "Watercolor" => WaterBrush, "Brush" => RoundBrush,
            "Pencil" => Pencil, "Eraser" => Eraser, "Pastel" => Crayon, "Spray" => SprayCan, "Fill" => Bucket, _ => null
        };
        if (draw == null) return null;
        // 1) measure the bounding box on a large probe canvas
        const int P = 160; const float off = (P - S) / 2f;
        SKRectI r;
        using (var probe = Pix.New(P, P))
        {
            using (var c = new SKCanvas(probe)) { c.Translate(off, off); draw(c); }
            r = Bounds(probe);
        }
        if (r.IsEmpty) return null;
        // 2) redraw as vectors: fit into the box with a uniform scale and center it (no blurry resampling)
        float k = MathF.Min(BoxW / r.Width, BoxH / r.Height);
        var art = Pix.New(S, S);
        using (var c = new SKCanvas(art))
        {
            c.Translate(S / 2f, BoxCY);
            c.Scale(k);
            c.Translate(-(r.Left + r.Right) / 2f + off, -(r.Top + r.Bottom) / 2f + off);
            draw(c);
        }
        return Finish(art, false);
    }

    static void Marker(SKCanvas c)
    {
        Diag(c, 36, 36);
        var blue = H(0x2C7DF7); var cap = H(0x1F5FD8);
        Part(c, RR(-8, -30, 8, 15, 3), blue, -8, 8);
        Gloss(c, -4.6f, -18, 11);
        // cap posted on the back
        Part(c, RR(-9.4f, -38, 9.4f, -19, 6), cap, -9.4f, 9.4f);
        Part(c, RR(-9.8f, -22, 9.8f, -18, 1.5f), Lt(cap, .25f), -9.8f, 9.8f);
        Gloss(c, -5.4f, -34, -24, 2f, 130);
        // label
        using (var lab = RR(-8, -12, 8, 5, 0)) Part(c, lab, Cyl(-8, 8, H(0xF4F7FB), .4f), Line(blue), 1.2f);
        using (var st = FillP(Lt(blue, .1f))) c.DrawRect(new SKRect(-8, -8.5f, 8, -6.5f), st);
        // neck + tip
        Part(c, RR(-7.4f, 14, 7.4f, 20, 1.8f), H(0x3A4152), -7.4f, 7.4f);
        Part(c, Trap(19.5f, 6.2f, 26, 4.2f), H(0xCBD1DA), -6.2f, 6.2f);
        var ink = H(0x1E6BEA);
        Part(c, Poly(-4.2f, 25.5f, 4.2f, 25.5f, 4.2f, 31, -4.2f, 37.5f), ink, -4.2f, 4.2f);
        using var face = FillP(Lt(ink, .35f));
        using var fp = Poly(-4.2f, 37.5f, 4.2f, 31, 2.6f, 31.6f, -3.0f, 35.9f);
        c.DrawPath(fp, face);
    }

    static void FountainPen(SKCanvas c)
    {
        Diag(c, 36, 36);
        var body = H(0x3E4FA8); var gold = H(0xF4B930);
        Part(c, RR(-7.4f, -38.5f, 7.4f, -28, 5.5f), Dk(body, .15f), -7.4f, 7.4f);
        Part(c, RR(-7.6f, -30, 7.6f, 6, 2.5f), body, -7.6f, 7.6f, 1.6f);
        Gloss(c, -4.4f, -26, 2, 2.2f, 120);
        Part(c, RR(-8, -31, 8, -27.5f, 1), gold, -8, 8);
        Part(c, RR(-8, 2.5f, 8, 6.5f, 1), gold, -8, 8);
        // clip
        Part(c, RR(-11, -31, -7.4f, -9, 1.8f), gold, -11, -7.4f);
        using (var ball = Dot(-9.2f, -10, 2.6f)) Part(c, ball, gold, -11.6f, -6.8f);
        // grip
        Part(c, Trap(6, 6.6f, 15, 5.2f), H(0x161925), -6.6f, 6.6f, 1.4f);
        // nib
        var nib = new SKPath();
        nib.MoveTo(-6.2f, 13); nib.CubicTo(-6.6f, 22, -2.6f, 30, 0, 38.5f); nib.CubicTo(2.6f, 30, 6.6f, 22, 6.2f, 13); nib.Close();
        Part(c, nib, Cyl(-6.6f, 6.6f, gold, 1.3f), Line(gold));
        using var slit = StrokeP(H(0x8A5A06), 1.3f);
        c.DrawLine(0, 24, 0, 37.2f, slit);
        using var hole = FillP(H(0x8A5A06));
        using var hp = Dot(0, 22.5f, 1.9f);
        c.DrawPath(hp, hole);
    }

    static void OilBrush(SKCanvas c)
    {
        Diag(c, 36, 36);
        var wood = H(0xD8964F);
        var h = new SKPath();
        h.MoveTo(-3.3f, -35.5f); h.QuadTo(0, -40.5f, 3.3f, -35.5f); h.LineTo(6, 1); h.LineTo(-6, 1); h.Close();
        Part(c, h, wood, -6, 6);
        Gloss(c, -2.6f, -32, -3, 1.8f, 120);
        Part(c, Poly(-6.2f, 0, 6.2f, 0, 9, 16.5f, -9, 16.5f), Silver, -9, 9, 1.2f);
        using (var cr = StrokeP(Dk(Silver, .35f), 1.1f)) { c.DrawLine(-6.6f, 3.5f, 6.6f, 3.5f, cr); c.DrawLine(-7, 6.3f, 7, 6.3f, cr); }
        var br = new SKPath();
        br.MoveTo(-9, 15.5f); br.LineTo(9, 15.5f); br.LineTo(9.4f, 30); br.QuadTo(9.4f, 35, 5.5f, 35); br.LineTo(-5.5f, 35); br.QuadTo(-9.4f, 35, -9.4f, 30); br.Close();
        Part(c, br, Bristle, -9.4f, 9.4f, .5f);
        using (var bl = StrokeP(Dk(Bristle, .22f), 1f)) { c.DrawLine(-4.5f, 17, -4.8f, 23, bl); c.DrawLine(0, 17, 0, 23, bl); c.DrawLine(4.5f, 17, 4.8f, 23, bl); }
        // orange paint
        c.Save();
        c.ClipPath(br, SKClipOperation.Intersect, true);
        var paint = H(0xFF7417);
        var pp = new SKPath();
        pp.MoveTo(-10, 24); pp.CubicTo(-6, 21, -3, 27.5f, 0, 24.5f); pp.CubicTo(3, 21.5f, 6, 27, 10, 23); pp.LineTo(10, 36); pp.LineTo(-10, 36); pp.Close();
        Part(c, pp, Cyl(-9.4f, 9.4f, paint, 1.2f), Line(paint), 1.2f);
        c.Restore();
        using (var o = StrokeP(Line(Bristle), 1.5f)) c.DrawPath(br, o);
        Gloss(c, -5.5f, 27, 31.5f, 2f, 170);
    }

    static void WaterBrush(SKCanvas c)
    {
        c.Save();
        Diag(c, 39, 33);
        var dark = H(0x7A2442);
        var h = new SKPath();
        h.MoveTo(-2.8f, -35); h.QuadTo(0, -40, 2.8f, -35); h.LineTo(4.4f, 4); h.LineTo(-4.4f, 4); h.Close();
        Part(c, h, dark, -4.4f, 4.4f, 1.6f);
        Gloss(c, -1.7f, -31, 0, 1.5f, 140);
        Part(c, Trap(3.5f, 4.3f, 13, 4.9f), Silver, -4.9f, 4.9f, 1.2f);
        using (var cr = StrokeP(Dk(Silver, .35f), 1f)) c.DrawLine(-4.5f, 6.5f, 4.5f, 6.5f, cr);
        var br = new SKPath();
        br.MoveTo(-4.9f, 12); br.CubicTo(-7.2f, 18, -7, 25, -3.8f, 30); br.QuadTo(-1.2f, 34, 0, 38); br.QuadTo(1.2f, 34, 3.8f, 30); br.CubicTo(7, 25, 7.2f, 18, 4.9f, 12); br.Close();
        Part(c, br, Bristle, -7.2f, 7.2f, .5f);
        c.Save();
        c.ClipPath(br, SKClipOperation.Intersect, true);
        var blue = H(0x2D8BFF);
        var pp = new SKPath();
        pp.MoveTo(-8, 22); pp.CubicTo(-4, 19, -2, 24.5f, 1, 22); pp.CubicTo(3.5f, 20, 6, 23.5f, 8, 21); pp.LineTo(8, 40); pp.LineTo(-8, 40); pp.Close();
        Part(c, pp, Cyl(-7.2f, 7.2f, blue, 1.2f), Line(blue), 1.1f);
        c.Restore();
        using (var o = StrokeP(Line(Bristle), 1.5f)) c.DrawPath(br, o);
        Gloss(c, -3.6f, 24.5f, 28.5f, 1.8f, 170);
        c.Restore();
        // drop
        var d = new SKPath();
        d.MoveTo(11.5f, 58.5f); d.CubicTo(12.5f, 61, 15.8f, 63.5f, 15.8f, 66); d.ArcTo(new SKRect(7.2f, 61.7f, 15.8f, 70.3f), 0, 180, false); d.CubicTo(7.2f, 63.5f, 10.5f, 61, 11.5f, 58.5f); d.Close();
        Part(c, d, LinY(59, 70, Lt(H(0x2D8BFF), .25f), Dk(H(0x2D8BFF), .1f)), Line(H(0x2D8BFF)), 1.3f);
        using var hl = FillP(new SKColor(255, 255, 255, 190));
        c.DrawCircle(9.9f, 65.2f, 1.3f, hl);
    }

    static void RoundBrush(SKCanvas c)
    {
        Diag(c, 36, 36);
        var green = H(0x1FB36A);
        var h = new SKPath();
        h.MoveTo(-3.4f, -36); h.QuadTo(0, -41, 3.4f, -36); h.CubicTo(4.6f, -20, 6.4f, -6, 5.6f, 1); h.LineTo(-5.6f, 1); h.CubicTo(-6.4f, -6, -4.6f, -20, -3.4f, -36); h.Close();
        Part(c, h, green, -6.4f, 6.4f, 1.3f);
        Gloss(c, -3, -31, -4, 2f, 140);
        Part(c, Trap(0, 5.8f, 12, 6.2f), Silver, -6.2f, 6.2f, 1.2f);
        using (var cr = StrokeP(Dk(Silver, .35f), 1.1f)) { c.DrawLine(-6, 3.3f, 6, 3.3f, cr); c.DrawLine(-6.1f, 5.9f, 6.1f, 5.9f, cr); }
        var br = new SKPath();
        br.MoveTo(-6.2f, 11); br.CubicTo(-9.4f, 17, -9.2f, 25, -5.6f, 30.5f); br.QuadTo(-2.4f, 35.5f, 0, 37.5f); br.QuadTo(2.4f, 35.5f, 5.6f, 30.5f); br.CubicTo(9.2f, 25, 9.4f, 17, 6.2f, 11); br.Close();
        Part(c, br, Bristle, -9.4f, 9.4f, .5f);
        c.Save();
        c.ClipPath(br, SKClipOperation.Intersect, true);
        var pp = new SKPath();
        pp.MoveTo(-10, 23); pp.CubicTo(-6, 19.5f, -3, 25.5f, 0, 23); pp.CubicTo(3, 20.5f, 6, 25, 10, 21.5f); pp.LineTo(10, 40); pp.LineTo(-10, 40); pp.Close();
        Part(c, pp, Cyl(-9.4f, 9.4f, H(0x22C27A), 1.2f), Line(green), 1.1f);
        c.Restore();
        using (var o = StrokeP(Line(Bristle), 1.5f)) c.DrawPath(br, o);
        Gloss(c, -5, 25.5f, 29.5f, 2f, 170);
    }

    static void Pencil(SKCanvas c)
    {
        Diag(c, 36, 36);
        // eraser + metal ferrule
        Part(c, RR(-7.6f, -38.5f, 7.6f, -27, 4.5f), H(0xF58CAF), -7.6f, 7.6f);
        Part(c, RR(-8.2f, -30, 8.2f, -20.5f, 1), Silver, -8.2f, 8.2f, 1.2f);
        using (var cr = StrokeP(Dk(Silver, .32f), 1f)) { c.DrawLine(-8, -27, 8, -27, cr); c.DrawLine(-8, -23.6f, 8, -23.6f, cr); }
        // wooden cone + graphite
        Part(c, Trap(15, 8, 32.5f, 2.9f), H(0xF6D2A0), -8, 8, .7f);
        var lead = new SKPath();
        lead.MoveTo(-3.1f, 32); lead.LineTo(3.1f, 32); lead.LineTo(0.5f, 38.2f); lead.QuadTo(0, 39, -0.5f, 38.2f); lead.Close();
        Part(c, lead, H(0x3B4252), -3.1f, 3.1f);
        // hexagonal body: three faces, wavy end
        var b = new SKPath();
        b.MoveTo(-8, -21); b.LineTo(8, -21); b.LineTo(8, 16.5f);
        b.QuadTo(5.35f, 21.5f, 2.7f, 16.5f); b.QuadTo(0, 21.5f, -2.7f, 16.5f); b.QuadTo(-5.35f, 21.5f, -8, 16.5f); b.Close();
        c.Save();
        c.ClipPath(b, SKClipOperation.Intersect, true);
        using (var f1 = FillP(H(0xFFDE69))) c.DrawRect(-9, -22, 6.3f, 45, f1);
        using (var f2 = FillP(H(0xFFC21C))) c.DrawRect(-2.7f, -22, 5.4f, 45, f2);
        using (var f3 = FillP(H(0xEAA000))) c.DrawRect(2.7f, -22, 6.3f, 45, f3);
        using (var e = StrokeP(new SKColor(176, 110, 0, 120), 1f)) { c.DrawLine(-2.7f, -21, -2.7f, 19, e); c.DrawLine(2.7f, -21, 2.7f, 19, e); }
        c.Restore();
        using (var o = StrokeP(Line(H(0xE0A000)), 1.5f)) c.DrawPath(b, o);
        Gloss(c, -5.4f, -17, 13, 1.8f, 150);
    }

    static void Eraser(SKCanvas c)
    {
        var pink = H(0xFF86AC);
        c.Save();
        c.Translate(37, 34);
        c.RotateDegrees(-35);
        // side face (thickness)
        Part(c, RR(-27, -6, 27, 13, 6), LinY(-6, 13, Dk(pink, .12f), Dk(pink, .3f)), Line(pink));
        // top face
        Part(c, RR(-27, -13, 27, 6, 6), LinY(-13, 6, Lt(pink, .3f), pink), Line(pink));
        // cardboard sleeve
        var paper = H(0xF6F8FB);
        Part(c, RR(-3, -14.2f, 28.2f, 14.2f, 3.5f), LinY(-14, 14, paper, H(0xCDD5E1)), Line(H(0x8A96A8)), 1.4f);
        using (var sd = FillP(new SKColor(120, 135, 160, 70))) c.DrawRect(-3, 5.4f, 31.2f, 8.8f, sd);
        using (var st = FillP(H(0x3F7BF0))) c.DrawRect(7, -14.2f, 6, 28.4f, st);
        using (var st2 = FillP(Dk(H(0x3F7BF0), .2f))) c.DrawRect(7, 5.4f, 6, 8.8f, st2);
        // highlight
        using (var g = StrokeP(new SKColor(255, 255, 255, 170), 2f)) c.DrawLine(-22, -9.5f, -8, -9.5f, g);
        c.Restore();
        // crumbs: two big pieces so they don't look like sand at small size
        foreach (var (x, y, w, h, a) in new[] { (11.5f, 60.5f, 6.4f, 5f, 18f), (20f, 65.5f, 4.6f, 3.8f, -24f) })
        {
            c.Save();
            c.Translate(x, y); c.RotateDegrees(a);
            using var cp = RR(-w / 2, -h / 2, w / 2, h / 2, 1.6f);
            Part(c, cp, LinY(-h / 2, h / 2, Lt(pink, .15f), Dk(pink, .15f)), Line(pink), 1.2f);
            c.Restore();
        }
    }

    static void Crayon(SKCanvas c)
    {
        Diag(c, 36, 36);
        var wax = H(0xF24A4A); var wrap = H(0xD02C2C); var band = H(0x8E1B1B);
        // back end
        Part(c, RR(-8.2f, -37, 8.2f, -24, 2.5f), Dk(wax, .06f), -8.2f, 8.2f);
        // tip: a short cylinder coming out of the wrapper, then a sharp cone and a small flat nose
        Part(c, RR(-8.2f, 9, 8.2f, 17.5f, .8f), wax, -8.2f, 8.2f, 1.2f);
        var tip = Poly(-8.2f, 17, 8.2f, 17, 2.4f, 33.5f, -2.4f, 33.5f);
        Part(c, tip, wax, -8.2f, 8.2f, 1.2f);
        using (var sh = StrokeP(Dk(wax, .35f), 1.1f)) c.DrawLine(-8, 17.2f, 8, 17.2f, sh);
        using (var nose = FillP(Lt(wax, .5f))) c.DrawRect(-2.1f, 31.8f, 4.2f, 1.4f, nose);
        Gloss(c, -4.4f, 19.5f, 27.5f, 1.8f, 170);
        Gloss(c, -5f, 11.5f, 14.5f, 1.8f, 150);
        // paper wrapper (one shade darker than the tip) + thick dark bands
        Part(c, RR(-9.4f, -27.5f, 9.4f, 11, 1.5f), wrap, -9.4f, 9.4f, 1.1f);
        using (var bp = FillP(Cyl(-9.4f, 9.4f, band, .6f)))
        {
            c.DrawRect(-9.4f, -23.5f, 18.8f, 4.6f, bp);
            c.DrawRect(-9.4f, 3, 18.8f, 4.6f, bp);
        }
        // zigzag along the band edge
        using (var zz = StrokeP(band, 1.3f))
        {
            var z1 = new SKPath(); z1.MoveTo(-9, -17.2f);
            var z2 = new SKPath(); z2.MoveTo(-9, 1.2f);
            for (int i = 1; i <= 6; i++) { float x = -9 + i * 3f; z1.LineTo(x, i % 2 == 1 ? -15.2f : -17.2f); z2.LineTo(x, i % 2 == 1 ? -.8f : 1.2f); }
            c.DrawPath(z1, zz); c.DrawPath(z2, zz);
        }
        Gloss(c, -6.6f, -26, 9, 1.6f, 110);
        using (var o = StrokeP(Line(wrap), 1.1f)) c.DrawRoundRect(-9.4f, -27.5f, 18.8f, 38.5f, 1.5f, 1.5f, o);
    }

    static void SprayCan(SKCanvas c)
    {
        c.Save();
        c.Translate(44, 40);
        c.RotateDegrees(-14);
        var orange = H(0xFF8A1E);
        // shoulder dome
        var dome = new SKPath();
        dome.MoveTo(-13, -8); dome.CubicTo(-13, -17, -6.5f, -21.5f, 0, -21.5f); dome.CubicTo(6.5f, -21.5f, 13, -17, 13, -8); dome.Close();
        Part(c, dome, Silver, -13, 13, 1.3f);
        Part(c, RR(-4.6f, -24, 4.6f, -20, 1), Dk(Silver, .1f), -4.6f, 4.6f);
        // nozzle cap
        Part(c, RR(-6, -32, 6, -23, 2.4f), H(0xF6F7FA), -6, 6, .5f);
        using (var hole = FillP(H(0x30364A))) c.DrawCircle(-6, -27.6f, 1.8f, hole);
        // body
        Part(c, RR(-13, -10, 13, 27, 4), orange, -13, 13, 1.2f);
        Part(c, RR(-13.4f, -11.5f, 13.4f, -7.5f, 2), Silver, -13.4f, 13.4f);
        Part(c, RR(-12.8f, 24, 12.8f, 29.5f, 2.6f), Silver, -12.8f, 12.8f);
        using (var lab = FillP(Cyl(-13, 13, H(0xFFF6EC), .3f))) c.DrawRect(-13, 1, 26, 13, lab);
        var sw = new SKPath();
        sw.MoveTo(-13, 10); sw.CubicTo(-6, 4, 2, 12, 13, 5); sw.LineTo(13, 9); sw.CubicTo(2, 16, -6, 8, -13, 14); sw.Close();
        using (var swp = FillP(Cyl(-13, 13, orange, 1))) c.DrawPath(sw, swp);
        using (var o = StrokeP(Line(orange), 1.5f)) c.DrawRoundRect(-13, -10, 26, 37, 4, 4, o);
        Gloss(c, -8, -4, 21, 2.2f, 150);
        // mist: a cone widening from the nozzle; droplets get bigger and more transparent further away
        // (a soft cloud behind was tried: the outline turns it into a gray smudge)
        var noz = new SKPoint(-7.4f, -27.6f);
        float dl = MathF.Sqrt(1 + .34f * .34f);
        var dir = new SKPoint(-1 / dl, -.34f / dl); var nrm = new SKPoint(-dir.Y, dir.X);
        SKPoint At(float d, float o) => new(noz.X + dir.X * d + nrm.X * o, noz.Y + dir.Y * d + nrm.Y * o);
        (float d, float o, float r, byte a)[] mist =
        {
            (5.4f, .4f, 1.9f, 255),
            (12f, -4.2f, 2.3f, 235), (13.8f, 5.2f, 2.2f, 215),
            (20.4f, -10.2f, 2.7f, 190), (23f, 1.6f, 3f, 175), (19.6f, 12f, 2.6f, 165),
        };
        foreach (var m in mist)
        {
            using var mp = FillP(Lt(orange, .12f).WithAlpha(m.a));
            c.DrawCircle(At(m.d, m.o), m.r, mp);
        }
        c.Restore();
    }

    /// <summary>Smooth, irregular closed path through points around an ellipse, with the radius varied by j[i].</summary>
    static SKPath Blob(float cx, float cy, float rx, float ry, params float[] j)
    {
        int n = j.Length;
        var pts = new SKPoint[n];
        for (int i = 0; i < n; i++)
        {
            float a = MathF.PI * 2 * i / n;
            pts[i] = new SKPoint(cx + MathF.Cos(a) * rx * j[i], cy + MathF.Sin(a) * ry * j[i]);
        }
        SKPoint Mid(int i) { var a = pts[(i + n) % n]; var b = pts[(i + 1) % n]; return new SKPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2); }
        var p = new SKPath();
        p.MoveTo(Mid(-1));
        for (int i = 0; i < n; i++) p.QuadTo(pts[i], Mid(i));
        p.Close();
        return p;
    }

    static void Bucket(SKCanvas c)
    {
        var teal = H(0x11A99A); var paint = H(0x2FD3C1);
        const float bx = 46, by = 25, deg = -55;
        float ca = MathF.Cos(deg * MathF.PI / 180), sa = MathF.Sin(deg * MathF.PI / 180);
        SKPoint Map(float x, float y) => new(bx + x * ca - y * sa, by + x * sa + y * ca);
        c.Save();
        c.Translate(bx, by);
        c.RotateDegrees(deg);
        // handle (behind): attached to the two lugs
        using (var hd = StrokeP(H(0x4E5768), 2.4f))
        {
            var hp = new SKPath(); hp.MoveTo(-15.4f, -9.5f); hp.CubicTo(-17, -36, 17, -36, 15.4f, -9.5f);
            c.DrawPath(hp, hd);
        }
        var body = new SKPath();
        body.MoveTo(-15, -13); body.LineTo(-11.2f, 15); body.ArcTo(new SKRect(-11.2f, 11, 11.2f, 19), 180, -180, false); body.LineTo(15, -13); body.Close();
        Part(c, body, teal, -15, 15, 1.2f);
        // band
        c.Save();
        c.ClipPath(body, SKClipOperation.Intersect, true);
        var band = new SKPath();
        band.MoveTo(-16, -1); band.QuadTo(0, 4.5f, 16, -1); band.LineTo(16, 5); band.QuadTo(0, 10.5f, -16, 5); band.Close();
        using (var bp = FillP(Cyl(-15, 15, H(0xF3FBFA), .3f))) c.DrawPath(band, bp);
        c.Restore();
        using (var o = StrokeP(Line(teal), 1.5f)) c.DrawPath(body, o);
        Gloss(c, -10.5f, -8, 9, 2f, 140);
        // lugs
        foreach (var lx in new[] { -15.4f, 15.4f })
            using (var lug = new SKPath()) { lug.AddCircle(lx, -9.5f, 2.4f); Part(c, lug, H(0x8C96A8), lx - 2.4f, lx + 2.4f); }
        // mouth
        using (var inner = FillP(Dk(teal, .35f))) c.DrawOval(0, -13, 15, 4.8f, inner);
        using (var pf = FillP(LinY(-17, -9, Lt(paint, .25f), paint))) c.DrawOval(-0.8f, -12.2f, 12.6f, 3.4f, pf);
        using (var rim = StrokeP(Lt(teal, .35f), 2f)) c.DrawOval(0, -13, 15, 4.8f, rim);
        using (var rim2 = StrokeP(Line(teal), 1f)) c.DrawOval(0, -13, 16, 5.8f, rim2);
        c.Restore();
        // thin paint curling out of the mouth and a flat puddle shifted to the left
        var L = Map(-15.6f, -12.5f);
        float bottom = 60.5f;
        var s = new SKPath();
        s.MoveTo(L.X + 2.5f, L.Y - 3.5f);
        s.CubicTo(L.X - 4.5f, L.Y - 3, L.X - 9.5f, L.Y + 7, L.X - 9.2f, bottom);
        s.LineTo(L.X - 5.4f, bottom);
        s.CubicTo(L.X - 5.4f, L.Y + 9, L.X - 2.5f, L.Y + 2.5f, L.X + 3, L.Y + 1.2f);
        s.Close();
        using var pud = Blob(L.X - 10, bottom + 1.5f, 15.5f, 4.6f, 1f, 1.08f, .92f, 1.06f, .95f, 1.04f, .9f, 1.1f, .96f, 1.02f);
        using var u = new SKPath();
        pud.Op(s, SKPathOp.Union, u);
        Part(c, u, SKShader.CreateLinearGradient(new SKPoint(L.X - 22, 0), new SKPoint(L.X + 6, 0),
            new[] { Lt(paint, .3f), paint, Dk(paint, .14f) }, null, SKShaderTileMode.Clamp), Line(teal), 1.4f);
        using var g = StrokeP(new SKColor(255, 255, 255, 180), 1.6f);
        var hl = new SKPath(); hl.MoveTo(L.X - 1.5f, L.Y - .5f); hl.QuadTo(L.X - 6.6f, L.Y + 4, L.X - 7.6f, bottom - 6);
        c.DrawPath(hl, g);
        c.DrawLine(L.X - 19, bottom, L.X - 13.5f, bottom - 1.5f, g);
    }

    // ───────────────────────── 3D solids (small ray marcher) ─────────────────────────

    static readonly SKColor SDark = H(0x1262C8), SMid = H(0x309EFA), SLight = H(0x9EDBFF);

    public static SKBitmap RenderSolid(string kind)
    {
        Func<Vector3, float> sdf;
        float yaw = 32, pitch = 24, scale = 25;
        switch (kind)
        {
            case "cube": sdf = p => SdBox(p, new Vector3(.62f), .07f); scale = 23; break;
            case "sphere": sdf = p => p.Length() - .92f; break;
            case "hemisphere": sdf = p => { p.Y += .38f; return MathF.Max(p.Length() - 1.0f, -p.Y); }; pitch = 30; break;
            case "cone": sdf = p => { p.Y -= .85f; return SdCone(p, .82f, 1.7f); }; pitch = 20; break;
            case "pyramid": sdf = p => SdPyr(p, .88f, 1.95f); yaw = 24; pitch = 20; break;
            case "cylinder": sdf = p => SdCyl(p, .74f, .72f, .06f); pitch = 26; break;
            case "capsule": sdf = p => SdCapsule(RotZ(p, -24), .56f, .52f); pitch = 18; break;
            case "torus": sdf = p => { var q = new Vector2(new Vector2(p.X, p.Z).Length() - .7f, p.Y); return q.Length() - .33f; }; pitch = 40; scale = 26; break;
            default: return null;
        }
        float cy = MathF.Cos(yaw * MathF.PI / 180), sy = MathF.Sin(yaw * MathF.PI / 180);
        float cp = MathF.Cos(pitch * MathF.PI / 180), sp = MathF.Sin(pitch * MathF.PI / 180);
        // from camera space to object space: first pitch (x axis), then yaw (y axis).
        // a ray along +z becomes (0, -sin, cos) in object space: the camera looks down at the object.
        float Scene(Vector3 q)
        {
            var a = new Vector3(q.X, q.Y * cp - q.Z * sp, q.Y * sp + q.Z * cp);
            var b = new Vector3(a.X * cy - a.Z * sy, a.Y, a.X * sy + a.Z * cy);
            return sdf(b);
        }
        var L = Vector3.Normalize(new Vector3(-.35f, .85f, -.4f));
        var V = new Vector3(0, 0, -1);
        var Hh = Vector3.Normalize(L + V);
        // first measure the on-screen area with a coarse pass; scale by area so flat objects don't end up small,
        // but the longest side must still not exceed FitMax
        using (var probe = Raster(1))
        {
            var r = Bounds(probe);
            float area = Coverage(probe);
            if (r.Width > 0 && area > 0)
                scale *= MathF.Min(FitArea / MathF.Sqrt(area), FitMax / MathF.Max(r.Width, r.Height));
        }
        return Finish(Raster(4), true);

        SKBitmap Raster(int N)
        {
        var bmp = Pix.New(S, S);
        unsafe
        {
            byte* px = (byte*)bmp.GetPixels();
            int rs = bmp.RowBytes;
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float ar = 0, ag = 0, ab = 0, cov = 0;
                    for (int j = 0; j < N; j++)
                        for (int i = 0; i < N; i++)
                        {
                            float wx = (x + (i + .5f) / N - S / 2f) / scale, wy = -(y + (j + .5f) / N - S / 2f) / scale;
                            float t = 0; bool hit = false; Vector3 p = default;
                            for (int k = 0; k < 160; k++)
                            {
                                p = new Vector3(wx, wy, -4 + t);
                                float d = Scene(p);
                                if (d < .0012f) { hit = true; break; }
                                t += d * .9f;
                                if (t > 8) break;
                            }
                            if (!hit) continue;
                            const float e = .0015f;
                            var n = Vector3.Normalize(new Vector3(
                                Scene(p + new Vector3(e, 0, 0)) - Scene(p - new Vector3(e, 0, 0)),
                                Scene(p + new Vector3(0, e, 0)) - Scene(p - new Vector3(0, e, 0)),
                                Scene(p + new Vector3(0, 0, e)) - Scene(p - new Vector3(0, 0, e))));
                            float ndl = Vector3.Dot(n, L);
                            // a somewhat hard mapping so the top stays light, the left side medium and the right side dark
                            float w = Math.Clamp(ndl * .55f + .45f, 0, 1);
                            w = w * w * (3 - 2 * w);
                            SKColor col = w < .5f ? Mix(SDark, SMid, w / .5f) : Mix(SMid, SLight, (w - .5f) / .5f);
                            float facing = Math.Clamp(Vector3.Dot(n, V), 0, 1);
                            float rim = .8f + .2f * MathF.Min(1, facing * 2.2f);
                            float spec = MathF.Pow(MathF.Max(0, Vector3.Dot(n, Hh)), 36) * .4f;
                            // slight sky reflection from below: so faces in shadow don't get muddy
                            float sky = MathF.Max(0, -n.Y) * .06f;
                            ar += Math.Clamp(col.Red / 255f * rim + spec + sky * .4f, 0, 1);
                            ag += Math.Clamp(col.Green / 255f * rim + spec + sky * .6f, 0, 1);
                            ab += Math.Clamp(col.Blue / 255f * rim + spec + sky, 0, 1);
                            cov++;
                        }
                    if (cov == 0) continue;
                    float a = cov / (N * N);
                    byte* o = px + y * rs + x * 4;
                    // premultiplied BGRA
                    o[0] = (byte)(ab / (N * N) * 255 + .5f);
                    o[1] = (byte)(ag / (N * N) * 255 + .5f);
                    o[2] = (byte)(ar / (N * N) * 255 + .5f);
                    o[3] = (byte)(a * 255 + .5f);
                }
        }
        return bmp;
        }
    }

    const float FitArea = 47, FitMax = 57;

    static unsafe float Coverage(SKBitmap b)
    {
        float sum = 0;
        byte* px = (byte*)b.GetPixels();
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                sum += px[y * b.RowBytes + x * 4 + 3] / 255f;
        return sum;
    }

    static unsafe SKRectI Bounds(SKBitmap b)
    {
        int minX = b.Width, minY = b.Height, maxX = -1, maxY = -1;
        byte* px = (byte*)b.GetPixels();
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                if (px[y * b.RowBytes + x * 4 + 3] > 10) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
        return maxX < 0 ? SKRectI.Empty : new SKRectI(minX, minY, maxX + 1, maxY + 1);
    }

    static Vector3 RotZ(Vector3 p, float deg)
    {
        float c = MathF.Cos(deg * MathF.PI / 180), s = MathF.Sin(deg * MathF.PI / 180);
        return new Vector3(p.X * c - p.Y * s, p.X * s + p.Y * c, p.Z);
    }

    static float SdBox(Vector3 p, Vector3 b, float r)
    {
        var q = Vector3.Abs(p) - b + new Vector3(r);
        return Vector3.Max(q, Vector3.Zero).Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0) - r;
    }

    static float SdCyl(Vector3 p, float r, float h, float rr)
    {
        var d = new Vector2(new Vector2(p.X, p.Z).Length() - r + rr, MathF.Abs(p.Y) - h + rr);
        return MathF.Min(MathF.Max(d.X, d.Y), 0) + Vector2.Max(d, Vector2.Zero).Length() - rr;
    }

    static float SdCapsule(Vector3 p, float h, float r)
    {
        p.Y -= Math.Clamp(p.Y, -h, h);
        return p.Length() - r;
    }

    /// <summary>Apex at the origin, base at y=-h, base radius rb.</summary>
    static float SdCone(Vector3 p, float rb, float h)
    {
        var q = new Vector2(rb, -h);
        var w = new Vector2(new Vector2(p.X, p.Z).Length(), p.Y);
        var a = w - q * Math.Clamp(Vector2.Dot(w, q) / Vector2.Dot(q, q), 0, 1);
        var b = w - q * new Vector2(Math.Clamp(w.X / q.X, 0, 1), 1);
        float k = MathF.Sign(q.Y);
        float d = MathF.Min(Vector2.Dot(a, a), Vector2.Dot(b, b));
        float s = MathF.Max(k * (w.X * q.Y - w.Y * q.X), k * (w.Y - q.Y));
        return MathF.Sqrt(d) * MathF.Sign(s);
    }

    /// <summary>Square-based pyramid: base half-side a, height ht, centered at the origin (intersection of planes).</summary>
    static float SdPyr(Vector3 p, float a, float ht)
    {
        float y0 = -ht * .45f, apex = y0 + ht;
        float len = MathF.Sqrt(ht * ht + a * a), nx = ht / len, ny = a / len;
        float qx = MathF.Abs(p.X), qz = MathF.Abs(p.Z), qy = p.Y - apex;
        float d = MathF.Max(nx * qx + ny * qy, nx * qz + ny * qy);
        return MathF.Max(d, y0 - p.Y);
    }

    // ───────────────────────── post-processing ─────────────────────────

    static readonly SKColor Edge = new(16, 22, 44, 120);

    /// <summary>Adds a thin dark outline and a soft shadow underneath (so it reads on light, dark and blue backgrounds);
    /// if center is set, first centers the image with a whole-pixel shift (1 px higher to leave room for the shadow).</summary>
    static SKBitmap Finish(SKBitmap art, bool center)
    {
        int dx = 0, dy = 0;
        if (center)
        {
            var r = Bounds(art);
            if (!r.IsEmpty)
            {
                dx = (int)MathF.Round((S - r.Left - r.Right) / 2f);
                dy = (int)MathF.Round((2 * BoxCY - r.Top - r.Bottom) / 2f);
            }
        }
        var outB = Pix.New(S, S);
        using (var c = new SKCanvas(outB))
        using (var img = SKImage.FromBitmap(art))
        {
            using (var sh = new SKPaint { ImageFilter = SKImageFilter.CreateDropShadowOnly(0, 2.2f, 1.8f, 1.8f, new SKColor(10, 16, 40, 70)) })
                c.DrawImage(img, dx, dy, sh);
            // 1 px outer outline: dilating with a square kernel made small round shapes look angular; instead,
            // dark copies of the image shifted in 8 directions are merged in one layer and drawn semi-transparent
            using (var layer = new SKPaint { Color = SKColors.Black.WithAlpha(Edge.Alpha) })
            using (var tint = new SKPaint { ColorFilter = SKColorFilter.CreateBlendMode(Edge.WithAlpha(255), SKBlendMode.SrcIn), FilterQuality = SKFilterQuality.Low })
            {
                c.SaveLayer(layer);
                for (int i = 0; i < 8; i++)
                {
                    float an = i * MathF.PI / 4;
                    c.DrawImage(img, dx + MathF.Cos(an), dy + MathF.Sin(an), tint);
                }
                c.Restore();
            }
            c.DrawImage(img, dx, dy);
        }
        art.Dispose();
        return outB;
    }

}
