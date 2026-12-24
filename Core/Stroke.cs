using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Painter;

public enum BrushKind { Brush, Airbrush, Blender, WetPaint, Watercolor, Ink, Marker, Pencil, Eraser }

public static class BrushDefs
{
    /// <summary>Order in the tool strip (Fill is added separately). The round brush is the basic one: first, and the default.</summary>
    public static readonly BrushKind[] All = { BrushKind.Brush, BrushKind.Airbrush, BrushKind.Blender, BrushKind.WetPaint, BrushKind.Watercolor, BrushKind.Ink, BrushKind.Marker, BrushKind.Pencil, BrushKind.Eraser };
    public static string Name(BrushKind k) => k switch
    {
        BrushKind.Brush => Loc.T("brush.round"), BrushKind.Airbrush => Loc.T("brush.airbrush"), BrushKind.Blender => Loc.T("brush.blender"),
        BrushKind.WetPaint => Loc.T("brush.wet"), BrushKind.Watercolor => Loc.T("brush.watercolor"), BrushKind.Ink => Loc.T("brush.ink"),
        BrushKind.Marker => Loc.T("brush.marker"), BrushKind.Pencil => Loc.T("brush.pencil"), _ => Loc.T("brush.eraser")
    };
    /// <summary>One line on what the brush is for (null for the ones everybody knows).</summary>
    public static string Tip(BrushKind k) => k switch
    {
        BrushKind.Airbrush => Loc.T("brush.airbrush_tip"), BrushKind.Blender => Loc.T("brush.blender_tip"), BrushKind.WetPaint => Loc.T("brush.wet_tip"),
        BrushKind.Ink => Loc.T("brush.ink_tip"), BrushKind.Marker => Loc.T("brush.marker_tip"), BrushKind.Watercolor => Loc.T("brush.watercolor_tip"), _ => null
    };
    public static float DefSize(BrushKind k) => k switch
    {
        BrushKind.Brush => 16, BrushKind.Airbrush => 80, BrushKind.Blender => 70, BrushKind.WetPaint => 36, BrushKind.Watercolor => 44,
        BrushKind.Ink => 14, BrushKind.Marker => 28, BrushKind.Pencil => 5, _ => 30
    };
    public static float DefOpacity(BrushKind k) => k switch { BrushKind.Marker => 0.55f, BrushKind.Watercolor => 0.7f, BrushKind.Pencil => 0.85f, BrushKind.Blender => 0.7f, _ => 1f };
    /// <summary>Uses the chosen color (the blender only moves the colors that are already there, the eraser removes them).</summary>
    public static bool UsesColor(BrushKind k) => k is not (BrushKind.Blender or BrushKind.Eraser);
}

/// <summary>Smooth noise for the few places where a perfectly even surface would look like plastic (watercolor pools, graphite).</summary>
static class BrushTex
{
    static readonly float[] L64 = MakeL64();
    static float[] MakeL64() { var r = new Random(41); var v = new float[64 * 64]; for (int i = 0; i < v.Length; i++) v[i] = (float)r.NextDouble(); return v; }

    /// <summary>Smooth value noise (repeats after 64 units), 0..1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Noise(float x, float y)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0, Y = (int)fy0;
        float fx = x - fx0, fy = y - fy0;
        fx = fx * fx * fx * (fx * (fx * 6 - 15) + 10); fy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
        int x0 = X & 63, x1 = (X + 1) & 63, y0 = (Y & 63) << 6, y1 = ((Y + 1) & 63) << 6;
        float a = L64[y0 | x0], b = L64[y0 | x1], c = L64[y1 | x0], d = L64[y1 | x1];
        float top = a + (b - a) * fx, bot = c + (d - c) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>Rounding offsets (0..1, evenly spread, 64×64): soft gradients are rounded up or down pixel by pixel instead of showing bands.</summary>
    public static readonly float[] Dither = MakeDither();
    static float[] MakeDither()
    {
        var d = new float[64 * 64];
        for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) { double v = 0.06711056 * x + 0.00583715 * y; v -= Math.Floor(v); v *= 52.9829189; d[y * 64 + x] = (float)(v - Math.Floor(v)); }
        return d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float S(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// A brush stroke. The pixels from before the stroke are kept in 32×32 tiles (only touched tiles take memory) and every changed
/// pixel is worked out again from them, so a stroke never piles up rounding errors and undoes as one step. Three kinds of engine:
/// · line brushes (this file): the stroke is swept into a distance field, for each pixel the depth inside the brush shape (the deepest
///   wins). Overlaps within a stroke don't darken, there are no stamps, and fast movement leaves no gaps.
/// · airbrush (Stroke.Air.cs): the exact amount of paint a soft tip leaves along a line is added up.
/// · blender and wet paint (Stroke.Mix.cs): the brush picks up the colors under it and carries them along.
/// </summary>
public sealed unsafe partial class Stroke : IDisposable
{
    const int TS = 32, TSh = 5, TM = 31, TN = TS * TS;

    sealed class Tile
    {
        public byte[] Mem; // pinned array: the GC collects it, no leak
        public ushort* Key, Tail;
        public byte* Clip, Chg, C;
        public float* Dens;
        public uint* Pre;
        public int X0, Y0;
        public bool Dirty, HasTail;
        public MixCells Mix;
    }

    readonly Doc D; readonly Layer L; readonly BrushKind K;
    readonly float size, opacity; readonly SKColor color;
    readonly SKPath clip; readonly bool rectClip; readonly SKRectI bounds;
    readonly int W, H, TX, TY;
    readonly float hw, mulAmt;
    readonly int keySat; // a pixel that reached this depth no longer changes (shading is saturated)
    readonly Tile[] tiles;
    readonly List<Tile> touched = new(), dirtyList = new(), tailTiles = new();
    readonly int offPre, offKey, offTail, offDens, offClip, offChg, offC, tileBytes;
    SKBitmap clipBmp; SKCanvas clipCanvas; SKPaint clipPaint;
    readonly List<SKPoint> pts = new();
    SKPoint lastLocal, lastMid;
    readonly float ox, oy; // per-stroke noise offset
    readonly float cr, cg, cb;
    readonly float xa, xb, xc, ya, yb, yc; // layer → document (paper grain stays in document coordinates)
    SKRectI allDirty; bool ended;
    readonly SKMatrix toLocal;

    public SKPoint Last => pts.Count > 0 ? pts[^1] : default;

    bool Mixes => K is BrushKind.Blender or BrushKind.WetPaint;
    /// <summary>The line gets thinner towards both ends (the end follows the pointer while drawing).</summary>
    bool Tapers => K is BrushKind.Ink or BrushKind.Pencil;

    Stroke(Doc d, BrushKind k, SKColor col, float sz, float op)
    {
        D = d; L = d.Active; K = k; size = Math.Max(1f, sz); color = col; opacity = Math.Clamp(op, 0.01f, 1f) * (BrushDefs.UsesColor(k) ? col.Alpha / 255f : 1);
        d.Undo.BeginGroup(BrushDefs.Name(k));
        DocOps.EnsureCovers(d, L, d.CanvasRect);
        L.Xf.TryInvert(out var toLocal);
        this.toLocal = toLocal;
        W = L.Bmp.Width; H = L.Bmp.Height;
        TX = (W + TM) >> TSh; TY = (H + TM) >> TSh;
        tiles = new Tile[TX * TY];

        var xf = L.Xf;
        xa = xf.ScaleX; xb = xf.SkewX; xc = xf.TransX; ya = xf.SkewY; yb = xf.ScaleY; yc = xf.TransY;

        float ls = MathF.Sqrt(MathF.Abs(toLocal.ScaleX * toLocal.ScaleY - toLocal.SkewX * toLocal.SkewY));
        if (!(ls > 0.0001f)) ls = 1;
        hw = Math.Max(0.5f, size / 2 * ls);
        float esat = K switch { BrushKind.Watercolor => WaterDepth + 1.05f, BrushKind.Pencil => PencilEdge + 1.05f, _ => 1.02f };
        keySat = Key(0.5f - esat);

        // the selection, and in a collage the cells (the frame / gaps are not drawn on)
        var sel = CollageOps.DrawClip(d);
        clip = new SKPath(); clip.AddRect(d.CanvasRect);
        if (sel != null) clip = clip.Op(sel, SKPathOp.Intersect) ?? new SKPath(sel);
        clip.Transform(toLocal);
        var cb0 = toLocal.MapRect(sel != null ? SKRect.Intersect(sel.Bounds, d.CanvasRect) : d.CanvasRect);
        bounds = Pix.Clip(SKRectI.Inflate(Pix.Out(cb0), 1, 1), W, H);
        bool axis = toLocal.SkewX == 0 && toLocal.SkewY == 0 && toLocal.Persp0 == 0 && toLocal.Persp1 == 0 && toLocal.ScaleX == 1 && toLocal.ScaleY == 1
                    && toLocal.TransX == MathF.Round(toLocal.TransX) && toLocal.TransY == MathF.Round(toLocal.TransY);
        rectClip = sel == null && axis;
        if (rectClip) bounds = Pix.Clip(Pix.Out(cb0), W, H);
        else
        {
            clipBmp = new SKBitmap(new SKImageInfo(TS, TS, SKColorType.Alpha8, SKAlphaType.Premul));
            clipCanvas = new SKCanvas(clipBmp);
            clipPaint = new SKPaint { IsAntialias = true, Color = SKColors.White };
        }

        // tile memory layout (depends on the brush)
        int off = 0;
        offPre = off; off += TN * 4;
        offKey = offTail = offDens = offClip = offC = -1;
        if (k == BrushKind.Airbrush) { offDens = off; off += TN * 4; }
        else if (!Mixes)
        {
            offKey = off; off += TN * 2;
            if (Tapers) { offTail = off; off += TN * 2; }
            if (k is BrushKind.Watercolor or BrushKind.Pencil) { offC = off; off += TN; }
        }
        if (!rectClip) { offClip = off; off += TN; }
        offChg = off; off += TN;
        tileBytes = off;

        var rnd = new Random();
        ox = (float)rnd.NextDouble() * 60; oy = (float)rnd.NextDouble() * 60;
        cr = col.Red; cg = col.Green; cb = col.Blue;

        // see-through inks darken what is below like a filter; very light colors (white) still cover
        float l = (0.3f * col.Red + 0.59f * col.Green + 0.11f * col.Blue) / 255f;
        mulAmt = k is BrushKind.Marker or BrushKind.Watercolor ? 1 - BrushTex.S(0.72f, 0.97f, l) : 0;
        if (Mixes) MixInit();
        clock = Stopwatch.StartNew();
    }

    public static Stroke Begin(Doc d, BrushKind k, SKColor color, float size, float opacity) => new(d, k, color, size, opacity);

    SKRectI Box(SKPoint a, SKPoint b, float pad)
    {
        var r = new SKRectI((int)MathF.Floor(Math.Min(a.X, b.X) - pad), (int)MathF.Floor(Math.Min(a.Y, b.Y) - pad),
                            (int)MathF.Ceiling(Math.Max(a.X, b.X) + pad), (int)MathF.Ceiling(Math.Max(a.Y, b.Y) + pad));
        return SKRectI.Intersect(r, bounds);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Key(float sd) => Math.Clamp((int)(32768 - sd * 32), 1, 65535);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Sd(int key) => (32768 - key) / 32f;

    // ---------------------------------------------------------------- tiles

    Tile GetTile(int tx, int ty)
    {
        ref var slot = ref tiles[ty * TX + tx];
        if (slot != null) return slot;
        var mem = GC.AllocateArray<byte>(tileBytes, pinned: true);
        byte* p = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(mem));
        var t = new Tile
        {
            Mem = mem, X0 = tx << TSh, Y0 = ty << TSh,
            Pre = (uint*)(p + offPre), Chg = p + offChg,
            Key = offKey >= 0 ? (ushort*)(p + offKey) : null,
            Tail = offTail >= 0 ? (ushort*)(p + offTail) : null,
            Dens = offDens >= 0 ? (float*)(p + offDens) : null, Clip = offClip >= 0 ? p + offClip : null,
            C = offC >= 0 ? p + offC : null,
        };
        // pre-stroke pixels
        int w = Math.Min(TS, W - t.X0), h = Math.Min(TS, H - t.Y0);
        byte* lp = (byte*)L.Bmp.GetPixels(); int lrb = L.Bmp.RowBytes;
        for (int y = 0; y < h; y++)
            Buffer.MemoryCopy(lp + (long)(t.Y0 + y) * lrb + t.X0 * 4, t.Pre + y * TS, TS * 4, w * 4);
        if (t.Clip != null)
        {
            clipCanvas.Clear(SKColors.Transparent);
            clipCanvas.SetMatrix(SKMatrix.CreateTranslation(-t.X0, -t.Y0));
            clipCanvas.DrawPath(clip, clipPaint);
            clipCanvas.Flush();
            byte* cp = (byte*)clipBmp.GetPixels(); int crb = clipBmp.RowBytes;
            for (int y = 0; y < TS; y++) Buffer.MemoryCopy(cp + y * crb, t.Clip + y * TS, TS, TS);
        }
        slot = t;
        touched.Add(t);
        var tr = SKRectI.Intersect(new SKRectI(t.X0, t.Y0, t.X0 + TS, t.Y0 + TS), bounds);
        allDirty = Pix.Union(allDirty, tr);
        return t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Mark(Tile t, int i)
    {
        t.Chg[i] = 1;
        if (!t.Dirty) { t.Dirty = true; dirtyList.Add(t); }
    }
    void MarkAll(Tile t)
    {
        new Span<byte>(t.Chg, TN).Fill(1);
        if (!t.Dirty) { t.Dirty = true; dirtyList.Add(t); }
    }

    /// <summary>Distance from the square tile's center to the segment; true if the tile can't be affected at all.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Cull(int tx, int ty, SKPoint a, float dx, float dy, float inv, float reach)
    {
        float cx = (tx << TSh) + TS / 2 - a.X, cy = (ty << TSh) + TS / 2 - a.Y;
        float t = Math.Clamp((cx * dx + cy * dy) * inv, 0, 1);
        float ex = cx - t * dx, ey = cy - t * dy, rr = reach + TS * 0.7072f;
        return ex * ex + ey * ey > rr * rr;
    }

    // ---------------------------------------------------------------- sweeping

    bool sweepTail; // the sweep goes to the provisional end of the line, not to the stroke itself

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Put(Tile T, int x, int y, int i, float sd)
    {
        int k = Key(sd);
        if (T.C != null && T.C[i] == 0) FirstTouch(T, x, y, i);
        ushort* f = T.Key;
        if (sweepTail) { f = T.Tail; if (!T.HasTail) { T.HasTail = true; tailTiles.Add(T); } }
        if (k <= f[i]) return;
        f[i] = (ushort)k; Mark(T, i);
    }

    /// <summary>Forgets the provisional end of the line; its pixels are worked out again.</summary>
    void DropTail()
    {
        foreach (var T in tailTiles)
        {
            for (int i = 0; i < TN; i++) if (T.Tail[i] != 0) { T.Tail[i] = 0; T.Chg[i] = 1; }
            T.HasTail = false;
            if (!T.Dirty) { T.Dirty = true; dirtyList.Add(T); }
        }
        tailTiles.Clear();
    }

    /// <summary>Computes a pixel's noise value (1..255) once, in document coordinates.</summary>
    void FirstTouch(Tile T, int x, int y, int i)
    {
        float px = x + 0.5f, py = y + 0.5f;
        float gx = xa * px + xb * py + xc, gy = ya * px + yb * py + yc, n;
        if (K == BrushKind.Watercolor)
        {
            // slow, soft differences in the amount of water: no grain
            float s = 1 / Math.Max(14f, size * 0.7f);
            n = 0.7f * BrushTex.Noise(gx * s + ox, gy * s + oy) + 0.3f * BrushTex.Noise(gx * s * 2.3f + oy, gy * s * 2.3f + ox);
        }
        else n = 0.6f * BrushTex.Noise(gx * 0.45f + ox, gy * 0.45f + oy) + 0.4f * BrushTex.Noise(gx * 0.9f + oy, gy * 0.9f + ox);
        T.C[i] = (byte)(1 + Math.Clamp(n, 0, 1) * 254);
    }

    /// <summary>Round tip whose radius goes from ra to rb: depth inside the a→b shape.</summary>
    void SweepRound(SKPoint a, SKPoint b, float ra, float rb)
    {
        float rm = Math.Max(ra, rb), R = rm + 1.5f;
        var r = Box(a, b, R + 1);
        if (r.IsEmpty) return;
        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, len = MathF.Sqrt(l2);
        float mx = 0, my = 0, nx = 0, ny = 1;
        if (len > 1e-4f) { mx = dx / len; my = dy / len; nx = -my; ny = mx; }
        float inv = l2 > 1e-8f ? 1 / l2 : 0, R2 = R * R;
        // a cone's outline leans by k: without this, joints between pieces of different width would show as small bumps
        bool cone = ra != rb && len > MathF.Abs(ra - rb) * 1.001f; float k = cone ? (ra - rb) / len : 0, ka = MathF.Sqrt(1 - k * k);
        if (ra != rb && !cone) { if (rb > ra) { a = b; ra = rb; } b = a; dx = dy = len = inv = 0; }
        int tx0 = r.Left >> TSh, tx1 = (r.Right - 1) >> TSh, ty0 = r.Top >> TSh, ty1 = (r.Bottom - 1) >> TSh;
        for (int ty = ty0; ty <= ty1; ty++)
            for (int tx = tx0; tx <= tx1; tx++)
            {
                if (Cull(tx, ty, a, dx, dy, inv, R)) continue;
                int xs = Math.Max(r.Left, tx << TSh), xe = Math.Min(r.Right, (tx << TSh) + TS);
                int ys = Math.Max(r.Top, ty << TSh), ye = Math.Min(r.Bottom, (ty << TSh) + TS);
                Tile T = tiles[ty * TX + tx];
                for (int y = ys; y < ye; y++)
                {
                    float qy = y + 0.5f - a.Y;
                    // x range where the row intersects the capsule (relative to a)
                    float lo = float.MaxValue, hi = float.MinValue;
                    float h2 = R2 - qy * qy;
                    if (h2 >= 0) { float hh = MathF.Sqrt(h2); lo = -hh; hi = hh; }
                    float qby = qy - dy; h2 = R2 - qby * qby;
                    if (h2 >= 0) { float hh = MathF.Sqrt(h2); lo = Math.Min(lo, dx - hh); hi = Math.Max(hi, dx + hh); }
                    if (len > 1e-4f)
                    {
                        // 0 <= mx*qx + my*qy <= len  and  |nx*qx + ny*qy| <= R
                        float sl = float.MinValue, sh = float.MaxValue;
                        if (MathF.Abs(mx) > 1e-6f)
                        {
                            float p0 = (0 - my * qy) / mx, p1 = (len - my * qy) / mx;
                            sl = Math.Max(sl, Math.Min(p0, p1)); sh = Math.Min(sh, Math.Max(p0, p1));
                        }
                        else if (my * qy < 0 || my * qy > len) sh = float.MinValue;
                        if (MathF.Abs(nx) > 1e-6f)
                        {
                            float p0 = (-R - ny * qy) / nx, p1 = (R - ny * qy) / nx;
                            sl = Math.Max(sl, Math.Min(p0, p1)); sh = Math.Min(sh, Math.Max(p0, p1));
                        }
                        else if (MathF.Abs(ny * qy) > R) sh = float.MinValue;
                        if (sl <= sh) { lo = Math.Min(lo, sl); hi = Math.Max(hi, sh); }
                    }
                    if (lo > hi) continue;
                    int x0 = Math.Max(xs, (int)MathF.Floor(lo + a.X - 0.5f)), x1 = Math.Min(xe, (int)MathF.Ceiling(hi + a.X - 0.5f) + 1);
                    int rowI = (y & TM) << TSh;
                    ushort* krow = T != null ? T.Key + rowI : null;
                    for (int x = x0; x < x1; x++)
                    {
                        if (krow != null && krow[x & TM] >= keySat) continue; // saturated: unchanged
                        float qx = x + 0.5f - a.X;
                        float t = Math.Clamp((qx * dx + qy * dy) * inv, 0, 1);
                        float ex = qx - t * dx, ey = qy - t * dy;
                        float d2 = ex * ex + ey * ey;
                        if (d2 > R2) continue;
                        if (T == null) { T = GetTile(tx, ty); krow = T.Key + rowI; }
                        float sd;
                        if (cone)
                        {
                            float al = qx * mx + qy * my, ac = MathF.Abs(qx * nx + qy * ny), m = al * ka - ac * k;
                            sd = m < 0 ? MathF.Sqrt(ac * ac + al * al) - ra : m > ka * len ? MathF.Sqrt(ac * ac + (al - len) * (al - len)) - rb : ac * ka + al * k - ra;
                        }
                        else sd = MathF.Sqrt(d2) - ra;
                        Put(T, x, y, rowI | (x & TM), sd);
                    }
                }
            }
    }

    /// <summary>Marker tip: an angled flat tip with round corners is swept along a→b (convex polygon + corner rounding).</summary>
    void SweepNib(SKPoint a, SKPoint b)
    {
        float rc = Math.Max(0.6f, hw * 0.3f), hx = hw - rc, hy = Math.Max(0, hw * 0.5f - rc);
        const float ang = 60 * MathF.PI / 180;
        var nu = new SKPoint(MathF.Cos(ang), -MathF.Sin(ang)); var nv = new SKPoint(-nu.Y, nu.X);
        Span<SKPoint> c = stackalloc SKPoint[8];
        int m = 0;
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            {
                var o = new SKPoint(nu.X * hx * sx + nv.X * hy * sy, nu.Y * hx * sx + nv.Y * hy * sy);
                c[m++] = a + o; c[m++] = b + o;
            }
        Span<SKPoint> hull = stackalloc SKPoint[18];
        int hn = Hull(c, hull);
        float reach = hx + hy + rc + 1.5f;
        var r = Box(a, b, reach + 1);
        if (r.IsEmpty) return;

        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        float inv = l2 > 1e-8f ? 1 / l2 : 0;
        float lim = rc + 1.5f;
        Span<float> ex = stackalloc float[9], ey = stackalloc float[9], einv = stackalloc float[9];
        Span<float> lnx = stackalloc float[9], lny = stackalloc float[9], lc0 = stackalloc float[9];
        for (int j = 0; j < hn; j++)
        {
            var p0 = hull[j]; var p1 = hull[(j + 1) % hn];
            ex[j] = p1.X - p0.X; ey[j] = p1.Y - p0.Y;
            float el2 = ex[j] * ex[j] + ey[j] * ey[j];
            einv[j] = el2 > 1e-9f ? 1 / el2 : 0;
            float il = el2 > 1e-9f ? 1 / MathF.Sqrt(el2) : 0;
            lnx[j] = -ey[j] * il; lny[j] = ex[j] * il; // inward-facing unit normal
            lc0[j] = lnx[j] * p0.X + lny[j] * p0.Y;
        }
        int tx0 = r.Left >> TSh, tx1 = (r.Right - 1) >> TSh, ty0 = r.Top >> TSh, ty1 = (r.Bottom - 1) >> TSh;
        for (int ty = ty0; ty <= ty1; ty++)
            for (int tx = tx0; tx <= tx1; tx++)
            {
                if (Cull(tx, ty, a, dx, dy, inv, reach)) continue;
                int xs = Math.Max(r.Left, tx << TSh), xe = Math.Min(r.Right, (tx << TSh) + TS);
                int ys = Math.Max(r.Top, ty << TSh), ye = Math.Min(r.Bottom, (ty << TSh) + TS);
                Tile T = tiles[ty * TX + tx];
                for (int y = ys; y < ye; y++)
                {
                    float py = y + 0.5f;
                    int rowI = (y & TM) << TSh;
                    // row range: the polygon expanded by lim (intersection of half-planes)
                    float lo = xs, hi = xe;
                    if (hn >= 3)
                    {
                        for (int j = 0; j < hn && lo < hi; j++)
                        {
                            float rhs = -lim - lny[j] * py + lc0[j]; // lnx*px >= rhs
                            if (lnx[j] > 1e-6f) lo = Math.Max(lo, rhs / lnx[j] - 0.5f);
                            else if (lnx[j] < -1e-6f) hi = Math.Min(hi, rhs / lnx[j] + 0.5f);
                            else if (rhs > 0) hi = lo - 1;
                        }
                        if (lo >= hi) continue;
                    }
                    int x0 = Math.Max(xs, (int)MathF.Floor(lo)), x1 = Math.Min(xe, (int)MathF.Ceiling(hi) + 1);
                    ushort* krow = T != null ? T.Key + rowI : null;
                    for (int x = x0; x < x1; x++)
                    {
                        if (krow != null && krow[x & TM] >= keySat) continue; // saturated: unchanged
                        float px = x + 0.5f;
                        // inside a convex polygon, depth = smallest distance to the edge lines
                        float depth = float.MaxValue; int jm = 0;
                        for (int j = 0; j < hn; j++) { float dd = lnx[j] * px + lny[j] * py - lc0[j]; if (dd < depth) { depth = dd; jm = j; } }
                        float sd;
                        if (hn >= 3 && depth >= 0) sd = -depth - rc;
                        else
                        {
                            if (hn >= 2 && -depth > lim) continue;
                            // if within the interior span of the outermost edge, the distance is the distance to that edge's line
                            float qx0 = px - hull[jm].X, qy0 = py - hull[jm].Y;
                            float tj = (qx0 * ex[jm] + qy0 * ey[jm]) * einv[jm];
                            float dist;
                            if (hn >= 3 && tj > 0 && tj < 1) dist = -depth;
                            else
                            {
                                float best = float.MaxValue;
                                for (int j = 0; j < hn; j++)
                                {
                                    float qx = px - hull[j].X, qy = py - hull[j].Y;
                                    float t = Math.Clamp((qx * ex[j] + qy * ey[j]) * einv[j], 0, 1);
                                    float fx = qx - t * ex[j], fy = qy - t * ey[j];
                                    float dd = fx * fx + fy * fy;
                                    if (dd < best) best = dd;
                                }
                                dist = MathF.Sqrt(best);
                            }
                            if (dist > lim) continue;
                            sd = dist - rc;
                        }
                        if (T == null) { T = GetTile(tx, ty); krow = T.Key + rowI; }
                        int i = rowI | (x & TM);
                        Put(T, x, y, i, sd);
                    }
                }
            }
    }

    /// <summary>Counter-clockwise convex hull (monotone chain), no allocation.</summary>
    static int Hull(Span<SKPoint> p, Span<SKPoint> h)
    {
        int n = p.Length;
        // insertion sort (8 points)
        for (int i = 1; i < n; i++)
        {
            var v = p[i]; int j = i - 1;
            while (j >= 0 && (p[j].X > v.X || (p[j].X == v.X && p[j].Y > v.Y))) { p[j + 1] = p[j]; j--; }
            p[j + 1] = v;
        }
        static float Cr(SKPoint o, SKPoint a, SKPoint b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        int k = 0;
        for (int i = 0; i < n; i++) { while (k >= 2 && Cr(h[k - 2], h[k - 1], p[i]) <= 1e-6f) k--; h[k++] = p[i]; }
        for (int i = n - 2, t = k + 1; i >= 0; i--) { while (k >= t && Cr(h[k - 2], h[k - 1], p[i]) <= 1e-6f) k--; h[k++] = p[i]; }
        return Math.Max(1, k - 1);
    }

    void Seg(SKPoint a, SKPoint b)
    {
        if (K == BrushKind.Marker) SweepNib(a, b); else SweepRound(a, b, hw, hw);
    }

    /// <summary>Splits a quadratic curve into enough straight pieces to keep it smooth.</summary>
    void Curve(SKPoint a, SKPoint c, SKPoint b, Action<SKPoint, SKPoint> piece, float maxLen = float.MaxValue)
    {
        float devx = a.X - 2 * c.X + b.X, devy = a.Y - 2 * c.Y + b.Y;
        float dev = MathF.Sqrt(devx * devx + devy * devy) / 4;
        float tol = Math.Max(0.15f, hw * 0.004f); // on a large brush a deviation below 1 px at the edge is invisible
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dev / tol)), 1, 64);
        if (maxLen < 1e6f) steps = Math.Clamp((int)((SKPoint.Distance(a, c) + SKPoint.Distance(c, b)) / maxLen), steps, 256);
        var prev = a;
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1 - t;
            var q = new SKPoint(u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y);
            piece(prev, q);
            prev = q;
        }
    }

    // ---------------------------------------------------------------- tapered lines (ink, pencil)

    readonly struct Knot { public readonly SKPoint P; public readonly float S, R; public Knot(SKPoint p, float s, float r) { P = p; S = s; R = r; } }
    readonly List<Knot> knots = new(); // the smoothed line: point, distance from the start, radius before the ends are thinned
    int doneKnots; // up to here the line is final
    SKPoint hand, handMid; float speedR = 1; double lastMs;
    readonly Stopwatch clock;
    float TaperLen => K == BrushKind.Ink ? Math.Max(8f, hw * 6) : Math.Max(5f, hw * 3);
    float TipR => K == BrushKind.Ink ? 0.06f : 0.35f;

    void AddKnot(SKPoint p)
    {
        if (knots.Count == 0) { knots.Add(new Knot(p, 0, speedR)); return; }
        var l = knots[^1]; float d = SKPoint.Distance(l.P, p);
        if (d > 0.01f) knots.Add(new Knot(p, l.S + d, speedR));
    }

    /// <summary>Radius at distance s from the start and e from the end; a very short stroke stays a full dot.</summary>
    float RadiusAt(in Knot k, float total)
    {
        float tl = TaperLen, shortness = 1 - BrushTex.S(hw * 0.8f, hw * 4 + 4, total);
        float Ease(float d) { float t = Math.Clamp(d / tl, 0, 1); return 1 - (1 - t) * (1 - t); }
        float f = Ease(k.S) * Ease(total - k.S);
        f = TipR + (1 - TipR) * f;
        f += (1 - f) * shortness;
        return Math.Max(0.32f, hw * f * k.R);
    }

    void TaperAdd(SKPoint q, double ms)
    {
        // faster hand → slightly thinner line; follows slowly, so it never gets lumpy
        double dt = Math.Clamp(ms - lastMs, 1, 200); lastMs = ms;
        float dist = SKPoint.Distance(lastLocal, q), v = (float)(dist / dt);
        float want = K == BrushKind.Ink ? 1 - 0.42f * BrushTex.S(0.15f, 1.6f, v / (0.06f * hw + 1f)) : 1;
        float target = speedR + (want - speedR) * (1 - MathF.Exp(-dist / Math.Max(10f, hw * 10)));
        // the hand's small shakes are smoothed out; the provisional end reaches the pointer all the same
        var h = new SKPoint(hand.X + (q.X - hand.X) * 0.6f, hand.Y + (q.Y - hand.Y) * 0.6f);
        var mid = new SKPoint((hand.X + h.X) / 2, (hand.Y + h.Y) / 2);
        float piece = Math.Max(1.2f, hw * 0.25f), len0 = SKPoint.Distance(handMid, hand) + SKPoint.Distance(hand, mid), r0 = speedR, run = 0;
        Curve(handMid, hand, mid, (a, b) => { run += SKPoint.Distance(a, b); speedR = r0 + (target - r0) * Math.Clamp(run / Math.Max(1e-3f, len0), 0, 1); AddKnot(b); }, piece);
        speedR = target; hand = h; handMid = mid;
        TaperShow(q);
    }

    /// <summary>Makes the part of the line that can't change any more final and draws the thinning end up to the pointer.</summary>
    void TaperShow(SKPoint q)
    {
        DropTail();
        int keep = knots.Count;
        if (SKPoint.Distance(handMid, q) > 0.05f) Curve(handMid, hand, q, (a, b) => AddKnot(b), Math.Max(1.2f, hw * 0.25f));
        float total = knots[^1].S, tl = TaperLen;
        // the start only becomes final once the line is long enough for its shape to be settled
        while (doneKnots + 1 < keep && knots[doneKnots + 1].S < total - tl - 1 && total > hw * 4 + 4)
        {
            var a = knots[doneKnots]; var b = knots[doneKnots + 1];
            SweepRound(a.P, b.P, RadiusAt(a, total), RadiusAt(b, total));
            doneKnots++;
        }
        sweepTail = true;
        for (int i = doneKnots; i + 1 < knots.Count; i++) SweepRound(knots[i].P, knots[i + 1].P, RadiusAt(knots[i], total), RadiusAt(knots[i + 1], total));
        if (knots.Count == 1) SweepRound(knots[0].P, knots[0].P, hw, hw);
        sweepTail = false;
        if (!ended) knots.RemoveRange(keep, knots.Count - keep);
    }

    // ---------------------------------------------------------------- painting

    void Flush()
    {
        if (dirtyList.Count == 0) return;
        var acc = SKRectI.Empty;
        nint lp = L.Bmp.GetPixels(); int lrw = L.Bmp.RowBytes >> 2;
        foreach (var T in dirtyList) acc = Pix.Union(acc, SKRectI.Intersect(new SKRectI(T.X0, T.Y0, T.X0 + TS, T.Y0 + TS), bounds));
        void One(Tile T)
        {
            var tr = SKRectI.Intersect(new SKRectI(T.X0, T.Y0, T.X0 + TS, T.Y0 + TS), bounds);
            if (!tr.IsEmpty) { if (Mixes) MixComposite(T, tr, (uint*)lp, lrw); else Composite(T, tr, (uint*)lp, lrw); }
            T.Dirty = false;
        }
        if (dirtyList.Count < 12) foreach (var T in dirtyList) One(T);
        else Parallel.For(0, dirtyList.Count, i => One(dirtyList[i]));
        dirtyList.Clear();
        if (!acc.IsEmpty) D.NotifyLayerPixels(L, acc);
    }

    // watercolor: how deep the darker edge reaches, and how deep the soft outer edge is
    float WaterRim => Math.Clamp(hw * 0.075f, 0.7f, 8f);
    float WaterEdge => Math.Clamp(hw * 0.07f, 1f, 6f);
    float WaterDepth => WaterEdge + WaterRim * 5;
    /// <summary>Width of the pencil's soft edge.</summary>
    float PencilEdge => Math.Clamp(hw * 0.35f, 0.9f, 10f);

    /// <summary>Shades the changed pixels in the tile and blends them over the pre-stroke pixel:
    /// out = lerp(SrcOver, Multiply, m) — gives the same color whether the destination is transparent or opaque.</summary>
    void Composite(Tile T, SKRectI tr, uint* lp, int lrw)
    {
        float op = opacity, m0 = mulAmt, inkLum = (0.3f * cr + 0.59f * cg + 0.11f * cb) / 255f;
        bool erase = K == BrushKind.Eraser, soft = K is BrushKind.Airbrush or BrushKind.Watercolor or BrushKind.Pencil;
        float wRim = 1 / WaterRim, wEdge = 1 / WaterEdge, pEdge = 1 / PencilEdge, small = 1 - BrushTex.S(1.5f, 5f, hw);
        fixed (float* dith = BrushTex.Dither)
        for (int y = tr.Top; y < tr.Bottom; y++)
        {
            int rowI = (y & TM) << TSh;
            uint* orow = lp + (long)y * lrw;
            for (int x = tr.Left; x < tr.Right; x++)
            {
                int i = rowI | (x & TM);
                if (T.Chg[i] == 0) continue;
                T.Chg[i] = 0;
                float a = 0;
                if (T.Dens != null) a = 1 - MathF.Exp(-T.Dens[i]);
                else
                {
                    int k = T.Tail != null ? Math.Max(T.Key[i], T.Tail[i]) : T.Key[i];
                    float e = k == 0 ? -1 : 0.5f - Sd(k); // distance inward from the edge + 0.5
                    if (e > 0) switch (K)
                    {
                        case BrushKind.Watercolor:
                        {
                            // an even wash, a little darker where the water stopped at the edge
                            float w = (T.C[i] - 128) / 127f;
                            float cov = BrushTex.S(0, 1, Math.Min(1, e * wEdge));
                            float rim = MathF.Exp(-Math.Max(0, e - WaterEdge * 0.5f) * wRim);
                            a = cov * Math.Clamp(0.56f + 0.07f * w + (0.24f + 0.08f * w) * rim, 0, 1);
                            break;
                        }
                        case BrushKind.Pencil:
                        {
                            float g = (T.C[i] - 128) / 127f;
                            float c = Math.Min(1, e * pEdge);
                            a = (c + (BrushTex.S(0, 1, c) - c) * (1 - small)) * (0.95f + 0.05f * g);
                            break;
                        }
                        default: a = Math.Min(1, e); break;
                    }
                }
                if (T.Clip != null) a *= T.Clip[i] / 255f;
                a *= op;
                uint d = T.Pre[i];
                if (a <= 0.002f) { orow[x] = d; continue; }
                if (a > 1) a = 1;
                float db = d & 255, dg = (d >> 8) & 255, dr = (d >> 16) & 255, da255 = d >> 24, da = da255 / 255f;
                float ia = 1 - a;
                float ob, og, orr, oa;
                if (erase) { ob = db * ia; og = dg * ia; orr = dr * ia; oa = da255 * ia; }
                else
                {
                    float sb = cb * a, sg = cg * a, sr = cr * a;
                    ob = sb + db * ia; og = sg + dg * ia; orr = sr + dr * ia;
                    if (m0 > 0)
                    {
                        // a filter can't be seen on something darker than itself: there the ink covers instead
                        float lum = (0.3f * dr + 0.59f * dg + 0.11f * db) / 255f;
                        float m = m0 * BrushTex.S(-0.3f, 0.15f, lum - inkLum * da);
                        ob += m * sb * (db / 255f - da); og += m * sg * (dg / 255f - da); orr += m * sr * (dr / 255f - da);
                    }
                    oa = a * 255 + da255 * ia;
                }
                float rnd = soft ? dith[((y & 63) << 6) | (x & 63)] : 0.5f;
                int A = Math.Min(255, (int)(oa + rnd));
                int Rr = Math.Clamp((int)(orr + rnd), 0, A), Gg = Math.Clamp((int)(og + rnd), 0, A), Bb = Math.Clamp((int)(ob + rnd), 0, A);
                orow[x] = (uint)(Bb | (Gg << 8) | (Rr << 16) | (A << 24));
            }
        }
    }

    // ---------------------------------------------------------------- public interface

    /// <summary>The pointer moved to p (document). ms: time since the start of the stroke (only the tests give it).</summary>
    public void Add(SKPoint p, double ms = -1)
    {
        if (ended) return;
        var q = toLocal.MapPoint(p);
        if (ms < 0) ms = clock.Elapsed.TotalMilliseconds;
        if (pts.Count == 0)
        {
            pts.Add(p); lastLocal = lastMid = hand = handMid = q; lastMs = ms;
            if (K == BrushKind.Airbrush) AirDot(q, 0.3f);
            else if (Mixes) MixStart(q);
            else if (Tapers) { AddKnot(q); TaperShow(q); }
            else Seg(q, q);
            Flush();
            return;
        }
        if (SKPoint.Distance(lastLocal, q) < Math.Max(0.35f, hw * 0.04f)) return;
        pts.Add(p);
        if (Tapers) TaperAdd(q, ms);
        else
        {
            var mid = new SKPoint((lastLocal.X + q.X) / 2, (lastLocal.Y + q.Y) / 2);
            Curve(lastMid, lastLocal, mid, Piece);
            lastMid = mid;
        }
        lastLocal = q; moved = true;
        Flush();
    }

    void Piece(SKPoint a, SKPoint b)
    {
        if (K == BrushKind.Airbrush) AirLine(a, b); else if (Mixes) MixLine(a, b); else Seg(a, b);
    }

    /// <summary>Shift+click: straight line from the previous point.</summary>
    public void Line(SKPoint a, SKPoint b)
    {
        if (ended) return;
        var qa = toLocal.MapPoint(a); var qb = toLocal.MapPoint(b);
        if (Tapers)
        {
            hand = handMid = qa; AddKnot(qa);
            Curve(qa, new SKPoint((qa.X + qb.X) / 2, (qa.Y + qb.Y) / 2), qb, (x, y) => AddKnot(y), Math.Max(1.2f, hw * 0.25f));
            hand = handMid = qb; TaperShow(qb);
        }
        else { if (Mixes) MixStart(qa); Piece(qa, qb); }
        pts.Clear(); pts.Add(b); lastLocal = qb; lastMid = qb;
        Flush();
    }

    bool moved;
    /// <summary>About 30 times a second while the button is down: an airbrush held still keeps spraying.</summary>
    public void Tick()
    {
        if (ended || K != BrushKind.Airbrush || pts.Count == 0) return;
        if (moved) { moved = false; return; }
        AirDot(lastLocal, 0.09f);
        Flush();
    }

    public void End()
    {
        if (ended) return;
        ended = true;
        try
        {
            if (Tapers)
            {
                if (pts.Count >= 2) { TaperShow(lastLocal); Flush(); }
            }
            else if (pts.Count >= 2 && SKPoint.Distance(lastMid, lastLocal) > 0.01f) { Piece(lastMid, lastLocal); Flush(); }
            if (Mixes) { MixEnd(); Flush(); }
            if (!allDirty.IsEmpty)
            {
                var before = Pix.Extract(L.Bmp, allDirty);
                var after = Pix.Extract(L.Bmp, allDirty);
                // put the pre-stroke pixels back from the tiles
                byte* bp = (byte*)before.GetPixels(); int brb = before.RowBytes;
                foreach (var T in touched)
                {
                    var tr = SKRectI.Intersect(new SKRectI(T.X0, T.Y0, T.X0 + TS, T.Y0 + TS), allDirty);
                    if (tr.IsEmpty) continue;
                    for (int y = tr.Top; y < tr.Bottom; y++)
                        Buffer.MemoryCopy(T.Pre + ((y & TM) << TSh) + (tr.Left & TM), bp + (long)(y - allDirty.Top) * brb + (tr.Left - allDirty.Left) * 4, tr.Width * 4, tr.Width * 4);
                }
                D.Undo.Push(new PixelsStep(BrushDefs.Name(K), L, L.Bmp, allDirty, before, after));
            }
        }
        finally
        {
            Array.Clear(tiles); touched.Clear(); dirtyList.Clear(); tailTiles.Clear();
            clipCanvas?.Dispose(); clipBmp?.Dispose(); clipPaint?.Dispose();
            clip.Dispose();
            D.Undo.EndGroup();
        }
    }

    public void Dispose() => End();
}
