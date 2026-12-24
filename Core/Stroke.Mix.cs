using System.Numerics;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Painter;

/// <summary>What a mixing stroke did to a cell: new color = Keep × old color + Add. O is the old color, In the part of the cell inside the canvas.</summary>
sealed class MixCells
{
    public readonly Vector4[] O, Add; public readonly float[] Keep, In;
    public MixCells(int n) { O = new Vector4[n]; Add = new Vector4[n]; Keep = new float[n]; In = new float[n]; Array.Fill(Keep, 1); }
}

/// <summary>
/// The blender and the wet brush. The brush carries a small soft picture of the colors it touched: at every little step it takes in a
/// bit of what is under it (slightly blurred) and leaves a bit of what it carries. Dragged from one color into another this gives a
/// smooth gradient; rubbed along an edge it softens the edge.
/// Everything the brush leaves is smooth, so it is computed on a grid of 1 to 16 pixel cells (about 24-48 cells per radius) and only
/// the last step, new = Keep × old + Add, runs on full-size pixels. That keeps large brushes fast.
/// Colors are mixed in Oklab (even steps to the eye, no dark band between two bright colors) and weighted by their alpha
/// (transparent pixels have no color, so no dark fringes).
/// </summary>
public sealed unsafe partial class Stroke
{
    int gs, g, cn;              // cell size 2^gs = g pixels, cells per tile side
    int wn, wr;                 // window side and radius in cells
    Vector4[] win, carry, tmp;  // colors under the window, colors on the brush, scratch
    float[] winIn, tmpIn;
    int winX, winY; bool allIn;
    SKPoint mixAt; float mixLeft, mixStep;
    Vector4 paint;
    float take, leave, refill;  // per radius of travel
    int blurR;

    void MixInit()
    {
        gs = 0; while (gs < 4 && hw / (1 << (gs + 1)) >= 24) gs++;
        g = 1 << gs; cn = TS >> gs;
        wr = (int)MathF.Ceiling(hw / g) + 2; wn = wr * 2 + 1;
        win = new Vector4[wn * wn]; carry = new Vector4[wn * wn]; tmp = new Vector4[wn * wn]; winIn = new float[wn * wn]; tmpIn = new float[wn * wn];
        mixStep = Math.Max(0.5f, hw * 0.09f);
        paint = Oklab.From(color.WithAlpha(255));
        float s = opacity;
        if (K == BrushKind.Blender)
        {
            // stronger = carries the color further and covers more of what was there
            take = 1 / (0.35f + 1.5f * s * s); leave = 1.6f + 3f * s; refill = 0;
            blurR = (int)MathF.Round(hw / g * 0.38f);
        }
        else { take = 1.7f; leave = 9f; refill = 0.55f; blurR = (int)MathF.Round(hw / g * 0.22f); }
    }

    MixCells Cells(int tx, int ty)
    {
        var T = GetTile(tx, ty);
        if (T.Mix != null) return T.Mix;
        var m = T.Mix = new MixCells(cn * cn);
        for (int cy = 0; cy < cn; cy++)
            for (int cx = 0; cx < cn; cx++)
            {
                int x0 = Math.Max(T.X0 + (cx << gs), bounds.Left), x1 = Math.Min(T.X0 + ((cx + 1) << gs), bounds.Right);
                int y0 = Math.Max(T.Y0 + (cy << gs), bounds.Top), y1 = Math.Min(T.Y0 + ((cy + 1) << gs), bounds.Bottom);
                int n = Math.Max(0, x1 - x0) * Math.Max(0, y1 - y0), i = cy * cn + cx;
                if (n == 0) continue;
                var sum = Vector4.Zero;
                for (int y = y0; y < y1; y++) { uint* p = T.Pre + ((y - T.Y0) << TSh) - T.X0; for (int x = x0; x < x1; x++) sum += Oklab.From(p[x]); }
                m.O[i] = sum / n; m.In[i] = n / (float)(g * g);
            }
        return m;
    }

    /// <summary>Runs over the cells of the window, tile by tile: f(cells, index of the first cell, index in the window, count).</summary>
    void EachRun(Action<MixCells, int, int, int> f)
    {
        int cs = TSh - gs, mask = cn - 1, maxX = (W + g - 1) >> gs, maxY = (H + g - 1) >> gs;
        int xa = Math.Max(winX, 0), xb = Math.Min(winX + wn, maxX);
        for (int y = Math.Max(winY, 0); y < Math.Min(winY + wn, maxY); y++)
            for (int x = xa; x < xb;)
            {
                int tx = x >> cs, end = Math.Min(xb, (tx + 1) << cs);
                f(Cells(tx, y >> cs), ((y & mask) * cn) + (x & mask), (y - winY) * wn + x - winX, end - x);
                x = end;
            }
    }

    /// <summary>Puts the window around p and reads the colors that are there now.</summary>
    void Gather(SKPoint p)
    {
        winX = (int)MathF.Floor(p.X / g) - wr; winY = (int)MathF.Floor(p.Y / g) - wr;
        Array.Clear(win); Array.Clear(winIn);
        EachRun((m, c, w, n) =>
        {
            for (int j = 0; j < n; j++) { win[w + j] = (m.O[c + j] * m.Keep[c + j] + m.Add[c + j]) * m.In[c + j]; winIn[w + j] = m.In[c + j]; }
        });
        allIn = true; foreach (var v in winIn) if (v < 1) { allIn = false; break; }
        // soft copy: three box blurs; cells outside the canvas don't count
        for (int k = 0; k < 3 && blurR > 0; k++)
        {
            BoxH(win, tmp); BoxV(tmp, win);
            if (!allIn) { BoxH(winIn, tmpIn); BoxV(tmpIn, winIn); }
        }
        if (!allIn) for (int i = 0; i < win.Length; i++) win[i] = winIn[i] > 1e-4f ? win[i] / winIn[i] : Vector4.Zero;
    }

    void BoxH(Vector4[] s, Vector4[] d)
    {
        int n = wn, r = Math.Min(blurR, n - 1);
        for (int y = 0; y < n; y++)
        {
            int o = y * n; var sum = Vector4.Zero; int cnt = 0;
            for (int x = 0; x < r; x++) { sum += s[o + x]; cnt++; }
            for (int x = 0; x < n; x++)
            {
                if (x + r < n) { sum += s[o + x + r]; cnt++; }
                if (x - r - 1 >= 0) { sum -= s[o + x - r - 1]; cnt--; }
                d[o + x] = sum / cnt;
            }
        }
    }
    void BoxV(Vector4[] s, Vector4[] d)
    {
        int n = wn, r = Math.Min(blurR, n - 1); Span<Vector4> sum = stackalloc Vector4[n]; sum.Clear(); int cnt = 0;
        for (int y = 0; y < r; y++) { cnt++; for (int x = 0; x < n; x++) sum[x] += s[y * n + x]; }
        for (int y = 0; y < n; y++)
        {
            if (y + r < n) { cnt++; int o = (y + r) * n; for (int x = 0; x < n; x++) sum[x] += s[o + x]; }
            if (y - r - 1 >= 0) { cnt--; int o = (y - r - 1) * n; for (int x = 0; x < n; x++) sum[x] -= s[o + x]; }
            float f = 1f / cnt; int q = y * n;
            for (int x = 0; x < n; x++) d[q + x] = sum[x] * f;
        }
    }
    void BoxH(float[] s, float[] d)
    {
        int n = wn, r = Math.Min(blurR, n - 1);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++) { float a = 0; int c = 0; for (int k = Math.Max(0, x - r); k <= Math.Min(n - 1, x + r); k++) { a += s[y * n + k]; c++; } d[y * n + x] = a / c; }
    }
    void BoxV(float[] s, float[] d)
    {
        int n = wn, r = Math.Min(blurR, n - 1);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++) { float a = 0; int c = 0; for (int k = Math.Max(0, y - r); k <= Math.Min(n - 1, y + r); k++) { a += s[k * n + x]; c++; } d[y * n + x] = a / c; }
    }

    void MixStart(SKPoint p)
    {
        mixAt = p; mixLeft = mixStep;
        if (K == BrushKind.WetPaint) { Array.Fill(carry, paint); Gather(p); Drop(p, 0.25f); }
        else { Gather(p); Array.Copy(win, carry, win.Length); }
    }

    void MixLine(SKPoint a, SKPoint b)
    {
        float len = SKPoint.Distance(a, b), at = mixLeft;
        for (; at <= len; at += mixStep) MixTo(a + new SKPoint((b.X - a.X) * at / len, (b.Y - a.Y) * at / len));
        mixLeft = at - len;
    }

    void MixEnd()
    {
        if (K == BrushKind.WetPaint && pts.Count == 1) Drop(mixAt, 0.5f); // a click leaves a full dab
    }

    void MixTo(SKPoint p)
    {
        int ox0 = winX, oy0 = winY; var old = mixAt;
        Gather(p);
        // the carried picture moves with the brush: shift it by the fraction of a cell the window didn't move
        float sx = (p.X / g - winX) - (old.X / g - ox0), sy = (p.Y / g - winY) - (old.Y / g - oy0);
        Shift(sx, sy);
        mixAt = p;
        float d = SKPoint.Distance(old, p) / hw, kt = 1 - MathF.Exp(-take * d), kr = 1 - MathF.Exp(-refill * d);
        if (K == BrushKind.Blender) for (int i = 0; i < carry.Length; i++) carry[i] += (win[i] - carry[i]) * kt;
        else for (int i = 0; i < carry.Length; i++)
        {
            // only color is taken in, never transparency: the paint always covers
            var c = win[i]; float al = c.W;
            if (al > 1e-3f) { c /= al; c.W = 1; carry[i] += (c - carry[i]) * (kt * al); }
            carry[i] += (paint - carry[i]) * kr;
        }
        Drop(p, d);
    }

    void Shift(float sx, float sy)
    {
        if (MathF.Abs(sx) < 1e-4f && MathF.Abs(sy) < 1e-4f) return;
        int n = wn;
        for (int y = 0; y < n; y++)
        {
            float fy = y - sy; int y0 = (int)MathF.Floor(fy); float ty = fy - y0; int ya = Math.Clamp(y0, 0, n - 1) * n, yb = Math.Clamp(y0 + 1, 0, n - 1) * n;
            for (int x = 0; x < n; x++)
            {
                float fx = x - sx; int x0 = (int)MathF.Floor(fx); float tx = fx - x0; int xa = Math.Clamp(x0, 0, n - 1), xb = Math.Clamp(x0 + 1, 0, n - 1);
                tmp[y * n + x] = Vector4.Lerp(Vector4.Lerp(carry[ya + xa], carry[ya + xb], tx), Vector4.Lerp(carry[yb + xa], carry[yb + xb], tx), ty);
            }
        }
        (carry, tmp) = (tmp, carry);
    }

    /// <summary>Leaves some of the carried color; d = distance travelled in radii.</summary>
    void Drop(SKPoint p, float d)
    {
        bool wet = K == BrushKind.WetPaint; float ir = 1 / Math.Max(hw, 0.75f), e1 = hw + 0.5f, e0 = Math.Min(hw * 0.55f, hw - 1), lim = wet ? e1 * ir : 1; lim *= lim;
        EachRun((m, c, w, n) =>
        {
            float cy = ((w / wn + winY + 0.5f) * g - p.Y) * ir;
            for (int j = 0; j < n; j++)
            {
                float cx = (((w + j) % wn + winX + 0.5f) * g - p.X) * ir, r2 = cx * cx + cy * cy;
                if (r2 >= lim) continue;
                float f = wet ? 1 - BrushTex.S(e0, e1, MathF.Sqrt(r2) * hw) : (1 - r2) * (1 - r2);
                float k = 1 - MathF.Exp(-leave * f * d);
                m.Add[c + j] += (carry[w + j] - m.Add[c + j]) * k; m.Keep[c + j] *= 1 - k;
            }
        });
        // cells are spread over their neighbors when drawn, so tiles next to the window change too
        int x0 = Math.Max(0, ((winX - 1) << gs) >> TSh), x1 = Math.Min(TX - 1, ((winX + wn + 1) << gs) >> TSh), y0 = Math.Max(0, ((winY - 1) << gs) >> TSh), y1 = Math.Min(TY - 1, ((winY + wn + 1) << gs) >> TSh);
        for (int ty = y0; ty <= y1; ty++) for (int tx = x0; tx <= x1; tx++) { var T = GetTile(tx, ty); if (!T.Dirty) { T.Dirty = true; dirtyList.Add(T); } }
    }

    void MixComposite(Tile T, SKRectI tr, uint* lp, int lrw)
    {
        // the tile's cells with a border of one cell from its neighbors
        int n = cn + 2; var add = stackalloc Vector4[n * n]; var keep = stackalloc float[n * n]; bool any = false;
        int tx = T.X0 >> TSh, ty = T.Y0 >> TSh;
        for (int y = -1; y <= cn; y++)
            for (int x = -1; x <= cn; x++)
            {
                int ux = tx + (x < 0 ? -1 : x >= cn ? 1 : 0), uy = ty + (y < 0 ? -1 : y >= cn ? 1 : 0), o = (y + 1) * n + x + 1;
                // beyond the canvas edge: repeat the last cell
                int qx = x, qy = y;
                if (ux < 0) { ux = 0; qx = 0; } else if (ux >= TX) { ux = TX - 1; qx = cn - 1; }
                if (uy < 0) { uy = 0; qy = 0; } else if (uy >= TY) { uy = TY - 1; qy = cn - 1; }
                var m = tiles[uy * TX + ux]?.Mix;
                if (m == null) { add[o] = Vector4.Zero; keep[o] = 1; continue; }
                int i = (qy & (cn - 1)) * cn + (qx & (cn - 1));
                add[o] = m.Add[i]; keep[o] = m.Keep[i]; if (keep[o] < 0.9999f) any = true;
            }
        float ig = 1f / g, op = K == BrushKind.WetPaint ? opacity : 1;
        fixed (float* dith = BrushTex.Dither)
        for (int y = tr.Top; y < tr.Bottom; y++)
        {
            uint* orow = lp + (long)y * lrw; uint* pre = T.Pre + ((y - T.Y0) << TSh) - T.X0;
            if (!any) { for (int x = tr.Left; x < tr.Right; x++) orow[x] = pre[x]; continue; }
            float fy = (y - T.Y0 + 0.5f) * ig + 0.5f; int y0 = (int)fy; float vy = fy - y0;
            Vector4* a0 = add + y0 * n, a1 = a0 + n; float* k0 = keep + y0 * n, k1 = k0 + n;
            for (int x = tr.Left; x < tr.Right; x++)
            {
                float k; Vector4 A;
                if (g == 1) { int j = x - T.X0 + 1 + (y - T.Y0 + 1) * n; k = keep[j]; A = add[j]; }
                else
                {
                    float fx = (x - T.X0 + 0.5f) * ig + 0.5f; int x0 = (int)fx; float vx = fx - x0;
                    float kt = k0[x0] + (k0[x0 + 1] - k0[x0]) * vx, kb = k1[x0] + (k1[x0 + 1] - k1[x0]) * vx; k = kt + (kb - kt) * vy;
                    if (k > 0.9985f) { orow[x] = pre[x]; continue; }
                    A = Vector4.Lerp(Vector4.Lerp(a0[x0], a0[x0 + 1], vx), Vector4.Lerp(a1[x0], a1[x0 + 1], vx), vy);
                }
                if (k > 0.9985f) { orow[x] = pre[x]; continue; }
                float f = op; if (T.Clip != null) f *= T.Clip[((y & TM) << TSh) | (x & TM)] / 255f;
                if (f < 1) { A *= f; k = 1 - (1 - k) * f; }
                orow[x] = Oklab.To(Oklab.From(pre[x]) * k + A, dith[((y & 63) << 6) | (x & 63)]);
            }
        }
    }
}

/// <summary>Premultiplied 8-bit sRGB ↔ Oklab (L, a, b, each multiplied by alpha, and alpha).</summary>
static unsafe class Oklab
{
    static readonly float[] Lin = MakeLin(); static readonly float[] SrgbF = MakeSrgbF();
    static float[] MakeLin() { var t = new float[256]; for (int i = 0; i < 256; i++) { float v = i / 255f; t[i] = v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f); } return t; }
    const int SN = 4096;
    /// <summary>linear → sRGB × 255, indexed by the square root (fine steps in the dark tones).</summary>
    static float[] MakeSrgbF() { var t = new float[SN + 2]; for (int i = 0; i < SN + 2; i++) { float v = i / (float)SN; v *= v; t[i] = 255 * (v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f); } return t; }

    public static Vector4 From(SKColor c) => From((uint)(c.Blue | (c.Green << 8) | (c.Red << 16)) | 0xFF000000u);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 From(uint p)
    {
        uint al = p >> 24; if (al == 0) return Vector4.Zero;
        uint b = p & 255, g = (p >> 8) & 255, r = (p >> 16) & 255;
        if (al < 255) { uint h = al / 2; r = Math.Min(255, (r * 255 + h) / al); g = Math.Min(255, (g * 255 + h) / al); b = Math.Min(255, (b * 255 + h) / al); }
        float R = Lin[r], G = Lin[g], B = Lin[b], a = al / 255f;
        float l = MathF.Cbrt(0.4122214708f * R + 0.5363325363f * G + 0.0514459929f * B);
        float m = MathF.Cbrt(0.2119034982f * R + 0.6806995451f * G + 0.1073969566f * B);
        float s = MathF.Cbrt(0.0883024619f * R + 0.2817188376f * G + 0.6299787005f * B);
        return new Vector4(0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s, 1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s, 0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s, 1) * a;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Enc(float v)
    {
        if (!(v > 0)) return 0; if (v >= 1) return 255;
        float f = MathF.Sqrt(v) * SN; int i = (int)f; return SrgbF[i] + (SrgbF[i + 1] - SrgbF[i]) * (f - i);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint To(Vector4 c, float rnd)
    {
        float a = Math.Min(1, c.W); if (a < 0.002f) return 0;
        float ia = 1 / c.W, L = c.X * ia, A = c.Y * ia, B = c.Z * ia;
        float l = L + 0.3963377774f * A + 0.2158037573f * B, m = L - 0.1055613458f * A - 0.0638541728f * B, s = L - 0.0894841775f * A - 1.2914855480f * B;
        l = l * l * l; m = m * m * m; s = s * s * s;
        float r = Enc(4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s), g = Enc(-1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s), b = Enc(-0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
        int al = Math.Min(255, (int)(a * 255 + rnd));
        return (uint)(Math.Min(al, (int)(b * a + rnd)) | (Math.Min(al, (int)(g * a + rnd)) << 8) | (Math.Min(al, (int)(r * a + rnd)) << 16) | (al << 24));
    }
}
