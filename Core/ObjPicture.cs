using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SkiaSharp;
using Simd = System.Numerics.Vector;

namespace Painter;

/// <summary>One object drawn in screen pixels: color (premultiplied BGRA) and depth per pixel. Depth: larger is nearer; Slope: how much it
/// changes from pixel to pixel (for clean lines where two objects cut through each other).</summary>
sealed class ObjPicture
{
    public int X, Y, W, H; public uint[] Px; public float[] Z, Slope;
}

/// <summary>Where the corners of an object's mesh are on the screen.</summary>
sealed class ObjPlace
{
    public Obj3DRender.Mesh Mesh; public float[] X, Y, Z, Iw; public Vector3[] P, N; public Vector3 Eye;
    /// <summary>The picture is mirrored (turns the triangles round).</summary>
    public bool Mirror; public bool Cut;
}

/// <summary>
/// Draws 3D objects straight from their mesh into the pixels of whatever is shown: the canvas at any zoom, the 3D view, an exported file.
/// There is only this one quality, for a moving object and for one at rest, so nothing changes when the mouse is let go. Edges have 16
/// samples per pixel; a pixel inside a surface is lit once. The work is done in small squares that fit into the processor's cache.
/// </summary>
static unsafe class ObjDraw
{
    const int SS = 4, TS = 32, SN = TS * SS; // samples per pixel side, square size in pixels and samples

    /// <summary>Corners of an object of the flat view: its own perspective, then the layer's transform and the view's.</summary>
    public static ObjPlace Flat(Obj3DInfo o, SKMatrix toDev, float depth, float depthScale)
    {
        var m = Obj3DRender.Get(o.Kind, o.St); int n = m.P.Length; var R = M3.Euler(o.Yaw, o.Pitch, o.Roll); float K = Obj3DRender.ProjK(o.Size), c = o.Size / 2f; const float D = Obj3DRender.Dist;
        var p = new ObjPlace { Mesh = m, X = new float[n], Y = new float[n], Z = new float[n], Iw = new float[n], P = new Vector3[n], N = new Vector3[n], Eye = new Vector3(0, 0, D), Mirror = toDev.ScaleX * toDev.ScaleY - toDev.SkewX * toDev.SkewY < 0 };
        for (int i = 0; i < n; i++)
        {
            var q = R.Apply(m.P[i]); float w = 1 / (D - q.Z), x = c + q.X * K * w, y = c - q.Y * K * w; p.P[i] = q; p.N[i] = R.Apply(m.N[i]); p.Iw[i] = w;
            p.X[i] = toDev.ScaleX * x + toDev.SkewX * y + toDev.TransX; p.Y[i] = toDev.SkewY * x + toDev.ScaleY * y + toDev.TransY; p.Z[i] = depth + q.Z * depthScale;
        }
        return p;
    }

    /// <summary>Corners of an object in the 3D view. Depth is 1 / distance.</summary>
    public static ObjPlace InScene(SceneObj o, in SceneCam cam)
    {
        var m = Obj3DRender.Get(o.Kind, o.St); int n = m.P.Length;
        var p = new ObjPlace { Mesh = m, X = new float[n], Y = new float[n], Z = new float[n], Iw = new float[n], P = new Vector3[n], N = new Vector3[n], Eye = (cam.Eye - o.C) / o.S, Mirror = o.R.Det < 0 };
        for (int i = 0; i < n; i++)
        {
            var q = o.R.Apply(m.P[i]); var d = o.C + q * o.S - cam.Eye; float z = Vector3.Dot(d, cam.Fwd); if (z < o.S * 0.02f) { p.Cut = true; return p; }
            float w = 1 / z, k = cam.F * w; p.P[i] = q; p.N[i] = o.R.Apply(m.N[i]); p.Iw[i] = p.Z[i] = w; p.X[i] = cam.Cx + Vector3.Dot(d, cam.Right) * k; p.Y[i] = cam.Cy - Vector3.Dot(d, cam.Up) * k;
        }
        return p;
    }

    public static SKRectI Bounds(ObjPlace p)
    {
        if (p.Cut) return SKRectI.Empty; float x0 = float.MaxValue, y0 = x0, x1 = float.MinValue, y1 = x1;
        for (int i = 0; i < p.X.Length; i++) { x0 = MathF.Min(x0, p.X[i]); x1 = MathF.Max(x1, p.X[i]); y0 = MathF.Min(y0, p.Y[i]); y1 = MathF.Max(y1, p.Y[i]); }
        const float big = 1e8f; return new SKRectI((int)MathF.Floor(MathF.Max(x0, -big)), (int)MathF.Floor(MathF.Max(y0, -big)), (int)MathF.Ceiling(MathF.Min(x1, big)), (int)MathF.Ceiling(MathF.Min(y1, big)));
    }

    const int SP = SN + 16, Row = TS * TS + 16; // a row of samples with some room behind it, room for one square of pixels
    sealed class Work { public readonly float[] Z = new float[SP * SN], F = new float[Row * 9], A = new float[Row]; public readonly int[] Id = new int[SP * SN], At = new int[Row]; }
    [ThreadStatic] static Work work;
    static readonly Vector<float> Count = MakeCount(); static Vector<float> MakeCount() { var a = new float[Vector<float>.Count]; for (int i = 0; i < a.Length; i++) a[i] = i; return new Vector<float>(a); }

    public static ObjPicture Draw(ObjPlace pl, SKRectI clip, SKColor color, bool gloss, PaintTex tex, string kind, Vector3 light, ObjPicture reuse = null)
    {
        var r = SKRectI.Intersect(Bounds(pl), clip); if (r.IsEmpty) return null; int size = r.Width * r.Height;
        // the arrays of the last picture are used again (a drag makes 60 of them a second)
        var pic = new ObjPicture { X = r.Left, Y = r.Top, W = r.Width, H = r.Height }; if (reuse != null && reuse.Px.Length >= size && reuse.Px.Length < size * 4 + 4096) { pic.Px = reuse.Px; pic.Z = reuse.Z; pic.Slope = reuse.Slope; Array.Clear(pic.Px, 0, size); }
        else { int cap = size + size / 5; pic.Px = new uint[cap]; pic.Z = new float[cap]; pic.Slope = new float[cap]; }
        var idx = pl.Mesh.I; int nt = idx.Length / 3; float[] X = pl.X, Y = pl.Y;
        // front sides only: which triangles touch which squares
        int tw = (r.Width + TS - 1) / TS, th = (r.Height + TS - 1) / TS; var bins = new List<int>[tw * th]; float sign = pl.Mirror ? 1 : -1; // y points down on the screen
        for (int t = 0; t < nt; t++)
        {
            int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2]; float area = (X[b] - X[a]) * (Y[c] - Y[a]) - (Y[b] - Y[a]) * (X[c] - X[a]); if (area * sign <= 1e-9f) continue;
            float x0 = MathF.Min(X[a], MathF.Min(X[b], X[c])) - r.Left, x1 = MathF.Max(X[a], MathF.Max(X[b], X[c])) - r.Left, y0 = MathF.Min(Y[a], MathF.Min(Y[b], Y[c])) - r.Top, y1 = MathF.Max(Y[a], MathF.Max(Y[b], Y[c])) - r.Top;
            if (x1 < 0 || y1 < 0 || x0 >= r.Width || y0 >= r.Height) continue;
            int bx0 = Math.Max(0, (int)x0 / TS), bx1 = Math.Min(tw - 1, (int)x1 / TS), by0 = Math.Max(0, (int)y0 / TS), by1 = Math.Min(th - 1, (int)y1 / TS);
            for (int by = by0; by <= by1; by++) for (int bx = bx0; bx <= bx1; bx++) (bins[by * tw + bx] ??= new()).Add(t);
        }
        var at = Obj3DRender.Atlas.For(kind); if (tex != null && tex.Tiles.Length != at.Tiles) tex = null;
        var baseC = Vector3.Max(new Vector3(Obj3DRender.Lin8[color.Red], Obj3DRender.Lin8[color.Green], Obj3DRender.Lin8[color.Blue]), new Vector3(0.04f)); var mat = new Obj3DRender.Mat(baseC, gloss);
        void Square(int s) { if (bins[s] != null) DrawSquare(pl, pic, bins[s], s % tw, s / tw, mat, baseC, gloss, tex, at, light); }
        if (bins.Length < 6) for (int s = 0; s < bins.Length; s++) Square(s); else Parallel.For(0, bins.Length, Square);
        return pic;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void DrawSquare(ObjPlace pl, ObjPicture pic, List<int> tris, int tx, int ty, in Obj3DRender.Mat mat, Vector3 baseC, bool gloss, PaintTex tex, Obj3DRender.Atlas at, Vector3 light)
    {
        var wk = work ??= new Work(); Array.Fill(wk.Id, -1); Array.Fill(wk.Z, float.MinValue); var idx = pl.Mesh.I; float[] X = pl.X, Y = pl.Y, Z = pl.Z; float ox = pic.X + tx * TS, oy = pic.Y + ty * TS; int V = Vector<float>.Count;
        fixed (float* zb = wk.Z, buf = wk.F, cov = wk.A) fixed (int* ib = wk.Id, at0 = wk.At) fixed (float* lutp = Obj3DRender.ToSrgb)
        {
            float* lut = lutp;
            foreach (int t in tris)
            {
                int ia = idx[t * 3], b0 = idx[t * 3 + 1], ic = idx[t * 3 + 2]; float ax = (X[ia] - ox) * SS, ay = (Y[ia] - oy) * SS, bx = (X[b0] - ox) * SS, by = (Y[b0] - oy) * SS, cx = (X[ic] - ox) * SS, cy = (Y[ic] - oy) * SS;
                int y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(ay, MathF.Min(by, cy)) - 0.5f)), y1 = Math.Min(SN - 1, (int)MathF.Floor(MathF.Max(ay, MathF.Max(by, cy)) - 0.5f)), x0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(ax, MathF.Min(bx, cx)) - 0.5f - 0.4f)), x1 = Math.Min(SN - 1, (int)MathF.Floor(MathF.Max(ax, MathF.Max(bx, cx)) - 0.5f + 0.4f)); if (y0 > y1 || x0 > x1) continue;
                float inv = 1 / ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax)), za = Z[ia], zbv = Z[b0], zc = Z[ic], d0 = -(cy - by) * inv, d1 = -(ay - cy) * inv, dz = d0 * (za - zc) + d1 * (zbv - zc); const float eps = -1e-5f;
                Vector<float> D0 = new Vector<float>(d0) * Count, D1 = new Vector<float>(d1) * Count, DZ = new Vector<float>(dz) * Count, E = new(eps), last = new(1 - eps); var T = new Vector<int>(t);
                for (int y = y0; y <= y1; y++)
                {
                    // the four sample rows of a pixel are shifted against each other: steep edges get 16 steps instead of 4
                    float fx = x0 + Shift(y), fy = y + 0.5f, w0 = ((bx - fx) * (cy - fy) - (by - fy) * (cx - fx)) * inv, w1 = ((cx - fx) * (ay - fy) - (cy - fy) * (ax - fx)) * inv, z = w0 * za + w1 * zbv + (1 - w0 - w1) * zc;
                    for (int x = x0; x <= x1; x += V)
                    {
                        float k = x - x0; Vector<float> a = new Vector<float>(w0 + d0 * k) + D0, b = new Vector<float>(w1 + d1 * k) + D1; var inside = Simd.GreaterThanOrEqual(a, E) & Simd.GreaterThanOrEqual(b, E) & Simd.LessThanOrEqual(a + b, last); if (inside == Vector<int>.Zero) continue;
                        int o = y * SP + x; var zz = new Vector<float>(z + dz * k) + DZ; var was = Simd.Load(zb + o); inside &= Simd.GreaterThan(zz, was); Simd.Store(Simd.ConditionalSelect(inside, zz, was), zb + o); Simd.Store(Simd.ConditionalSelect(inside, T, Simd.Load(ib + o)), ib + o);
                    }
                }
            }
            int pw = Math.Min(TS, pic.W - tx * TS), ph = Math.Min(TS, pic.H - ty * TS), n = 0; int* ids = stackalloc int[SS * SS]; var F = pl.Mesh.Faces; 
            // the triangle of the last pixel: its corners, its normals and points divided by the distance
            int tri = -1; float Ax = 0, Ay = 0, Bx = 0, By = 0, Cx = 0, Cy = 0, Inv = 0, Wa = 0, Wb = 0, Wc = 0; Vector4 Na = default, Nb = default, Nc = default, Pa = default, Pb = default, Pc = default;
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                {
                    int q = y * SS * SP + x * SS, cnt = 0, kinds = 0, first = ib[q]; float zs = 0, zlo = float.MaxValue, zhi = float.MinValue; int o = (ty * TS + y) * pic.W + tx * TS + x; float X0 = ox + x + 0.5f, Y0 = oy + y + 0.5f;
                    var i0 = Vector128.Load(ib + q); var i1 = Vector128.Load(ib + q + SP); var i2 = Vector128.Load(ib + q + SP * 2); var i3 = Vector128.Load(ib + q + SP * 3); var f0 = Vector128.Create(first); bool same = (Vector128.Equals(i0, f0) & Vector128.Equals(i1, f0) & Vector128.Equals(i2, f0) & Vector128.Equals(i3, f0)) == Vector128<int>.AllBitsSet; int mid;
                    if (same)
                    {
                        if (first < 0) continue; Vector128<float> z0 = Vector128.Load(zb + q), z1 = Vector128.Load(zb + q + SP), z2 = Vector128.Load(zb + q + SP * 2), z3 = Vector128.Load(zb + q + SP * 3), lo = Vector128.Min(Vector128.Min(z0, z1), Vector128.Min(z2, z3)), hi = Vector128.Max(Vector128.Max(z0, z1), Vector128.Max(z2, z3));
                        cnt = 16; mid = first; zs = Vector128.Sum(z0 + z1 + z2 + z3); zlo = MathF.Min(MathF.Min(lo[0], lo[1]), MathF.Min(lo[2], lo[3])); zhi = MathF.Max(MathF.Max(hi[0], hi[1]), MathF.Max(hi[2], hi[3]));
                    }
                    else
                    {
                        first = -1; for (int j = 0; j < SS; j++) for (int i = 0; i < SS; i++) { int t = ib[q + j * SP + i]; if (t < 0) continue; float z = zb[q + j * SP + i]; zs += z; if (z < zlo) zlo = z; if (z > zhi) zhi = z; ids[cnt++] = (t << 4) | (j << 2) | i; if (first < 0) first = t; else if (t != first) kinds++; }
                        mid = ids[cnt / 2] >> 4;
                        // one piece of surface is lit once, in the middle of the part that is seen; a sharp edge inside the pixel: every sample
                        if (kinds != 0 && !Even(F, ids, cnt)) { var sum = Vector3.Zero; for (int k = 0; k < cnt; k++) { int j = (ids[k] >> 2) & 3; sum += Vector3.Clamp(Light(pl, ids[k] >> 4, ox + x + ((ids[k] & 3) + Shift(j)) / SS, oy + y + (j + 0.5f) / SS, mat, baseC, gloss, tex, at, light), Vector3.Zero, Vector3.One); } Put(sum / cnt); continue; }
                        if (cnt < 16) { float mx = 0, my = 0; for (int k = 0; k < cnt; k++) { int j = (ids[k] >> 2) & 3; mx += (ids[k] & 3) + Shift(j); my += j + 0.5f; } X0 = ox + x + mx / (cnt * SS); Y0 = oy + y + my / (cnt * SS); }
                    }
                    if (tex != null && Painted(pl, mid, X0, Y0, tex, at)) { Put(Vector3.Clamp(Light(pl, mid, X0, Y0, mat, baseC, gloss, tex, at, light), Vector3.Zero, Vector3.One)); continue; }
                    if (mid != tri)
                    {
                        tri = mid; int ia = idx[tri * 3], b0 = idx[tri * 3 + 1], ic = idx[tri * 3 + 2]; Ax = X[ia]; Ay = Y[ia]; Bx = X[b0]; By = Y[b0]; Cx = X[ic]; Cy = Y[ic]; Inv = 1 / ((Bx - Ax) * (Cy - Ay) - (By - Ay) * (Cx - Ax)); Wa = pl.Iw[ia]; Wb = pl.Iw[b0]; Wc = pl.Iw[ic];
                        Na = new Vector4(pl.N[ia], 0) * Wa; Nb = new Vector4(pl.N[b0], 0) * Wb; Nc = new Vector4(pl.N[ic], 0) * Wc; Pa = new Vector4(pl.P[ia], 1) * Wa; Pb = new Vector4(pl.P[b0], 1) * Wb; Pc = new Vector4(pl.P[ic], 1) * Wc;
                    }
                    float u = Math.Clamp(((Bx - X0) * (Cy - Y0) - (By - Y0) * (Cx - X0)) * Inv, 0, 1), v = Math.Clamp(((Cx - X0) * (Ay - Y0) - (Cy - Y0) * (Ax - X0)) * Inv, 0, 1 - u), w = 1 - u - v; var nn = Na * u + Nb * v + Nc * w; var pp = Pa * u + Pb * v + Pc * w; pp /= pp.W;
                    buf[n] = nn.X; buf[Row + n] = nn.Y; buf[Row * 2 + n] = nn.Z; buf[Row * 3 + n] = pp.X; buf[Row * 4 + n] = pp.Y; buf[Row * 5 + n] = pp.Z; cov[n] = cnt * (1f / (SS * SS)); at0[n++] = o; pic.Z[o] = zs / cnt; pic.Slope[o] = zhi - zlo;

                    void Put(Vector3 c) { pic.Px[o] = Pack(lut, c.X, c.Y, c.Z, cnt * (1f / (SS * SS))); pic.Z[o] = zs / cnt; pic.Slope[o] = zhi - zlo; }
                }
            // all other pixels of the square together
            for (int k = n; k < Row && k < n + V; k++) for (int r = 0; r < 6; r++) buf[Row * r + k] = r == 2 ? 1 : 0;
            Obj3DRender.ShadeMany(buf, Row, n, mat, light, pl.Eye); for (int k = 0; k < n; k++) pic.Px[at0[k]] = Pack(lut, buf[Row * 6 + k], buf[Row * 7 + k], buf[Row * 8 + k], cov[k]);
        }
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Pack(float* lut, float r, float g, float b, float a) => (uint)((int)(lut[(int)(b * 4096)] * a + 0.5f) | ((int)(lut[(int)(g * 4096)] * a + 0.5f) << 8) | ((int)(lut[(int)(r * 4096)] * a + 0.5f) << 16) | ((int)(a * 255 + 0.5f) << 24));
    [MethodImpl(MethodImplOptions.AggressiveInlining)] static float Shift(int row) => 0.125f + 0.25f * ((row & 3) switch { 0 => 1, 1 => 3, 2 => 0, _ => 2 });

    /// <summary>Do the samples of a pixel lie on nearly the same surface?</summary>
    static bool Even(Vector3[] faces, int* ids, int n)
    {
        int last = ids[0] >> 4; var a = faces[last]; for (int k = 1; k < n; k++) { int t = ids[k] >> 4; if (t == last) continue; last = t; if (Vector3.Dot(a, faces[t]) < 0.97f) return false; }
        return true;
    }
    /// <summary>Is there paint on the object at this place?</summary>
    static bool Painted(ObjPlace p, int t, float x, float y, PaintTex tex, Obj3DRender.Atlas at)
    {
        var I = p.Mesh.I; int ia = I[t * 3], ib = I[t * 3 + 1], ic = I[t * 3 + 2]; float ax = p.X[ia], ay = p.Y[ia], bx = p.X[ib], by = p.Y[ib], cx = p.X[ic], cy = p.Y[ic], inv = 1 / ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax));
        float w0 = Math.Clamp(((bx - x) * (cy - y) - (by - y) * (cx - x)) * inv, 0, 1), w1 = Math.Clamp(((cx - x) * (ay - y) - (cy - y) * (ax - x)) * inv, 0, 1 - w0), q0 = w0 * p.Iw[ia], q1 = w1 * p.Iw[ib], q2 = (1 - w0 - w1) * p.Iw[ic]; var S = p.Mesh.Src;
        Obj3DRender.SampleTex(tex, at, (S[ia] * q0 + S[ib] * q1 + S[ic] * q2) / (q0 + q1 + q2), out _, out float pa); return pa > 0.001f;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static Vector3 Light(ObjPlace p, int t, float x, float y, in Obj3DRender.Mat mat, Vector3 baseC, bool gloss, PaintTex tex, Obj3DRender.Atlas at, Vector3 light)
    {
        var I = p.Mesh.I; int ia = I[t * 3], ib = I[t * 3 + 1], ic = I[t * 3 + 2]; float ax = p.X[ia], ay = p.Y[ia], bx = p.X[ib], by = p.Y[ib], cx = p.X[ic], cy = p.Y[ic], inv = 1 / ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax));
        float w0 = Math.Clamp(((bx - x) * (cy - y) - (by - y) * (cx - x)) * inv, 0, 1), w1 = Math.Clamp(((cx - x) * (ay - y) - (cy - y) * (ax - x)) * inv, 0, 1 - w0), q0 = w0 * p.Iw[ia], q1 = w1 * p.Iw[ib], q2 = (1 - w0 - w1) * p.Iw[ic], s = 1 / (q0 + q1 + q2); q0 *= s; q1 *= s; q2 *= s;
        var n = Vector3.Normalize(p.N[ia] * q0 + p.N[ib] * q1 + p.N[ic] * q2); var P = p.P[ia] * q0 + p.P[ib] * q1 + p.P[ic] * q2; Vector3 c;
        if (tex != null)
        {
            var S = p.Mesh.Src; Obj3DRender.SampleTex(tex, at, S[ia] * q0 + S[ib] * q1 + S[ic] * q2, out var prem, out float pa);
            c = pa > 0.001f ? Obj3DRender.Shade(n, P, new Obj3DRender.Mat(Vector3.Max(prem + baseC * (1 - pa), new Vector3(0.04f)), gloss), light, p.Eye) : Obj3DRender.Shade(n, P, mat, light, p.Eye);
        }
        else c = Obj3DRender.Shade(n, P, mat, light, p.Eye);
        return new Vector3(Obj3DRender.Soft(c.X), Obj3DRender.Soft(c.Y), Obj3DRender.Soft(c.Z));
    }

    /// <summary>Puts several objects together: at every pixel the nearest one covers the others, whatever order they were made in.
    /// dst: premultiplied BGRA of the area r. cut: what is behind the canvas (depth below 0) is hidden by it.</summary>
    public static void Merge(List<(ObjPicture pic, float alpha)> pics, SKRectI r, uint* dst, int stride, bool cut = false)
    {
        Parallel.For(0, r.Height, y =>
        {
            int Y = r.Top + y; uint* row = dst + (long)y * stride; int most = pics.Count; Span<(float z, float s, uint c)> st = most <= 256 ? stackalloc (float, float, uint)[most] : new (float, float, uint)[most];
            Span<int> live = most <= 256 ? stackalloc int[most] : new int[most]; Span<int> here = most <= 256 ? stackalloc int[most] : new int[most]; int nl = 0; for (int i = 0; i < most; i++) { var p = pics[i].pic; if (Y >= p.Y && Y < p.Y + p.H) live[nl++] = i; }
            // from one edge of a picture to the next the same ones take part
            int xs = 0; while (xs < r.Width)
            {
                int xe = r.Width, X0 = r.Left + xs, na = 0; for (int k = 0; k < nl; k++) { var p = pics[live[k]].pic; if (p.X > X0) xe = Math.Min(xe, p.X - r.Left); else if (p.X + p.W > X0) { xe = Math.Min(xe, p.X + p.W - r.Left); here[na++] = live[k]; } }
                if (na == 0) new Span<uint>(row + xs, xe - xs).Clear();
                else if (na == 1 && !cut && pics[here[0]].alpha >= 0.999f) { var p = pics[here[0]].pic; new ReadOnlySpan<uint>(p.Px, (Y - p.Y) * p.W + X0 - p.X, xe - xs).CopyTo(new Span<uint>(row + xs, xe - xs)); }
                else Mixed(xs, xe, here[..na], st);
                xs = xe;
            }

            void Mixed(int xs, int xe, Span<int> live, Span<(float z, float s, uint c)> st)
            {
            int nl = live.Length;
            for (int x = xs; x < xe; x++)
            {
                int X = r.Left + x, n = 0;
                for (int k = 0; k < nl; k++)
                {
                    var (p, al) = pics[live[k]]; int px = X - p.X; if ((uint)px >= (uint)p.W) continue; int o = (Y - p.Y) * p.W + px; uint c = p.Px[o]; if (c >> 24 == 0) continue; if (cut && p.Z[o] < 0.5f) { float vis = (p.Z[o] + 1) / MathF.Max(p.Slope[o], 0.01f) + 0.5f; if (vis <= 0) continue; if (vis < 1) c = Fade(c, vis); } if (al < 0.999f) c = Fade(c, al);
                    // nearest first
                    int at = n++; while (at > 0 && st[at - 1].z < p.Z[o]) { st[at] = st[at - 1]; at--; } st[at] = (p.Z[o], p.Slope[o], c);
                }
                if (n == 0) { row[x] = 0; continue; } if (n == 1) { row[x] = st[0].c; continue; }
                uint acc = 0; for (int i = n - 1; i >= 0; i--) acc = Over(st[i].c, acc);
                // two surfaces cutting through each other inside this pixel: a smooth line instead of steps
                float w = st[0].s + st[1].s, d = st[0].z - st[1].z; if (w > 0 && d < w * 0.5f) { uint alt = 0; for (int i = n - 1; i >= 2; i--) alt = Over(st[i].c, alt); alt = Over(st[1].c, Over(st[0].c, alt)); acc = Blend(acc, alt, 0.5f + d / w); }
                row[x] = acc;
            }
            }
        });
    }
    internal static uint Over(uint a, uint b) { uint ia = 255 - (a >> 24); if (ia == 0) return a; return a + Scale(b, ia); }
    internal static uint Scale(uint c, uint f) { uint rb = (c & 0xFF00FF) * f + 0x800080, ag = ((c >> 8) & 0xFF00FF) * f + 0x800080; return (((rb + ((rb >> 8) & 0xFF00FF)) >> 8) & 0xFF00FF) | ((ag + ((ag >> 8) & 0xFF00FF)) & 0xFF00FF00); }
    static uint Fade(uint c, float a) => Scale(c, (uint)(Math.Clamp(a, 0, 1) * 255 + 0.5f));
    internal static uint Blend(uint a, uint b, float t) { uint f = (uint)(Math.Clamp(t, 0, 1) * 255 + 0.5f); return Scale(a, f) + Scale(b, 255 - f); }
}
