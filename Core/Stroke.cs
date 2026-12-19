using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Painter;

public enum BrushKind { Pencil, Brush, Marker, Spray, Eraser, Calligraphy, Oil, Watercolor, Pastel }

public static class BrushDefs
{
    /// <summary>Order in the tool strip (Fill is added separately). The round brush is the basic one: first, and the default.</summary>
    public static readonly BrushKind[] All = { BrushKind.Brush, BrushKind.Marker, BrushKind.Calligraphy, BrushKind.Oil, BrushKind.Watercolor, BrushKind.Pencil, BrushKind.Eraser, BrushKind.Pastel, BrushKind.Spray };
    public static string Name(BrushKind k) => k switch
    {
        BrushKind.Pencil => Loc.T("brush.pencil"), BrushKind.Brush => Loc.T("brush.round"), BrushKind.Marker => Loc.T("brush.marker"),
        BrushKind.Spray => Loc.T("brush.spray"), BrushKind.Calligraphy => Loc.T("brush.calligraphy"), BrushKind.Oil => Loc.T("brush.oil"),
        BrushKind.Watercolor => Loc.T("brush.watercolor"), BrushKind.Pastel => Loc.T("brush.pastel"), _ => Loc.T("brush.eraser")
    };
    public static float DefSize(BrushKind k) => k switch
    {
        BrushKind.Pencil => 4, BrushKind.Brush => 16, BrushKind.Marker => 20, BrushKind.Spray => 70, BrushKind.Calligraphy => 20,
        BrushKind.Oil => 36, BrushKind.Watercolor => 40, BrushKind.Pastel => 24, _ => 30
    };
    public static float DefOpacity(BrushKind k) => k switch { BrushKind.Marker => 1f, BrushKind.Watercolor => 0.8f, BrushKind.Pencil => 0.9f, _ => 1f };
}

/// <summary>Brush textures: value noise and tileable paper textures (256×256).</summary>
static class BrushTex
{
    public const int N = 256;
    static readonly int[] P = MakePerm();
    static readonly float[] V = MakeVals();
    static float[] fine, tooth;
    /// <summary>Fine paper grain (pencil, watercolor granulation).</summary>
    public static float[] Fine => fine ??= MakePaper(11, new[] { (2, 0.45f), (4, 0.3f), (8, 0.1f) }, 0.32f, 0.20f);
    /// <summary>Coarse paper tooth (pastel).</summary>
    public static float[] Tooth => tooth ??= MakePaper(23, new[] { (2, 0.3f), (4, 0.3f), (8, 0.22f), (16, 0.1f) }, 0.2f, 0.22f);

    static int[] MakePerm()
    {
        var r = new Random(97); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = i;
        for (int i = 255; i > 0; i--) { int j = r.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
        for (int i = 0; i < 256; i++) p[256 + i] = p[i];
        return p;
    }
    static float[] MakeVals() { var r = new Random(5); var v = new float[256]; for (int i = 0; i < 256; i++) v[i] = (float)r.NextDouble(); return v; }

    /// <summary>Smooth value noise, 0..1.</summary>
    public static float Noise(float x, float y)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0 & 255, Y = (int)fy0 & 255;
        float fx = x - fx0, fy = y - fy0;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        int a = P[X] + Y, b = P[X + 1] + Y;
        float v00 = V[P[a]], v10 = V[P[b]], v01 = V[P[a + 1]], v11 = V[P[b + 1]];
        float top = v00 + (v10 - v00) * fx, bot = v01 + (v11 - v01) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>Value noise and its derivative with respect to x.</summary>
    public static float NoiseD(float x, float y, out float dx)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0 & 255, Y = (int)fy0 & 255;
        float fx = x - fx0, fy = y - fy0;
        float sx = fx * fx * (3 - 2 * fx), sy = fy * fy * (3 - 2 * fy), dsx = 6 * fx * (1 - fx);
        int a = P[X] + Y, b = P[X + 1] + Y;
        float v00 = V[P[a]], v10 = V[P[b]], v01 = V[P[a + 1]], v11 = V[P[b + 1]];
        float top = v00 + (v10 - v00) * sx, bot = v01 + (v11 - v01) * sx;
        dx = dsx * ((v10 - v00) * (1 - sy) + (v11 - v01) * sy);
        return top + (bot - top) * sy;
    }

    // ---- oil paint bristle texture: dense across, sparse along, tileable 1024×256 table (height + cross slope)
    public const int OW = 1024, OH = 256;
    static float[] oilHD;
    /// <summary>Bristle height and its cross derivative, interleaved (h0,d0,h1,d1...).</summary>
    public static float[] OilHD => oilHD ??= MakeOil();
    static readonly float[] L64 = MakeL64();
    static float[] MakeL64() { var r = new Random(41); var v = new float[64 * 64]; for (int i = 0; i < v.Length; i++) v[i] = (float)r.NextDouble(); return v; }

    /// <summary>Cheap smooth value noise (period 64, cache-resident lattice), 0..1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lo(float x, float y)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0, Y = (int)fy0;
        float fx = x - fx0, fy = y - fy0;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        int x0 = X & 63, x1 = (X + 1) & 63, y0 = (Y & 63) << 6, y1 = ((Y + 1) & 63) << 6;
        float a = L64[y0 | x0], b = L64[y0 | x1], c = L64[y1 | x0], d = L64[y1 | x1];
        float top = a + (b - a) * fx, bot = c + (d - c) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>Periodic value noise (lattice wraps at px×py) and its x derivative.</summary>
    static float PNoiseD(float x, float y, int px, int py, out float dx)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X0 = ((int)fx0 % px + px) % px, Y0 = ((int)fy0 % py + py) % py, X1 = (X0 + 1) % px, Y1 = (Y0 + 1) % py;
        float fx = x - fx0, fy = y - fy0;
        float sx = fx * fx * (3 - 2 * fx), sy = fy * fy * (3 - 2 * fy), dsx = 6 * fx * (1 - fx);
        float v00 = Hash(X0, Y0), v10 = Hash(X1, Y0), v01 = Hash(X0, Y1), v11 = Hash(X1, Y1);
        float top = v00 + (v10 - v00) * sx, bot = v01 + (v11 - v01) * sx;
        dx = dsx * ((v10 - v00) * (1 - sy) + (v11 - v01) * sy);
        return top + (bot - top) * sy;
    }
    static float Hash(int x, int y) => V[P[(P[x & 255] + (x >> 8) * 31 + y) & 255] ^ ((y >> 8) & 255)];

    static float[] MakeOil()
    {
        // X: 8 texture pixels = 1 noise unit (across), Y: 16 texture pixels = 1 unit (along)
        var hd = new float[OW * OH * 2];
        for (int y = 0; y < OH; y++)
            for (int x = 0; x < OW; x++)
            {
                float u = x / 8f, v = y / 16f;
                float h1 = PNoiseD(u, v, 128, 16, out float d1);
                float h2 = PNoiseD(u * 2 + 11, v * 2.5f + 3, 256, 40, out float d2);
                float h3 = PNoiseD(u * 5 + 29, v * 7 + 5, 640, 112, out float d3);
                hd[(y * OW + x) * 2] = 0.55f * h1 + 0.33f * h2 + 0.12f * h3;
                hd[(y * OW + x) * 2 + 1] = 0.55f * d1 + 0.33f * 2 * d2 + 0.12f * 5 * d3;
            }
        return hd;
    }

    /// <summary>Bilinear sample from the bristle table: height (h) and derivative (d).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SampO(float[] t, float x, float y, out float d)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0, Y = (int)fy0;
        float fx = x - fx0, fy = y - fy0;
        int x0 = (X & (OW - 1)) * 2, x1 = ((X + 1) & (OW - 1)) * 2, y0 = (Y & (OH - 1)) * OW * 2, y1 = ((Y + 1) & (OH - 1)) * OW * 2;
        float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
        int i00 = y0 + x0, i10 = y0 + x1, i01 = y1 + x0, i11 = y1 + x1;
        d = t[i00 + 1] * w00 + t[i10 + 1] * w10 + t[i01 + 1] * w01 + t[i11 + 1] * w11;
        return t[i00] * w00 + t[i10] * w10 + t[i01] * w01 + t[i11] * w11;
    }

    /// <summary>Tileable texture: (cell size px, weight) octaves + white noise, normalized to a mean of 0.5.</summary>
    static float[] MakePaper(int seed, (int cell, float amp)[] octs, float white, float std)
    {
        var r = new Random(seed);
        var a = new float[N * N];
        foreach (var (cell, amp) in octs)
        {
            int per = Math.Max(1, N / cell);
            var lat = new float[per * per];
            for (int i = 0; i < lat.Length; i++) lat[i] = (float)r.NextDouble() * amp;
            // smooth weights within a cell (same for all cells)
            var wt = new float[cell];
            for (int i = 0; i < cell; i++) { float t = (i + 0.5f) / cell; wt[i] = t * t * (3 - 2 * t); }
            for (int y = 0; y < N; y++)
            {
                int cy = y / cell, cy1 = (cy + 1) % per; float ty = wt[y % cell];
                for (int x = 0; x < N; x++)
                {
                    int cx = x / cell, cx1 = (cx + 1) % per; float tx = wt[x % cell];
                    float v00 = lat[cy * per + cx], v10 = lat[cy * per + cx1], v01 = lat[cy1 * per + cx], v11 = lat[cy1 * per + cx1];
                    float top = v00 + (v10 - v00) * tx, bot = v01 + (v11 - v01) * tx;
                    a[y * N + x] += top + (bot - top) * ty;
                }
            }
        }
        double mean = 0, var2 = 0;
        for (int i = 0; i < a.Length; i++) { a[i] += white * (float)r.NextDouble(); mean += a[i]; }
        mean /= a.Length;
        foreach (var v in a) var2 += (v - mean) * (v - mean);
        float sd = (float)Math.Sqrt(var2 / a.Length);
        for (int i = 0; i < a.Length; i++) a[i] = Math.Clamp(0.5f + (a[i] - (float)mean) / sd * std, 0, 1);
        return a;
    }

    /// <summary>Bilinear sample from a tileable texture (coordinates in texture pixels).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Samp(float[] t, float x, float y)
    {
        float fx0 = MathF.Floor(x), fy0 = MathF.Floor(y);
        int X = (int)fx0, Y = (int)fy0;
        float fx = x - fx0, fy = y - fy0;
        int x0 = X & 255, x1 = (X + 1) & 255, y0 = (Y & 255) << 8, y1 = ((Y + 1) & 255) << 8;
        float a = t[y0 | x0], b = t[y0 | x1], c = t[y1 | x0], d = t[y1 | x1];
        float top = a + (b - a) * fx, bot = c + (d - c) * fx;
        return top + (bot - top) * fy;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float S(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// A brush stroke. The stroke is swept into a "distance field": for each pixel the signed distance to the brush shape
/// (the deepest wins), the position along the stroke (u) and the cross position (s) are stored. This way overlapping
/// parts within the same stroke don't darken, there are no joint/bead marks, and fast movement leaves no gaps.
/// The field is kept lazily in 32×32 tiles (only touched tiles take memory; the pre-stroke pixels are also stored
/// tile by tile). On each update only the pixels whose value changed are regenerated with brush-specific shading
/// (bristle marks, paper tooth, wet edge...) and blended manually over the pre-stroke pixel.
/// </summary>
public sealed unsafe class Stroke : IDisposable
{
    const int TS = 32, TSh = 5, TM = 31, TN = TS * TS;

    sealed class Tile
    {
        public byte[] Mem; // pinned array: the GC collects it, no leak
        public ushort* Key, S, U;
        public byte* Ua, Ut, Dens, Clip, Chg, C;
        public uint* Pre;
        public int X0, Y0;
        public bool Dirty;
    }

    readonly Doc D; readonly Layer L; readonly BrushKind K;
    readonly float size, opacity; readonly SKColor color;
    readonly SKPath clip; readonly bool rectClip; readonly SKRectI bounds;
    readonly int W, H, TX, TY;
    readonly float hw, band, mulAmt, oilTau, oilF1, bristle;
    bool redab, onlyDab;
    readonly int keySat; // a pixel that reached this depth no longer changes (shading is saturated)
    readonly Tile[] tiles;
    readonly List<Tile> touched = new(), dirtyList = new();
    readonly int offPre, offKey, offS, offU, offUa, offUt, offDens, offClip, offChg, offC, nC, tileBytes;
    SKBitmap clipBmp; SKCanvas clipCanvas; SKPaint clipPaint;
    readonly List<SKPoint> pts = new();
    SKPoint lastLocal, lastMid;
    float travelled;
    readonly Random rnd = new();
    readonly float ox, oy; // per-stroke texture offset
    readonly float cr, cg, cb; // brush color (graphite tone for the pencil)
    readonly float xa, xb, xc, ya, yb, yc; // layer → document (the paper texture stays in document coordinates)
    SKRectI allDirty; bool ended;

    public SKPoint Last => pts.Count > 0 ? pts[^1] : default;

    bool Nib => K is BrushKind.Marker or BrushKind.Calligraphy;
    bool Params => K is BrushKind.Marker or BrushKind.Oil or BrushKind.Pastel or BrushKind.Pencil;

    Stroke(Doc d, BrushKind k, SKColor col, float sz, float op)
    {
        D = d; L = d.Active; K = k; size = Math.Max(1f, sz); color = col; opacity = Math.Clamp(op, 0.01f, 1f) * (k == BrushKind.Eraser ? 1 : col.Alpha / 255f);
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
        band = K switch
        {
            BrushKind.Pastel => Math.Min(hw * 0.55f, Math.Max(1.5f, hw * 0.3f)),
            BrushKind.Oil => Math.Min(hw * 0.4f, Math.Max(1.5f, hw * 0.2f)),
            BrushKind.Watercolor => Math.Max(0.4f, hw * 0.3f),
            _ => 1f
        };
        oilTau = Math.Max(2500f, hw * 120f);
        oilF1 = (4 + hw * 0.33f) / (2 * hw);
        float esat = K switch
        {
            BrushKind.Oil => 1e6f,
            BrushKind.Marker => 2.3f,
            BrushKind.Pastel => band + 1.6f,
            BrushKind.Watercolor => band * 0.8f + 0.6f + Math.Max(6f * WetRimW, 4.6f * WetRimW2) + 0.05f,
            _ => 1.02f
        };
        keySat = esat > 1000 ? 65536 : Key(0.5f - esat);
        bristle = BrushTex.S(1.5f, 6f, hw); // so bristle gaps don't make a dashed line with a small oil brush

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
        offKey = offS = offU = offUa = offUt = offDens = offClip = offC = -1;
        // position-dependent texture values (constant over the stroke) are computed once, when the pixel is first painted, and stored
        nC = k switch { BrushKind.Watercolor => 4, BrushKind.Pastel => 2, BrushKind.Pencil => 1, _ => 0 };
        if (nC > 0) { offC = off; off += TN * nC; }
        if (k == BrushKind.Spray) { offDens = off; off += TN; }
        else
        {
            offKey = off; off += TN * 2;
            if (Params) { offS = off; off += TN * 2; offU = off; off += TN * 2; }
            if (k == BrushKind.Oil) { offUa = off; off += TN; offUt = off; off += TN; }
        }
        if (!rectClip) { offClip = off; off += TN; }
        offChg = off; off += TN;
        tileBytes = off;

        ox = (float)rnd.NextDouble() * 200; oy = (float)rnd.NextDouble() * 200;
        float r = col.Red, g = col.Green, b = col.Blue;
        if (k == BrushKind.Pencil)
        {
            // graphite: a slightly grayed and lightened tone
            float lum = 0.3f * r + 0.59f * g + 0.11f * b;
            r = r + (lum - r) * 0.3f; g = g + (lum - g) * 0.3f; b = b + (lum - b) * 0.3f;
            r = 30 + r * 0.86f; g = 30 + g * 0.86f; b = 34 + b * 0.86f;
        }
        cr = r; cg = g; cb = b;

        // transparent paints (marker, watercolor, pencil) darken like multiply; very light colors (white) still cover
        float l = (0.3f * col.Red + 0.59f * col.Green + 0.11f * col.Blue) / 255f;
        mulAmt = k is BrushKind.Marker or BrushKind.Watercolor or BrushKind.Pencil ? 1 - BrushTex.S(0.72f, 0.97f, l) : 0;
        if (k == BrushKind.Marker) mulAmt *= 0.88f;
    }

    readonly SKMatrix toLocal;

    // textures are prepared in the background so the first stroke doesn't wait (generating them twice gives the same result)
    static Stroke() => ThreadPool.QueueUserWorkItem(_ => { _ = BrushTex.OilHD; _ = BrushTex.Fine; _ = BrushTex.Tooth; });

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
            S = offS >= 0 ? (ushort*)(p + offS) : null, U = offU >= 0 ? (ushort*)(p + offU) : null,
            Ua = offUa >= 0 ? p + offUa : null, Ut = offUt >= 0 ? p + offUt : null,
            Dens = offDens >= 0 ? p + offDens : null, Clip = offClip >= 0 ? p + offClip : null,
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Put(Tile T, int x, int y, int i, float sd, float s, float un)
    {
        int old = T.Key[i];
        if (old >= keySat) return;
        int k = Key(sd);
        if (old == 0 && T.C != null && k > old) FirstTouch(T, x, y, i);
        if (T.S == null)
        {
            if (k <= old) return;
            T.Key[i] = (ushort)k; Mark(T, i);
            return;
        }
        if (old != 0 && sd < 0.5f)
        {
            int dui = ((int)(un * 2) - T.U[i]) & 0xFFFF;
            if (dui > 32768) dui = 65536 - dui;
            if (dui * 0.5f > 1.2f * hw + 3)
            {
                // another pass of the same stroke
                if (T.Ua != null)
                {
                    // oil paint: the old pass "dries" underneath and the new one goes on top (the lower one shows through its dry gaps)
                    float eo = 0.5f - Sd(old);
                    if (eo > 0)
                    {
                        OilSample(eo, (T.S[i] - 32767.5f) / 32767.5f, T.U[i] * 0.5f, out float a0, out float t0);
                        float ua = T.Ua[i] / 255f, ut = (T.Ut[i] - 128) / 127f;
                        float an = a0 + ua * (1 - a0);
                        float tn = an > 0.001f ? (t0 * a0 + ut * ua * (1 - a0)) / an : 0;
                        T.Ua[i] = (byte)(an * 255 + 0.5f); T.Ut[i] = (byte)(Math.Clamp(tn, -1, 1) * 127 + 128);
                    }
                    T.Key[i] = (ushort)k; SetSU(T, i, s, un); Mark(T, i);
                    return;
                }
                // pastel/marker/pencil: add the depths at the seam where two passes meet (so edge roughness leaves no white line)
                if (Sd(old) < 0.5f) k = Math.Max(k, Key(Sd(old) + sd - 0.5f));
            }
        }
        if (k < old || (k == old && !redab)) return;
        T.Key[i] = (ushort)k; SetSU(T, i, s, un); Mark(T, i);
    }

    /// <summary>Wet edge: a thin dark line at the edge and a wider, slight darkening towards the inside.</summary>
    float WetRimW => Math.Max(0.7f, hw * 0.035f);
    float WetRimW2 => Math.Max(1.5f, hw * 0.12f);

    /// <summary>Computes the position-dependent texture values (paper texture, edge waviness...) once, in document coordinates.</summary>
    void FirstTouch(Tile T, int x, int y, int i)
    {
        float px = x + 0.5f, py = y + 0.5f;
        float gx = xa * px + xb * py + xc, gy = ya * px + yb * py + yc;
        byte* c = T.C + i * nC;
        switch (K)
        {
            case BrushKind.Watercolor:
            {
                float se = 1 / Math.Max(7f, hw * 1.6f), sm = 1 / Math.Max(10f, hw * 1.1f);
                // low-frequency edge waviness: the edge stays irregular but smooth and antialiased
                float n1 = BrushTex.Noise(gx * se + ox, gy * se + oy);
                float n2 = BrushTex.Noise(gx * se * 3.1f + oy, gy * se * 3.1f + ox);
                float pool = BrushTex.Noise(gx * se * 2.2f + 40, gy * se * 2.2f + 11);
                float mo = 0.65f * BrushTex.Noise(gx * sm + oy, gy * sm + ox) + 0.35f * BrushTex.Noise(gx * sm * 2.7f + ox, gy * sm * 2.7f + 5);
                float gr = BrushTex.Samp(BrushTex.Fine, gx - 0.5f, gy - 0.5f);
                c[0] = (byte)(Math.Clamp(0.75f * n1 + 0.25f * n2, 0, 1) * 255 + 0.5f);
                c[1] = (byte)(Math.Clamp(pool, 0, 1) * 255 + 0.5f);
                c[2] = (byte)(Math.Clamp(mo, 0, 1) * 255 + 0.5f);
                c[3] = (byte)(Math.Clamp(gr, 0, 1) * 255 + 0.5f);
                break;
            }
            case BrushKind.Pastel:
            {
                float rag = 0.6f * BrushTex.Noise(gx * 0.2f + ox, gy * 0.2f + oy) + 0.4f * BrushTex.Noise(gx * 0.5f + oy, gy * 0.5f + ox);
                c[0] = (byte)(Math.Clamp(rag, 0, 1) * 255 + 0.5f);
                c[1] = (byte)(Math.Clamp(BrushTex.Samp(BrushTex.Tooth, gx * 0.7f, gy * 0.7f), 0, 1) * 255 + 0.5f);
                break;
            }
            case BrushKind.Pencil:
            {
                var fine = BrushTex.Fine;
                float g = BrushTex.Samp(fine, gx - 0.5f, gy - 0.5f);
                float lowAmt = BrushTex.S(4f, 12f, hw);
                if (lowAmt > 0) g += (BrushTex.Samp(fine, gx * 0.42f + 91, gy * 0.42f + 37) - g) * lowAmt * 0.65f;
                c[0] = (byte)(Math.Clamp(g, 0, 1) * 255 + 0.5f);
                break;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void SetSU(Tile T, int i, float s, float un)
    {
        T.S[i] = (ushort)(Math.Clamp(s, -1, 1) * 32767.5f + 32767.5f);
        T.U[i] = (ushort)((int)(un * 2) & 0xFFFF);
    }

    /// <summary>Round tip: distance to the a→b capsule. s = signed distance perpendicular to the segment / radius.</summary>
    void SweepRound(SKPoint a, SKPoint b, float u0, float u1)
    {
        float R = hw + 1.5f;
        var r = Box(a, b, R + 1);
        if (r.IsEmpty) return;
        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, len = MathF.Sqrt(l2);
        float mx = 0, my = 0, nx = 0, ny = 1;
        if (len > 1e-4f) { mx = dx / len; my = dy / len; nx = -my; ny = mx; }
        float inv = l2 > 1e-8f ? 1 / l2 : 0, R2 = R * R, ihw = 1 / hw, du = u1 - u0;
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
                        Put(T, x, y, rowI | (x & TM), MathF.Sqrt(d2) - hw, (qx * nx + qy * ny) * ihw, u0 + t * du);
                    }
                }
            }
    }

    /// <summary>Flat tip (marker, calligraphy): an angled rectangular tip is swept along a→b (convex polygon + corner rounding).</summary>
    void SweepNib(SKPoint a, SKPoint b, float u0, float u1)
    {
        float angle, hx, hy, rc;
        if (K == BrushKind.Calligraphy) { angle = 40; rc = Math.Max(0.6f, hw * 0.07f); hx = hw - rc; hy = 0; }
        else { angle = 30; rc = Math.Max(0.9f, hw * 0.14f); hx = hw - rc; hy = Math.Max(0, hw * 0.56f - rc); }
        float ang = angle * MathF.PI / 180;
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

        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, len = MathF.Sqrt(l2);
        float mx = len > 1e-4f ? dx / len : 0, my = len > 1e-4f ? dy / len : 0;
        float inv = l2 > 1e-8f ? 1 / l2 : 0;
        float lim = rc + 1.5f, ihw = 1 / hw, du = u1 - u0;
        bool par = Params;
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
                        if (par)
                        {
                            float qx = px - a.X, qy = py - a.Y;
                            float s = len > 1e-4f ? (qx * -my + qy * mx) * ihw : 0;
                            float t = len > 1e-4f ? Math.Clamp((qx * mx + qy * my) / len, 0, 1) : 0;
                            Put(T, x, y, i, sd, s, u0 + t * du);
                        }
                        else Put(T, x, y, i, sd, 0, 0);
                    }
                }
            }
    }

    /// <summary>Oil paint sample: e = depth from the edge (+0.5), s = across (-1..1), u = px along the stroke.
    /// Output: coverage and tone (-1 dark .. +1 light).</summary>
    void OilSample(float e, float s, float u, out float a, out float tone)
    {
        float hs = s * hw, ul = u / Math.Max(4f, hw * 2);
        // bristle height: noise that is dense across and changes very slowly along (+ cross derivative → lighting).
        // The number of bristle bundles grows with brush size, but so does the bundle width (~2 px on a small brush, ~4-5 px on a large one).
        float f1 = oilF1;
        // lengthwise curvature: keeps the bristles from being perfectly parallel (the cross shift changes slowly along the stroke)
        float lo = BrushTex.Lo(ul * 0.5f + oy, hs * 0.04f + 3.7f) - 0.5f;
        float wob = lo * 2.4f;
        float hsw = hs * f1 + wob;
        var tab = BrushTex.OilHD;
        float X = hsw * 8 + ox * 8, Y = ul * 2.56f + oy * 16;
        float hgt = BrushTex.SampO(tab, X, Y, out float dh);
        float slope = dh * f1; // 1/px
        float ut = u / oilTau;
        float load = 0.5f + 0.5f / (1 + ut * (1 + ut * (0.5f + ut * 0.1667f))); // ≈ exp(-u/tau)
        // edge roughness: in places a few bristles stick out or fall short; a mix of low-frequency (across) and bristle-frequency noise
        float rn = 0.6f * BrushTex.Lo(hs * 0.12f + 77, ul * 0.9f + ox) + 0.4f * (1 - hgt); // short bristles end earlier at the edge
        float rag = band * (0.1f + 0.9f * rn) * (0.25f + 0.75f * bristle);
        float c = Math.Clamp(e - rag, 0, 1);
        float s2 = s * s;
        float th = (1 - load) * (0.75f + 0.35f * s2) + 0.06f * s2;
        th = Math.Min(th, 0.36f + 0.24f * s2) * bristle; // keep the middle at least ~75% covered
        a = c * BrushTex.S(th - 0.07f, th + 0.07f, hgt);
        float lit = Math.Clamp(slope * 2.4f, -1, 1) * (0.45f + 0.55f * load) * bristle;
        float val = lo; // slow tone variation along the stroke
        tone = Math.Clamp(0.16f * (hgt - 0.5f) * 2 * bristle + 0.14f * val + (lit > 0 ? lit * 0.38f : lit * 0.3f), -1, 1);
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
        float len = SKPoint.Distance(a, b);
        if (Nib) SweepNib(a, b, travelled, travelled + len); else SweepRound(a, b, travelled, travelled + len);
        travelled += len;
    }

    /// <summary>Splits a quadratic curve into enough segments to keep the flatness error small, and sweeps them.</summary>
    void Curve(SKPoint a, SKPoint c, SKPoint b)
    {
        float devx = a.X - 2 * c.X + b.X, devy = a.Y - 2 * c.Y + b.Y;
        float dev = MathF.Sqrt(devx * devx + devy * devy) / 4;
        float len = SKPoint.Distance(a, c) + SKPoint.Distance(c, b);
        float tol = Math.Max(0.15f, hw * 0.004f); // on a large brush a deviation below 1 px at the edge is invisible
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dev / tol)), 1, 64);
        // avoid very long segments on textured brushes so u flows smoothly along the curve
        if (Params && !Nib) steps = Math.Max(steps, Math.Min(64, (int)(len / Math.Max(6, hw))));
        var prev = a;
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1 - t;
            var q = new SKPoint(u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y);
            Seg(prev, q);
            prev = q;
        }
    }

    // ---------------------------------------------------------------- spray

    void SprayAt(SKPoint c)
    {
        float R = hw;
        int count = (int)Math.Clamp(R * R * 0.3f, 6, 4000);
        float dr0 = Math.Max(0.55f, hw * 0.016f);
        float sigma = R * 0.48f;
        for (int i = 0; i < count; i++)
        {
            double u1 = 1 - rnd.NextDouble(), u2 = rnd.NextDouble();
            float rr = sigma * (float)Math.Sqrt(-2 * Math.Log(u1));
            if (rr > R) { rr = R * (float)rnd.NextDouble(); }
            float ang = (float)(u2 * Math.PI * 2);
            float x = c.X + MathF.Cos(ang) * rr, y = c.Y + MathF.Sin(ang) * rr;
            float dr = dr0 * (0.55f + 0.9f * (float)rnd.NextDouble());
            float amt = 0.35f + 0.55f * (float)rnd.NextDouble();
            Splat(x, y, dr, amt);
        }
    }

    void Splat(float x, float y, float dr, float amt)
    {
        if (dr <= 1f)
        {
            float w = amt * Math.Min(1f, MathF.PI * dr * dr) * 255;
            float fx = x - 0.5f, fy = y - 0.5f;
            int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
            float tx = fx - x0, ty = fy - y0;
            Acc(x0, y0, w * (1 - tx) * (1 - ty)); Acc(x0 + 1, y0, w * tx * (1 - ty));
            Acc(x0, y0 + 1, w * (1 - tx) * ty); Acc(x0 + 1, y0 + 1, w * tx * ty);
            return;
        }
        int l = (int)MathF.Floor(x - dr - 1), t = (int)MathF.Floor(y - dr - 1), rgt = (int)MathF.Ceiling(x + dr + 1), btm = (int)MathF.Ceiling(y + dr + 1);
        for (int yy = t; yy < btm; yy++)
            for (int xx = l; xx < rgt; xx++)
            {
                float ddx = xx + 0.5f - x, ddy = yy + 0.5f - y;
                float cov = Math.Clamp(dr + 0.5f - MathF.Sqrt(ddx * ddx + ddy * ddy), 0, 1);
                if (cov > 0) Acc(xx, yy, amt * cov * 255);
            }
    }

    void Acc(int x, int y, float v)
    {
        if (x < bounds.Left || y < bounds.Top || x >= bounds.Right || y >= bounds.Bottom) return;
        int add = (int)(v + 0.5f);
        if (add <= 0) return;
        var T = GetTile(x >> TSh, y >> TSh);
        int i = ((y & TM) << TSh) | (x & TM);
        byte* p = T.Dens + i;
        if (*p == 255) return;
        *p = (byte)Math.Min(255, *p + add);
        Mark(T, i);
    }

    // ---------------------------------------------------------------- painting

    void Flush()
    {
        if (dirtyList.Count == 0) return;
        var acc = SKRectI.Empty;
        uint* lp = (uint*)L.Bmp.GetPixels(); int lrw = L.Bmp.RowBytes >> 2;
        foreach (var T in dirtyList)
        {
            var tr = SKRectI.Intersect(new SKRectI(T.X0, T.Y0, T.X0 + TS, T.Y0 + TS), bounds);
            if (!tr.IsEmpty) { Composite(T, tr, lp, lrw); acc = Pix.Union(acc, tr); }
            T.Dirty = false;
        }
        dirtyList.Clear();
        if (!acc.IsEmpty) D.NotifyLayerPixels(L, acc);
    }

    /// <summary>Shades the changed pixels in the tile and blends them over the pre-stroke pixel:
    /// out = lerp(SrcOver, Multiply, mulAmt) — gives the same color whether the destination is transparent or opaque.</summary>
    void Composite(Tile T, SKRectI tr, uint* lp, int lrw)
    {
        float op = opacity, m = mulAmt;
        float R = cr, G = cg, B = cb;
        bool erase = K == BrushKind.Eraser;
        float invW = 1 / Math.Max(4f, hw * 2);
        float rimW = WetRimW, rimW2 = WetRimW2;
        float pastSmall = 1 - BrushTex.S(1.5f, 5f, hw);
        for (int y = tr.Top; y < tr.Bottom; y++)
        {
            int rowI = (y & TM) << TSh;
            uint* orow = lp + (long)y * lrw;
            for (int x = tr.Left; x < tr.Right; x++)
            {
                int i = rowI | (x & TM);
                if (T.Chg[i] == 0) continue;
                T.Chg[i] = 0;
                float a = 0, pr = R, pg = G, pb = B;
                if (K == BrushKind.Spray) a = T.Dens[i] / 255f;
                else
                {
                    int k = T.Key[i];
                    float e = k == 0 ? -1 : 0.5f - Sd(k); // distance inward from the edge + 0.5
                    switch (K)
                    {
                        case BrushKind.Marker:
                        {
                            if (e <= 0) break;
                            float s = (T.S[i] - 32767.5f) / 32767.5f, u = T.U[i] * 0.5f;
                            // felt tip marks: fine fibers along the stroke + slow ink variation, slight buildup at the edge
                            float st = BrushTex.Noise(s * hw * 0.55f + ox, u * invW * 0.3f + oy);
                            float st2 = BrushTex.Noise(s * hw * 1.6f + oy, u * invW * 1.1f + ox);
                            float rim = 1 - BrushTex.S(0.5f, 2.2f, e);
                            float dn = 0.955f + 0.028f * (st - 0.5f) * 2 + 0.018f * (st2 - 0.5f) * 2 + 0.04f * rim;
                            a = Math.Min(1, e) * Math.Clamp(dn, 0, 1);
                            break;
                        }
                        case BrushKind.Pencil:
                        {
                            if (e <= 0) break;
                            float s = (T.S[i] - 32767.5f) / 32767.5f;
                            float g = T.C[i] / 255f;
                            float press = 1 - 0.35f * s * s;
                            float t = BrushTex.S(0.18f, 0.78f, g * 0.9f + press * 0.45f - 0.22f);
                            a = Math.Min(1, e) * (0.32f + 0.68f * t);
                            break;
                        }
                        case BrushKind.Pastel:
                        {
                            if (e <= 0) break;
                            byte* cc = T.C + i * 2;
                            // edge: rough but with a 1.5 px soft transition (no pixel staircase)
                            float c = Math.Clamp((e - cc[0] / 255f * band) * 0.66f, 0, 1);
                            if (c <= 0) break;
                            float s = (T.S[i] - 32767.5f) / 32767.5f, u = T.U[i] * 0.5f;
                            float tooth = cc[1] / 255f;
                            float streak = BrushTex.Noise(s * hw * 0.35f + ox, u * invW * 0.6f + oy);
                            float press = 0.8f - 0.2f * s * s + 0.2f * (streak - 0.5f) + 0.25f * pastSmall;
                            float th = 1 - press;
                            // crayon: the peaks of the paper tooth fill up, very little paint stays in the pits
                            a = c * (0.1f + 0.9f * BrushTex.S(th - 0.2f, th + 0.2f, tooth));
                            break;
                        }
                        case BrushKind.Oil:
                        {
                            float ua = T.Ua[i] / 255f, ut = (T.Ut[i] - 128) / 127f, tone = ut;
                            a = ua;
                            if (e > 0)
                            {
                                OilSample(e, (T.S[i] - 32767.5f) / 32767.5f, T.U[i] * 0.5f, out float a1, out float t1);
                                a = a1 + ua * (1 - a1);
                                tone = a > 0.001f ? (t1 * a1 + ut * ua * (1 - a1)) / a : 0;
                            }
                            if (tone > 0) { pr = R + (255 - R) * tone; pg = G + (255 - G) * tone; pb = B + (255 - B) * tone; }
                            else { float f = 1 + tone; pr = R * f; pg = G * f; pb = B * f; }
                            break;
                        }
                        case BrushKind.Watercolor:
                        {
                            if (e <= 0) break;
                            byte* cc = T.C + i * 4;
                            float f = e - band * 0.8f * (cc[0] / 255f);
                            if (f <= 0) break;
                            // wet edge: pigment collected at the edge, decays exponentially inward; its density varies along the edge
                            float pool = 0.7f + 0.3f * (cc[1] / 255f);
                            float fe = Math.Max(0, f - 0.6f);
                            float rim = (0.72f * MathF.Exp(-fe / rimW) + 0.28f * MathF.Exp(-fe / rimW2)) * pool;
                            float baseD = 0.3f + 0.22f * (cc[2] / 255f);
                            float dn = (baseD + (0.9f - baseD) * rim) * (0.84f + 0.32f * (cc[3] / 255f));
                            a = Math.Min(1, f) * Math.Clamp(dn, 0, 1);
                            break;
                        }
                        default:
                            if (e > 0) a = Math.Min(1, e);
                            break;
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
                    float sb = pb * a, sg = pg * a, sr = pr * a;
                    ob = sb + db * ia; og = sg + dg * ia; orr = sr + dr * ia;
                    if (m > 0) { ob += m * sb * (db / 255f - da); og += m * sg * (dg / 255f - da); orr += m * sr * (dr / 255f - da); }
                    oa = a * 255 + da255 * ia;
                }
                int A = Math.Min(255, (int)(oa + 0.5f));
                int Rr = Math.Clamp((int)(orr + 0.5f), 0, A), Gg = Math.Clamp((int)(og + 0.5f), 0, A), Bb = Math.Clamp((int)(ob + 0.5f), 0, A);
                orow[x] = (uint)(Bb | (Gg << 8) | (Rr << 16) | (A << 24));
            }
        }
    }

    // ---------------------------------------------------------------- public interface

    public void Add(SKPoint p)
    {
        if (ended) return;
        var q = toLocal.MapPoint(p);
        if (pts.Count == 0)
        {
            pts.Add(p); lastLocal = q; lastMid = q;
            if (K == BrushKind.Spray) SprayAt(q); else { Seg(q, q); onlyDab = true; }
            Flush();
            return;
        }
        float minD = Math.Max(0.35f, hw * 0.04f);
        if (SKPoint.Distance(lastLocal, q) < minD) return;
        pts.Add(p);
        if (K == BrushKind.Spray)
        {
            float step = Math.Max(1.5f, hw * 0.3f);
            int n = Math.Max(1, (int)(SKPoint.Distance(lastLocal, q) / step));
            for (int i = 1; i <= n; i++) SprayAt(lastLocal + new SKPoint((q.X - lastLocal.X) * i / n, (q.Y - lastLocal.Y) * i / n));
        }
        else
        {
            var mid = new SKPoint((lastLocal.X + q.X) / 2, (lastLocal.Y + q.Y) / 2);
            redab = onlyDab; // lets the first segment fix the s/u values of the initial, directionless dab
            Curve(lastMid, lastLocal, mid);
            redab = onlyDab = false;
            lastMid = mid;
        }
        lastLocal = q;
        Flush();
    }

    /// <summary>Shift+click: straight line from the previous point.</summary>
    public void Line(SKPoint a, SKPoint b)
    {
        if (ended) return;
        var qa = toLocal.MapPoint(a); var qb = toLocal.MapPoint(b);
        if (K == BrushKind.Spray)
        {
            float step = Math.Max(1.5f, hw * 0.3f);
            int n = Math.Max(1, (int)(SKPoint.Distance(qa, qb) / step));
            for (int i = 0; i <= n; i++) SprayAt(qa + new SKPoint((qb.X - qa.X) * i / n, (qb.Y - qa.Y) * i / n));
        }
        else Seg(qa, qb);
        pts.Clear(); pts.Add(b); lastLocal = qb; lastMid = qb;
        Flush();
    }

    public void Tick()
    {
        if (ended || K != BrushKind.Spray || pts.Count == 0) return;
        SprayAt(lastLocal);
        Flush();
    }

    public void End()
    {
        if (ended) return;
        ended = true;
        try
        {
            if (K != BrushKind.Spray && pts.Count >= 2 && SKPoint.Distance(lastMid, lastLocal) > 0.01f)
            {
                Seg(lastMid, lastLocal);
                Flush();
            }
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
            Array.Clear(tiles); touched.Clear(); dirtyList.Clear();
            clipCanvas?.Dispose(); clipBmp?.Dispose(); clipPaint?.Dispose();
            clip.Dispose();
            D.Undo.EndGroup();
        }
    }

    public void Dispose() => End();
}
