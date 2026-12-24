using System.Numerics;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Painter;

/// <summary>A 3D object in the scene. World units are document pixels: x right, y up, z towards the viewer; the canvas stands at z = 0,
/// its center is the origin. C: center, S: size (the object's bounding sphere has radius 1 before scaling), R: rotation (mirrored if the layer is).</summary>
public sealed class SceneObj
{
    public Layer L; public string Kind; public M3 R; public Vector3 C; public float S = 100;
    public SKColor Color; public bool Gloss; public PaintTex Paint; public float Alpha = 1;
    /// <summary>Widened along its own axes (Obj3DInfo.St).</summary>
    public Vector3 St = Vector3.One;
    public SceneObj Clone() => (SceneObj)MemberwiseClone();

    /// <summary>Lowest / highest point along a world axis, relative to the center.</summary>
    public (float lo, float hi) Reach(Vector3 axis)
    {
        var a = R.ApplyT(axis); float lo = float.MaxValue, hi = float.MinValue;
        foreach (var p in Obj3DRender.Get(Kind, St).P) { float d = Vector3.Dot(p, a); if (d < lo) lo = d; if (d > hi) hi = d; }
        return (lo * S, hi * S);
    }
}

/// <summary>A flat picture in the scene (the canvas, or one layer when the layers are spread out), parallel to the canvas at depth Z.
/// Mips: the picture and its halves, premultiplied BGRA.</summary>
public sealed class SceneFlat { public SKBitmap[] Mips; public float Z, Alpha = 1; }

/// <summary>Camera: Eye, axes, F = focal length in pixels, (Cx, Cy) = where Fwd points on the picture.</summary>
public struct SceneCam
{
    public Vector3 Eye, Right, Up, Fwd; public float F, Cx, Cy;

    /// <summary>Looks at target from a distance; yaw: to the right around it, pitch: from above (degrees).</summary>
    public static SceneCam Orbit(Vector3 target, float yaw, float pitch, float dist, float f, float cx, float cy)
    {
        float y = yaw * MathF.PI / 180, p = pitch * MathF.PI / 180;
        var back = new Vector3(MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), MathF.Cos(y) * MathF.Cos(p));
        var right = new Vector3(MathF.Cos(y), 0, -MathF.Sin(y));
        return new SceneCam { Eye = target + back * dist, Fwd = -back, Right = right, Up = Vector3.Cross(back, right), F = f, Cx = cx, Cy = cy };
    }
    /// <summary>Screen position and depth (in front of the camera when z &gt; 0).</summary>
    public (SKPoint p, float z) Project(Vector3 w)
    {
        var d = w - Eye; float z = Vector3.Dot(d, Fwd), k = F / MathF.Max(z, 1e-3f);
        return (new SKPoint(Cx + Vector3.Dot(d, Right) * k, Cy - Vector3.Dot(d, Up) * k), z);
    }
    /// <summary>Direction through a pixel; its length along Fwd is 1.</summary>
    public Vector3 Ray(float x, float y) => Fwd + Right * ((x - Cx) / F) + Up * ((Cy - y) / F);
    public SceneCam Scaled(float k) { var c = this; c.F *= k; c.Cx *= k; c.Cy *= k; return c; }
}

/// <summary>
/// Draws the 3D scene: the canvas as a board on a floor with a grid, all 3D objects in one shared space (one depth buffer, so they cover and
/// cut through each other correctly), light with shadows on the floor, on the canvas and on the objects.
/// A small software renderer, the same on every system: triangles go into a depth buffer first, then every visible pixel is lit once.
/// </summary>
public sealed unsafe class Scene3D
{
    // what to draw
    public float W = 1000, H = 700;          // canvas
    public List<SceneObj> Objects = new();
    public List<SceneFlat> Flats = new();
    public bool Board = true;                // the canvas has paper (false: see-through canvas)
    public SKColor Paper = SKColors.White;
    public bool Dark;
    public float LX = Obj3DInfo.DefLX, LY = Obj3DInfo.DefLY;

    public float Size => Math.Max(W, H);
    public float Floor => -H / 2 - Size * 0.004f;
    float Thick => Size * 0.014f;

    // ---------------------------------------------------------------- geometry of one picture

    sealed class Item
    {
        public Vector3[] P, N; public int[] I; public Vector3[] Src; public SceneObj O; // O null: the board
        public float[] X, Y, Z; public bool[] Behind; public float Y0, Y1;
        public Vector3 Base; public Obj3DRender.Mat Mat; public Obj3DRender.Atlas At; public PaintTex Tex; public int Self;
    }

    static readonly (Vector3 n, Vector3 u, Vector3 v)[] BoxFaces =
    {
        (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
    };

    Item BoardItem()
    {
        var half = new Vector3(W / 2, H / 2, Thick / 2); var c = new Vector3(0, 0, -Thick / 2 - Size * 0.0004f);
        var P = new List<Vector3>(); var N = new List<Vector3>(); var I = new List<int>();
        foreach (var (n, u, v) in BoxFaces)
        {
            // large sides in pieces: one corner behind the camera must not take the whole side away
            int s = P.Count, G = MathF.Abs(n.Z) > 0.5f ? 12 : 2;
            for (int j = 0; j <= G; j++) for (int i = 0; i <= G; i++) { P.Add(c + (n + u * (2f * i / G - 1) + v * (2f * j / G - 1)) * half); N.Add(n); }
            for (int j = 0; j < G; j++) for (int i = 0; i < G; i++) { int o = s + j * (G + 1) + i; I.AddRange(new[] { o, o + 1, o + G + 2, o, o + G + 2, o + G + 1 }); }
        }
        var col = new Vector3(0.80f, 0.82f, 0.86f) * (Dark ? 0.75f : 1);
        return new Item { P = P.ToArray(), N = N.ToArray(), I = I.ToArray(), Base = col, Mat = new Obj3DRender.Mat(col, false) };
    }

    static Item ObjItem(SceneObj o)
    {
        var m = Obj3DRender.Get(o.Kind, o.St); int n = m.P.Length;
        var it = new Item { O = o, I = m.I, Src = m.Src, P = new Vector3[n], N = new Vector3[n], At = Obj3DRender.Atlas.For(o.Kind), Tex = o.Paint };
        if (it.Tex != null && it.Tex.Tiles.Length != it.At.Tiles) it.Tex = null;
        for (int i = 0; i < n; i++) { it.P[i] = o.C + o.R.Apply(m.P[i]) * o.S; it.N[i] = o.R.Apply(m.N[i]); }
        it.Base = Vector3.Max(new Vector3(Obj3DRender.Lin(o.Color.Red), Obj3DRender.Lin(o.Color.Green), Obj3DRender.Lin(o.Color.Blue)), new Vector3(0.04f));
        it.Mat = new Obj3DRender.Mat(it.Base, o.Gloss);
        return it;
    }

    static void ToScreen(Item it, in SceneCam c)
    {
        int n = it.P.Length; it.X = new float[n]; it.Y = new float[n]; it.Z = new float[n]; it.Behind = new bool[n]; it.Y0 = float.MaxValue; it.Y1 = float.MinValue;
        float near = 1e-3f * c.F + 1;
        for (int i = 0; i < n; i++)
        {
            var d = it.P[i] - c.Eye; float z = Vector3.Dot(d, c.Fwd);
            if (z < near) { it.Behind[i] = true; it.Y0 = float.MinValue; it.Y1 = float.MaxValue; continue; }
            float k = c.F / z; it.X[i] = c.Cx + Vector3.Dot(d, c.Right) * k; it.Y[i] = c.Cy - Vector3.Dot(d, c.Up) * k; it.Z[i] = 1 / z;
            it.Y0 = MathF.Min(it.Y0, it.Y[i]); it.Y1 = MathF.Max(it.Y1, it.Y[i]);
        }
    }

    // ---------------------------------------------------------------- triangles

    /// <summary>Fills the triangles of one item into rows y0..y1; put(pixel index, value) where value is interpolated from v (linear on the picture).</summary>
    interface IPut { void Put(int o, int t, float z); }
    readonly struct DepthPut : IPut
    {
        readonly float* z; readonly int* id; readonly int hi;
        public DepthPut(float* z, int* id, int item) { this.z = z; this.id = id; hi = item << 20; }
        public void Put(int o, int t, float v) { if (v > z[o]) { z[o] = v; id[o] = hi | t; } }
    }
    readonly struct MaxPut : IPut { readonly float* z; public MaxPut(float* z) { this.z = z; } public void Put(int o, int t, float v) { if (v > z[o]) z[o] = v; } }
    /// <summary>Marks where something stands above the plane.</summary>
    readonly struct MaskPut : IPut { readonly byte* m; public MaskPut(byte* m) { this.m = m; } public void Put(int o, int t, float v) { if (v > 0) m[o] = 1; } }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)] // fluent from the first picture on
    static void Fill<T>(float[] X, float[] Y, float[] V, int[] idx, bool[] skip, int w, int y0, int y1, T put) where T : struct, IPut
    {
        int nt = idx.Length / 3;
        for (int t = 0; t < nt; t++)
        {
            int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
            float ay = Y[ia], by = Y[ib], cy = Y[ic];
            int py0 = Math.Max(y0, (int)MathF.Ceiling(MathF.Min(ay, MathF.Min(by, cy)) - 0.5f)), py1 = Math.Min(y1 - 1, (int)MathF.Floor(MathF.Max(ay, MathF.Max(by, cy)) - 0.5f));
            if (py0 > py1 || (skip != null && (skip[ia] || skip[ib] || skip[ic]))) continue;
            float ax = X[ia], bx = X[ib], cx = X[ic];
            int px0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(ax, MathF.Min(bx, cx)) - 0.5f)), px1 = Math.Min(w - 1, (int)MathF.Floor(MathF.Max(ax, MathF.Max(bx, cx)) - 0.5f));
            if (px0 > px1) continue;
            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax); if (MathF.Abs(area) < 1e-9f) continue;
            float inv = 1 / area, va = V[ia], vb = V[ib], vc = V[ic], d0 = -(cy - by) * inv, d1 = -(ay - cy) * inv, dv = d0 * (va - vc) + d1 * (vb - vc);
            const float eps = -1e-5f;
            for (int py = py0; py <= py1; py++)
            {
                float fy = py + 0.5f, fx = px0 + 0.5f;
                float w0 = ((bx - fx) * (cy - fy) - (by - fy) * (cx - fx)) * inv, w1 = ((cx - fx) * (ay - fy) - (cy - fy) * (ax - fx)) * inv;
                // the part of the row inside the triangle
                float lo = 0, hi = px1 - px0;
                Clip(w0 - eps, d0, ref lo, ref hi); Clip(w1 - eps, d1, ref lo, ref hi); Clip(1 - w0 - w1 - eps, -d0 - d1, ref lo, ref hi);
                int i0 = Math.Max(0, (int)MathF.Ceiling(lo)), i1 = Math.Min(px1 - px0, (int)MathF.Floor(hi));
                float v = w0 * va + w1 * vb + (1 - w0 - w1) * vc + dv * i0; int o = py * w + px0 + i0;
                for (int i = i0; i <= i1; i++, o++, v += dv) put.Put(o, t, v);
            }
        }
        static void Clip(float a, float d, ref float lo, ref float hi) // a + d·x >= 0
        {
            if (MathF.Abs(d) < 1e-12f) { if (a < 0) hi = -1; return; }
            float x = -a / d; if (d > 0) lo = MathF.Max(lo, x); else hi = MathF.Min(hi, x);
        }
    }

    // ---------------------------------------------------------------- shadows

    /// <summary>The outline that the casters throw onto a plane, drawn straight into the picture's own pixels: a clean, sharp edge at any zoom.
    /// onPlane: point → (its shadow on the plane, height above the plane).</summary>
    static void Outline(List<Item> casters, Func<Vector3, (Vector3 q, float h)> onPlane, SceneCam c, byte* mask, int w, int h)
    {
        var X = new float[casters.Count][]; var Y = new float[casters.Count][]; var V = new float[casters.Count][]; var skip = new bool[casters.Count][]; float near = 1e-3f * c.F + 1;
        Parallel.For(0, casters.Count, k =>
        {
            var P = casters[k].P; int n = P.Length; var x = X[k] = new float[n]; var y = Y[k] = new float[n]; var v = V[k] = new float[n]; var b = skip[k] = new bool[n];
            for (int i = 0; i < n; i++)
            {
                var (q, ht) = onPlane(P[i]); var d = q - c.Eye; float z = Vector3.Dot(d, c.Fwd); if (z < near) { b[i] = true; continue; }
                float f = c.F / z; x[i] = c.Cx + Vector3.Dot(d, c.Right) * f; y[i] = c.Cy - Vector3.Dot(d, c.Up) * f; v[i] = ht / z;
            }
        });
        int nb = Math.Min(h, Environment.ProcessorCount * 4), bh = (h + nb - 1) / nb;
        Parallel.For(0, nb, b =>
        {
            int y0 = b * bh, y1 = Math.Min(h, y0 + bh); if (y0 >= y1) return; new Span<byte>(mask + (long)y0 * w, (y1 - y0) * w).Clear();
            for (int k = 0; k < casters.Count; k++) Fill(X[k], Y[k], V[k], casters[k].I, skip[k], w, y0, y1, new MaskPut(mask));
        });
    }

    /// <summary>What the light sees (depth), for shadows that fall on objects.</summary>
    sealed class LightMap
    {
        int N; Vector3 A, B, D; float U0, V0, K; float[] z; float bias;
        public static LightMap Make(List<Item> items, List<Item> around, Vector3 light, int n)
        {
            var up = MathF.Abs(light.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY; var a = Vector3.Normalize(Vector3.Cross(up, light)); var b = Vector3.Cross(light, a);
            var m = new LightMap { N = n, A = a, B = b, D = light }; int c = items.Count; var X = new float[c][]; var Y = new float[c][]; var V = new float[c][];
            float u0 = float.MaxValue, v0 = u0, u1 = float.MinValue, v1 = u1;
            for (int k = 0; k < c; k++)
            {
                var P = items[k].P; X[k] = new float[P.Length]; Y[k] = new float[P.Length]; V[k] = new float[P.Length];
                for (int i = 0; i < P.Length; i++) { float u = X[k][i] = Vector3.Dot(P[i], a), v = Y[k][i] = Vector3.Dot(P[i], b); V[k][i] = Vector3.Dot(P[i], light); if (!around.Contains(items[k])) continue; u0 = MathF.Min(u0, u); u1 = MathF.Max(u1, u); v0 = MathF.Min(v0, v); v1 = MathF.Max(v1, v); }
            }
            float ext = MathF.Max(u1 - u0, v1 - v0) * 1.02f + 1; m.U0 = (u0 + u1 - ext) / 2; m.V0 = (v0 + v1 - ext) / 2; m.K = n / ext; m.bias = 1.6f / m.K;
            for (int k = 0; k < c; k++) for (int i = 0; i < X[k].Length; i++) { X[k][i] = (X[k][i] - m.U0) * m.K; Y[k][i] = (Y[k][i] - m.V0) * m.K; }
            m.z = new float[n * n];
            fixed (float* zp0 = m.z)
            {
                var zp = zp0; int nb = Environment.ProcessorCount * 2, bh = (n + nb - 1) / nb;
                Parallel.For(0, nb, q =>
                {
                    int y0 = q * bh, y1 = Math.Min(n, y0 + bh); if (y0 >= y1) return;
                    new Span<float>(zp + y0 * n, (y1 - y0) * n).Fill(float.MinValue);
                    for (int k = 0; k < c; k++) Fill(X[k], Y[k], V[k], items[k].I, null, n, y0, y1, new MaxPut(zp));
                });
            }
            return m;
        }
        /// <summary>1 = in the light. nl: how directly the surface faces the light.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public float Lit(Vector3 p, Vector3 n, float nl)
        {
            p += n * (bias * (1 + 2.5f * (1 - nl)));
            float x = (Vector3.Dot(p, A) - U0) * K - 0.5f, y = (Vector3.Dot(p, B) - V0) * K - 0.5f, d = Vector3.Dot(p, D) + bias * 0.5f;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y); if (x0 < 2 || y0 < 2 || x0 >= N - 4 || y0 >= N - 4) return 1;
            float fx = x - x0, fy = y - y0, s = 0;
            // the edge is as wide as one cell: sharp, but without steps
            for (int j = -1; j <= 2; j++)
            {
                float wy = j == -1 ? 1 - fy : j == 2 ? fy : 1; int o = (y0 + j) * N + x0;
                s += ((z[o - 1] <= d ? 1 - fx : 0) + (z[o] <= d ? 1 : 0) + (z[o + 1] <= d ? 1 : 0) + (z[o + 2] <= d ? fx : 0)) * wy;
            }
            return Obj3DRender.Smooth(0.2f, 0.8f, s / 9);
        }
    }

    // ---------------------------------------------------------------- light and materials

    static readonly Vector3 KeyCol = new(1.00f, 0.97f, 0.93f), FillCol = new(0.82f, 0.89f, 1.00f);
    static readonly Vector3 FillDir = Vector3.Normalize(new Vector3(0.75f, 0.1f, 0.65f)), BackDir = Vector3.Normalize(new Vector3(0.35f, 0.35f, -0.87f));

    /// <summary>Direction to the light. The sun of the light pad is given as seen from the front; it never goes below the floor.</summary>
    public Vector3 LightDir()
    {
        float lx = LX, ly = LY, r2 = lx * lx + ly * ly; if (r2 > 0.97f) { float k = MathF.Sqrt(0.97f / r2); lx *= k; ly *= k; r2 = 0.97f; }
        return Vector3.Normalize(new Vector3(lx, MathF.Max(ly, 0.28f), MathF.Sqrt(1 - r2) + 0.12f));
    }

    struct Tones { public Vector3 Floor, Horizon, Zenith, Line; }
    Tones Tone() => Dark
        ? new Tones { Floor = L3(0x3A4054), Horizon = L3(0x2A2F3F), Zenith = L3(0x171A24), Line = L3(0x737C99) }
        : new Tones { Floor = L3(0xE6EAF2), Horizon = L3(0xD9E0EC), Zenith = L3(0xF6F8FC), Line = L3(0x98A3BA) };
    static Vector3 L3(uint c) => new(Obj3DRender.Lin8[c >> 16], Obj3DRender.Lin8[(c >> 8) & 255], Obj3DRender.Lin8[c & 255]);

    static Vector3 Sky(in Tones t, Vector3 dir) => Vector3.Lerp(t.Horizon, t.Zenith, Obj3DRender.Smooth(0, 0.75f, dir.Y));

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static Vector3 Shade(Vector3 n, Vector3 p, Vector3 v, Vector3 l, float lit, float ao, float height, in Obj3DRender.Mat m, in Tones tone)
    {
        float nv = Vector3.Dot(n, v); if (nv < 0) { n = Vector3.Normalize(n - v * (nv * 1.02f)); nv = 0; }
        float hemi = 0.5f + 0.5f * n.Y, nl = Vector3.Dot(n, l);
        float kd = MathF.Max(0, (nl + 0.04f) / 1.04f); kd *= MathF.Sqrt(kd) * lit;
        float fd = MathF.Max(0, (Vector3.Dot(n, FillDir) + 0.2f) / 1.2f), bd = MathF.Max(0, Vector3.Dot(n, BackDir));
        var amb = Vector3.Lerp(new Vector3(0.13f, 0.125f, 0.12f), new Vector3(0.27f, 0.28f, 0.305f), hemi) * (0.88f + 0.14f * height) * ao;
        var light = amb + KeyCol * (kd * 1.02f) + FillCol * ((fd * 0.13f + bd * 0.10f) * ao);
        float lum = Obj3DRender.Luma(light), st = Obj3DRender.Smooth(0.75f, 0.12f, lum) * 0.85f;
        var col = Vector3.Lerp(m.Base, m.Sat, st) * light + m.Base * m.Base * (0.16f * (1 - hemi) * ao) + m.Base * tone.Floor * (0.06f * (1 - hemi) * ao);
        var h = Vector3.Normalize(l + v); float nh = MathF.Max(0, Vector3.Dot(n, h)), edge = 1 - nv, e3 = edge * edge * edge;
        if (m.Gloss)
        {
            float fr = 0.04f + 0.96f * e3 * edge * edge; var r = n * (2 * nv) - v;
            var env = Vector3.Lerp(tone.Floor * 0.55f, new Vector3(0.95f, 0.97f, 1f), Obj3DRender.Smooth(-0.9f, 0.9f, r.Y)); // one long, even transition: a horizon line would look like a ring
            float k = MathF.Min(1, fr * 0.6f + 0.035f) * (0.4f + 0.6f * ao);
            col = col * (1 - k) + env * k;
            float s = MathF.Pow(nh, 220f) * 1.5f + MathF.Pow(nh, 40f) * 0.22f + MathF.Pow(nh, 9f) * 0.06f;
            col += KeyCol * (s * lit);
        }
        else col += KeyCol * (MathF.Pow(nh, 10f) * 0.05f * lit) + new Vector3(0.05f, 0.052f, 0.056f) * (e3 * hemi);
        return new Vector3(Obj3DRender.Soft(col.X), Obj3DRender.Soft(col.Y), Obj3DRender.Soft(col.Z));
    }

    /// <summary>How much the round bodies near p keep the daylight away (soft contact shadows).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static float Occlusion(Vector3 p, Vector3 n, Vector4[] balls, int self)
    {
        float a = 1;
        for (int i = 0; i < balls.Length; i++)
        {
            if (i == self) continue;
            var b = balls[i]; var d = new Vector3(b.X, b.Y, b.Z) - p; float d2 = d.LengthSquared(), r2 = b.W * b.W;
            if (d2 > r2 * 16) continue;
            float dl = MathF.Sqrt(d2), nd = Vector3.Dot(n, d) / MathF.Max(dl, 1e-3f); if (nd <= -0.2f) continue;
            a *= 1 - Math.Clamp((nd + 0.2f) / 1.2f * MathF.Min(1, r2 / MathF.Max(d2, r2 * 0.6f)) * (1 - d2 / (r2 * 16)), 0, 1) * 0.35f;
        }
        return a;
    }

    // ---------------------------------------------------------------- picture

    /// <summary>Everything that doesn't depend on the camera: turning around the scene reuses it.</summary>
    sealed class Prepared { public int Shadow; public Item[] Made; public List<Item> Solid = new(), Clear = new(), All = new(), Casters, Objs; public LightMap Map; public Vector3 Light; public Vector4[] Balls; }
    Prepared cache;
    /// <summary>Call after changing objects, light or canvas size.</summary>
    public void Changed() => cache = null;
    /// <summary>Only the paint on an object changed: shadows stay.</summary>
    public void Painted(SceneObj o) { int i = Objects.IndexOf(o); if (cache != null && i >= 0 && i < cache.Made.Length) cache.Made[i].Tex = o.Paint; }

    Prepared Prepare(int shadow, CancellationToken stop)
    {
        var c = new Prepared { Shadow = shadow, Light = LightDir() }; if (Board) c.Solid.Add(BoardItem());
        var made = c.Made = new Item[Objects.Count]; Parallel.For(0, made.Length, i => { made[i] = ObjItem(Objects[i]); made[i].Self = i; });
        foreach (var it in made) (it.O.Alpha > 0.995f ? c.Solid : c.Clear).Add(it);
        c.All.AddRange(c.Solid); c.All.AddRange(c.Clear); if (stop.IsCancellationRequested) return null;
        c.Balls = Objects.Select(o => new Vector4(o.C, o.S * 0.62f)).ToArray();
        c.Casters = c.All.Where(i => i.O == null || i.O.Alpha > 0.3f).ToList(); c.Objs = c.Casters.Where(i => i.O != null).ToList();
        if (c.Objs.Count > 0) c.Map = LightMap.Make(c.Casters, c.Objs, c.Light, shadow);
        return stop.IsCancellationRequested ? null : c;
    }

    float[] zbuf = Array.Empty<float>(); int[] ids = Array.Empty<int>(); byte[] shadeF = Array.Empty<byte>(), shadeC = Array.Empty<byte>();
    /// <summary>Gives back the large buffers.</summary>
    public void Trim() { zbuf = Array.Empty<float>(); ids = Array.Empty<int>(); shadeF = shadeC = Array.Empty<byte>(); cache = null; }

    /// <summary>Draws the scene into BGRA pixels. ss: samples per pixel side for smooth edges (1 while moving). Returns false if it was cancelled.</summary>
    public bool Render(byte* dst, int stride, int w, int h, SceneCam cam, int ss = 1, int shadow = 1024, CancellationToken stop = default)
    {
        if (w < 2 || h < 2) return true;
        int sw = w * ss, sh = h * ss; var sc = cam.Scaled(ss);
        if (cache == null || cache.Shadow < shadow) { cache = Prepare(shadow, stop); if (cache == null) return false; }
        var solid = cache.Solid; var clear = cache.Clear; Parallel.ForEach(cache.All, it => ToScreen(it, sc));
        if (stop.IsCancellationRequested) return false;
        int n = sw * sh; if (zbuf.Length < n) { zbuf = new float[n]; ids = new int[n]; }
        var tone = Tone();
        if (shadeF.Length < n) { shadeF = new byte[n]; shadeC = new byte[n]; }
        fixed (float* z0 = zbuf) fixed (int* id0 = ids) fixed (byte* sf0 = shadeF) fixed (byte* sc0 = shadeC)
        {
            float* z = z0; int* id = id0; Raster(solid, z, id, sw, sh);
            byte* onFloor = cache.Casters.Count > 0 && cam.Eye.Y > Floor ? sf0 : null, onCanvas = cache.Objs.Count > 0 && cache.Light.Z > 0.05f && cam.Eye.Z > 0 ? sc0 : null; var li = cache.Light; float fl = Floor;
            if (onFloor != null) Outline(cache.Casters, p => { float hh = p.Y - fl; return (p - li * (hh / li.Y), hh); }, sc, onFloor, sw, sh);
            if (onCanvas != null) Outline(cache.Objs, p => (p - li * (p.Z / li.Z), p.Z), sc, onCanvas, sw, sh);
            if (stop.IsCancellationRequested) return false;
            var flats = Flats.OrderByDescending(f => MathF.Abs(cam.Eye.Z - f.Z)).ToArray();
            var ctx = new Ctx { S = this, Cam = sc, Items = solid, OnFloor = onFloor, OnCanvas = onCanvas, SW = sw, Map = cache.Map, Light = cache.Light, Tone = tone, Balls = cache.Balls, Flats = flats, FloorY = Floor, Grid = GridStep(), SS = ss };
            float inv = 1f / (ss * ss); var lut = Obj3DRender.ToSrgb;
            Parallel.For(0, h, (y, st) =>
            {
                if (stop.IsCancellationRequested) { st.Stop(); return; }
                byte* o = dst + y * (long)stride;
                for (int x = 0; x < w; x++, o += 4)
                {
                    Vector3 c;
                    if (ss == 1) { int q = y * sw + x; c = ctx.Pixel(x + 0.5f, y + 0.5f, id[q], z[q]); }
                    else
                    {
                        // the same surface in all samples: light it once; at edges light every sample
                        int q = y * ss * sw + x * ss, a = id[q] >> 20; bool same = true;
                        for (int j = 0; j < ss && same; j++) for (int i = 0; i < ss; i++) if (id[q + j * sw + i] >> 20 != a) { same = false; break; }
                        int e = q + (ss - 1) * sw + ss - 1;
                        if (same && a >= 0) same = ctx.Near(x * ss + 0.5f, y * ss + 0.5f, id[q], x * ss + ss - 0.5f, y * ss + ss - 0.5f, id[e]);
                        if (same) same = ctx.EvenShade(q, ss);
                        if (same && !ctx.FlatEdge((x + 0.5f) * ss, (y + 0.5f) * ss)) { int m = q + (ss / 2) * sw + ss / 2; float mx = x * ss + ss / 2 + 0.5f, my = y * ss + ss / 2 + 0.5f; c = ctx.Pixel(mx, my, id[m], z[m]); }
                        else { c = Vector3.Zero; for (int j = 0; j < ss; j++) for (int i = 0; i < ss; i++) { int m = q + j * sw + i; c += Vector3.Min(Vector3.One, ctx.Pixel(x * ss + i + 0.5f, y * ss + j + 0.5f, id[m], z[m])); } c *= inv; }
                    }
                    o[0] = (byte)(lut[(int)(Math.Clamp(c.Z, 0f, 1f) * 4096)] + 0.5f); o[1] = (byte)(lut[(int)(Math.Clamp(c.Y, 0f, 1f) * 4096)] + 0.5f);
                    o[2] = (byte)(lut[(int)(Math.Clamp(c.X, 0f, 1f) * 4096)] + 0.5f); o[3] = 255;
                }
            });
            if (stop.IsCancellationRequested) return false;

            // see-through objects, from far to near, each on top of what is already there
            foreach (var it in clear.OrderByDescending(i => Vector3.Distance(i.O.C, cam.Eye)))
            {
                var zs = new float[n]; var one = new List<Item> { it }; var idc = new int[n];
                fixed (float* zc0 = zs) fixed (int* ic0 = idc)
                {
                    float* zc = zc0; int* ic = ic0; Raster(one, zc, ic, sw, sh);
                    var cx = ctx.With(one); int yb0 = (int)Math.Clamp(it.Y0 / ss, 0, h - 1), yb1 = (int)Math.Clamp(it.Y1 / ss + 1, 0, h);
                    Parallel.For(yb0, yb1, y =>
                    {
                        byte* o = dst + y * (long)stride;
                        for (int x = 0; x < w; x++, o += 4)
                        {
                            var sum = Vector3.Zero; int k = 0;
                            for (int j = 0; j < ss; j++) for (int i = 0; i < ss; i++) { int m = (y * ss + j) * sw + x * ss + i; if (ic[m] >= 0 && zc[m] > z[m] && !cx.FlatHides(x * ss + i + 0.5f, y * ss + j + 0.5f, 1 / zc[m])) { sum += Vector3.Clamp(cx.Pixel(x * ss + i + 0.5f, y * ss + j + 0.5f, ic[m], zc[m], false), Vector3.Zero, Vector3.One); k++; } }
                            if (k == 0) continue;
                            sum /= k; float a = it.O.Alpha * k * inv;
                            o[0] = (byte)(o[0] + (lut[(int)(sum.Z * 4096)] - o[0]) * a + 0.5f); o[1] = (byte)(o[1] + (lut[(int)(sum.Y * 4096)] - o[1]) * a + 0.5f); o[2] = (byte)(o[2] + (lut[(int)(sum.X * 4096)] - o[2]) * a + 0.5f);
                        }
                    });
                }
            }
        }
        return !stop.IsCancellationRequested;
    }

    static void Raster(List<Item> items, float* z, int* id, int w, int h)
    {
        int nb = Math.Min(h, Environment.ProcessorCount * 4), bh = (h + nb - 1) / nb;
        Parallel.For(0, nb, b =>
        {
            int y0 = b * bh, y1 = Math.Min(h, y0 + bh); if (y0 >= y1) return;
            new Span<float>(z + (long)y0 * w, (y1 - y0) * w).Clear(); new Span<int>(id + (long)y0 * w, (y1 - y0) * w).Fill(-1);
            for (int k = 0; k < items.Count; k++) { var it = items[k]; if (it.Y1 < y0 || it.Y0 > y1) continue; Fill(it.X, it.Y, it.Z, it.I, it.Behind, w, y0, y1, new DepthPut(z, id, k)); }
        });
    }

    /// <summary>Distance between floor lines: a round number, about 12 across the canvas.</summary>
    public float GridStep()
    {
        float s = Size / 12, p = MathF.Pow(10, MathF.Floor(MathF.Log10(s))), f = s / p;
        return p * (f < 1.5f ? 1 : f < 3.5f ? 2 : f < 7.5f ? 5 : 10);
    }

    /// <summary>Everything needed to light one pixel.</summary>
    sealed class Ctx
    {
        public Scene3D S; public SceneCam Cam; public List<Item> Items; public byte* OnFloor, OnCanvas; public int SW; public LightMap Map; public Vector3 Light; public Tones Tone;
        public Vector4[] Balls; public SceneFlat[] Flats; public float FloorY, Grid; public int SS;
        public Ctx With(List<Item> items) { var c = (Ctx)MemberwiseClone(); c.Items = items; return c; }

        /// <summary>Weights of the triangle's corners at a pixel, corrected for perspective.</summary>
        static (float a, float b, float c) Weights(Item it, int t, float x, float y)
        {
            int ia = it.I[t * 3], ib = it.I[t * 3 + 1], ic = it.I[t * 3 + 2]; float ax = it.X[ia], ay = it.Y[ia], bx = it.X[ib], by = it.Y[ib], cx = it.X[ic], cy = it.Y[ic];
            float inv = 1 / ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax)), w0 = ((bx - x) * (cy - y) - (by - y) * (cx - x)) * inv, w1 = ((cx - x) * (ay - y) - (cy - y) * (ax - x)) * inv;
            float q0 = w0 * it.Z[ia], q1 = w1 * it.Z[ib], q2 = (1 - w0 - w1) * it.Z[ic], s = 1 / (q0 + q1 + q2); return (q0 * s, q1 * s, q2 * s);
        }
        Vector3 Normal(int id, float x, float y) { var it = Items[id >> 20]; int t = id & 0xFFFFF; var (a, b, c) = Weights(it, t, x, y); return Vector3.Normalize(it.N[it.I[t * 3]] * a + it.N[it.I[t * 3 + 1]] * b + it.N[it.I[t * 3 + 2]] * c); }
        /// <summary>Do the two corners of a pixel show nearly the same piece of surface?</summary>
        public bool Near(float x0, float y0, int i0, float x1, float y1, int i1) => i0 == i1 || Vector3.Dot(Normal(i0, x0, y0), Normal(i1, x1, y1)) > 0.985f;

        /// <summary>No edge of a shadow runs through the pixel.</summary>
        public bool EvenShade(int q, int ss)
        {
            int a = OnFloor != null ? OnFloor[q] : 0, b = OnCanvas != null ? OnCanvas[q] : 0;
            for (int j = 0; j < ss; j++) for (int i = 0; i < ss; i++) { int o = q + j * SW + i; if ((OnFloor != null && OnFloor[o] != a) || (OnCanvas != null && OnCanvas[o] != b)) return false; }
            return true;
        }

        /// <summary>Is the pixel on the border of a flat picture?</summary>
        public bool FlatEdge(float x, float y)
        {
            if (Flats.Length == 0) return false;
            var d = Cam.Ray(x, y); float hw = S.W / 2, hh = S.H / 2;
            foreach (var f in Flats)
            {
                float t = (f.Z - Cam.Eye.Z) / d.Z; if (!(t > 0)) continue;
                float px = MathF.Abs(Cam.Eye.X + d.X * t), py = MathF.Abs(Cam.Eye.Y + d.Y * t), e = t * SS / Cam.F * 1.5f / MathF.Max(0.15f, MathF.Abs(d.Z));
                if ((MathF.Abs(px - hw) < e && py < hh + e) || (MathF.Abs(py - hh) < e && px < hw + e)) return true;
            }
            return false;
        }
        public bool FlatHides(float x, float y, float depth)
        {
            var d = Cam.Ray(x, y);
            foreach (var f in Flats) { float t = (f.Z - Cam.Eye.Z) / d.Z; if (t > 0 && t < depth && Sample(f, Cam.Eye + d * t, t, d.Z, out _, out float a) && a > 0.5f) return true; }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        bool Sample(SceneFlat f, Vector3 p, float t, float dz, out Vector3 prem, out float a)
        {
            prem = default; a = 0; float u = p.X / S.W + 0.5f, v = 0.5f - p.Y / S.H; if (u < 0 || v < 0 || u >= 1 || v >= 1) return false;
            // the version of the picture whose pixels are about as large as the screen's
            float texel = S.W / f.Mips[0].Width, lod = MathF.Log2(MathF.Max(1, t * SS / Cam.F / MathF.Sqrt(MathF.Max(0.06f, MathF.Abs(dz) / MathF.Sqrt(dz * dz + 1))) / texel)); int k = Math.Clamp((int)(lod + 0.35f), 0, f.Mips.Length - 1);
            var b = f.Mips[k]; int w = b.Width, h = b.Height, rb = b.RowBytes; byte* px = (byte*)b.GetPixels();
            float x = u * w - 0.5f, y = v * h - 0.5f; int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y); float fx = x - x0, fy = y - y0;
            int xa = Math.Max(x0, 0), xb = Math.Min(x0 + 1, w - 1), ya = Math.Max(y0, 0), yb = Math.Min(y0 + 1, h - 1);
            byte* p00 = px + ya * (long)rb + xa * 4, p10 = px + ya * (long)rb + xb * 4, p01 = px + yb * (long)rb + xa * 4, p11 = px + yb * (long)rb + xb * 4;
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            float B(int i) => p00[i] * w00 + p10[i] * w10 + p01[i] * w01 + p11[i] * w11;
            float al = B(3); if (al < 0.5f) return false; float ia = 255 / al; a = al / 255 * f.Alpha;
            static float L(float c) { if (c >= 255) return 1; int i = (int)c; return Obj3DRender.Lin8[i] + (Obj3DRender.Lin8[i + 1] - Obj3DRender.Lin8[i]) * (c - i); }
            prem = new Vector3(L(B(2) * ia), L(B(1) * ia), L(B(0) * ia)) * a; return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public Vector3 Pixel(float x, float y, int id, float iz, bool withFlats = true)
        {
            var d = Cam.Ray(x, y); Vector3 c; float depth;
            if (id >= 0)
            {
                depth = 1 / iz; var it = Items[id >> 20]; int t = id & 0xFFFFF; var (a, b, g) = Weights(it, t, x, y); int ia = it.I[t * 3], ib = it.I[t * 3 + 1], ic = it.I[t * 3 + 2];
                var p = it.P[ia] * a + it.P[ib] * b + it.P[ic] * g; var n = Vector3.Normalize(it.N[ia] * a + it.N[ib] * b + it.N[ic] * g); var v = -Vector3.Normalize(d);
                float nl = Vector3.Dot(n, Light), lit = nl > -0.05f && Map != null ? Map.Lit(p, n, MathF.Max(0, nl)) : 1;
                if (it.O == null) c = Shade(n, p, v, Light, n.Z < -0.5f || Map != null ? lit : 1, Occlusion(p, n, Balls, -1) * FloorDark(p), 0.5f, it.Mat, Tone);
                else
                {
                    var mat = it.Mat;
                    if (it.Tex != null)
                    {
                        Obj3DRender.SampleTex(it.Tex, it.At, it.Src[ia] * a + it.Src[ib] * b + it.Src[ic] * g, out var prem, out float pa);
                        if (pa > 0.001f) mat = new Obj3DRender.Mat(Vector3.Max(prem + it.Base * (1 - pa), new Vector3(0.04f)), mat.Gloss);
                    }
                    c = Shade(n, p, v, Light, lit, Occlusion(p, n, Balls, it.Self) * FloorDark(p), Math.Clamp((p.Y - it.O.C.Y) / it.O.S * 0.5f + 0.5f, 0, 1), mat, Tone);
                }
            }
            else
            {
                var dir = Vector3.Normalize(d); depth = float.MaxValue; c = Sky(Tone, dir);
                if (d.Y < -1e-4f && Cam.Eye.Y > FloorY) { float t = (FloorY - Cam.Eye.Y) / d.Y; depth = t; c = FloorAt(Cam.Eye + d * t, d, t, c, (int)y * SW + (int)x); }
            }
            if (withFlats)
                foreach (var f in Flats)
                {
                    float t = (f.Z - Cam.Eye.Z) / d.Z; if (!(t > 0) || t >= depth) continue;
                    var p = Cam.Eye + d * t; if (!Sample(f, p, t, d.Z, out var col, out float a)) continue;
                    c = c * (1 - a) + (OnCanvas != null && f.Z == 0 && OnCanvas[(int)y * SW + (int)x] != 0 ? col * 0.62f : col);
                }
            return c;
        }

        /// <summary>Things get a little darker where they meet the floor.</summary>
        float FloorDark(Vector3 p) => 1 - 0.18f * MathF.Exp(-MathF.Max(0, p.Y - FloorY) / (S.Size * 0.03f));

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        Vector3 FloorAt(Vector3 p, Vector3 d, float t, Vector3 sky, int o)
        {
            float r = MathF.Sqrt(p.X * p.X + p.Z * p.Z) / S.Size, fade = 1 - MathF.Exp(-r * r * 0.10f);
            if (fade > 0.996f) return sky;
            var c = Tone.Floor * (1 + 0.10f * MathF.Exp(-r * r * 0.9f));
            // grid lines keep their width on the screen and fade out before they would flicker
            float e = t * SS / Cam.F, ky = MathF.Max(0.02f, -d.Y / d.Length()), ax = e * (1 + (1 / ky - 1) * MathF.Abs(d.X) / MathF.Sqrt(d.X * d.X + d.Z * d.Z + 1e-9f)), az = e * (1 + (1 / ky - 1) * MathF.Abs(d.Z) / MathF.Sqrt(d.X * d.X + d.Z * d.Z + 1e-9f));
            float Line(float v, float px, float step, float w) { float q = MathF.Abs(v / step - MathF.Round(v / step)) * step, hw = px * w * 0.5f; return Math.Clamp((hw + px * 0.5f - q) / px, 0, 1) * Math.Clamp((step / px - 3) / 9, 0, 1); }
            float g1 = MathF.Max(Line(p.X, ax, Grid, 1), Line(p.Z, az, Grid, 1)), g5 = MathF.Max(Line(p.X, ax, Grid * 5, 1.5f), Line(p.Z, az, Grid * 5, 1.5f));
            c = Vector3.Lerp(c, Tone.Line, MathF.Max(g1 * 0.32f, g5 * 0.62f));
            if (OnFloor != null && OnFloor[o] != 0) c *= S.Dark ? 0.50f : 0.62f;
            return Vector3.Lerp(c, sky, fade);
        }
    }

    // ---------------------------------------------------------------- what is under the pointer

    public readonly record struct Hit(int Obj, bool Canvas, bool Floor, Vector3 P, float Depth, Vector3 Local, Vector3 N);

    /// <summary>The first thing the ray meets: an object, the canvas or the floor (Obj = -1, Canvas = Floor = false: nothing).</summary>
    public Hit Pick(SceneCam cam, float x, float y, int skip = -1)
    {
        var d = cam.Ray(x, y); var best = new Hit(-1, false, false, default, float.MaxValue, default, default);
        for (int i = 0; i < Objects.Count; i++)
        {
            if (i == skip) continue;
            var o = Objects[i]; var lo = o.R.ApplyT(cam.Eye - o.C) / o.S; var ld = o.R.ApplyT(d) / o.S;
            if (Obj3DRender.RayMesh(o.Kind, o.St, lo, ld, out float t, out var lp, out var ln) && t < best.Depth) best = new Hit(i, false, false, cam.Eye + d * t, t, lp, ln);
        }
        float tc = -cam.Eye.Z / d.Z;
        if (tc > 0 && tc < best.Depth) { var p = cam.Eye + d * tc; if (MathF.Abs(p.X) <= W / 2 && MathF.Abs(p.Y) <= H / 2) best = new Hit(-1, true, false, p, tc, default, new Vector3(0, 0, MathF.Sign(cam.Eye.Z))); }
        float tf = (Floor - cam.Eye.Y) / d.Y;
        if (d.Y < 0 && tf > 0 && tf < best.Depth && tf < Size * 12) best = new Hit(-1, false, true, cam.Eye + d * tf, tf, default, Vector3.UnitY);
        return best;
    }
}
