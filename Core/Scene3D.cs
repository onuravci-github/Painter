using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SkiaSharp;

namespace Painter;

/// <summary>A 3D object in the 3D view. World units are document pixels: x right, y up, z towards the viewer; the canvas stands at z = 0,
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

/// <summary>A flat picture in the 3D view (the canvas, or one layer when the layers are spread out), parallel to the canvas at depth Z.
/// Mips: the picture and its halves, premultiplied BGRA.</summary>
/// Opaque: no hole anywhere, nothing behind it can be seen.
public sealed class SceneFlat { public SKBitmap[] Mips; public float Z, Alpha = 1; public bool Opaque; }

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
/// The 3D view: the canvas as a thin board and all 3D objects in the same space, free in the air. The objects are drawn by the same code and in the
/// same quality as in the flat view (ObjDraw); the canvas takes part in the comparison of depths, so objects can stand in front of it, behind
/// it or go through it. Every picture is a finished one, also while the camera or an object moves.
/// </summary>
public sealed unsafe class Scene3D
{
    public float W = 1000, H = 700;          // canvas
    public List<SceneObj> Objects = new();
    public List<SceneFlat> Flats = new();
    public bool Board = true;                // the canvas has paper (false: see-through canvas)
    public bool Dark;
    public float LX = Obj3DInfo.DefLX, LY = Obj3DInfo.DefLY;

    public float Size => Math.Max(W, H);
    float Thick => Size * 0.012f;

    // ---------------------------------------------------------------- the canvas

    /// <summary>frontHidden: a picture without holes covers the front, so only a narrow border of it is drawn.</summary>
    ObjPlace BoardPlace(in SceneCam cam, bool frontHidden)
    {
        var P = new List<Vector3>(); var N = new List<Vector3>(); var I = new List<int>(); var half = new Vector3(W / 2, H / 2, Thick / 2); var c = new Vector3(0, 0, -Thick / 2);
        foreach (var (n, u, v) in new[] { (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY), (Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX) })
        {
            if (frontHidden && n.Z > 0)
            {
                const float e = 0.985f; foreach (var (a0, b0, a1, b1) in new[] { (-1f, -1f, 1f, -e), (-1f, e, 1f, 1f), (-1f, -e, -e, e), (e, -e, 1f, e) }) { int q = P.Count; foreach (var (a, b) in new[] { (a0, b0), (a1, b0), (a1, b1), (a0, b1) }) { P.Add(c + (n + u * a + v * b) * half); N.Add(n); } I.AddRange(new[] { q, q + 1, q + 2, q, q + 2, q + 3 }); }
                continue;
            }
            int s = P.Count; foreach (var (a, b) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }) { P.Add(c + (n + u * a + v * b) * half); N.Add(n); } I.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        int k = P.Count; var pl = new ObjPlace { Mesh = new Obj3DRender.Mesh { P = P.ToArray(), Src = P.ToArray(), N = N.ToArray(), I = I.ToArray() }, X = new float[k], Y = new float[k], Z = new float[k], Iw = new float[k], P = new Vector3[k], N = N.ToArray(), Eye = cam.Eye / Size };
        for (int i = 0; i < k; i++) { var (p, z) = cam.Project(P[i]); if (z < Size * 0.01f) { pl.Cut = true; break; } pl.X[i] = p.X; pl.Y[i] = p.Y; pl.Z[i] = pl.Iw[i] = 1 / z; pl.P[i] = P[i] / Size; }
        return pl;
    }

    ObjPicture canvas; SceneCam canvasCam; int canvasW, canvasH; bool canvasOld = true;
    /// <summary>The pictures on the canvas changed.</summary>
    public void CanvasChanged() => canvasOld = true;

    /// <summary>The board with the picture on it (and the spread-out layers in front) as one picture with depth.</summary>
    ObjPicture Canvas(int w, int h, SceneCam cam)
    {
        if (!canvasOld && canvas != null && canvasW == w && canvasH == h && Same(cam, canvasCam)) return canvas;
        var c = canvas; if (c == null || c.W != w || c.H != h) c = new ObjPicture { W = w, H = h, Px = new uint[w * h], Z = new float[w * h], Slope = new float[w * h] }; else Array.Clear(c.Px);
        canvasCam = cam; canvasW = w; canvasH = h; canvasOld = false; var col = Dark ? new SKColor(0xA9, 0xAE, 0xBA) : new SKColor(0xD5, 0xD9, 0xE2);
        var board = Board ? ObjDraw.Draw(BoardPlace(cam, cam.Eye.Z >= 0 && Flats.Any(f => f.Opaque && f.Z == 0 && f.Alpha >= 1)), new SKRectI(0, 0, w, h), col, false, null, "cube", Obj3DRender.LightPos(LX, LY)) : null; bool front = cam.Eye.Z >= 0;
        if (board != null && front) Lay(c, board); foreach (var f in Flats.OrderBy(f => front ? f.Z : -f.Z)) Flat(c, f, cam); if (board != null && !front) Lay(c, board);
        return canvas = c;
    }
    static void Lay(ObjPicture c, ObjPicture b) => Parallel.For(0, b.H, y => { for (int x = 0; x < b.W; x++) { int o = y * b.W + x, q = (b.Y + y) * c.W + b.X + x; uint p = b.Px[o]; if (p >> 24 == 0) continue; c.Px[q] = ObjDraw.Over(p, c.Px[q]); if (p >> 24 > 127 || c.Z[q] == 0) { c.Z[q] = b.Z[o]; c.Slope[q] = b.Slope[o]; } } });

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Flat(ObjPicture c, SceneFlat f, SceneCam cam)
    {
        // the frame on the screen, for soft edges
        var q = new[] { new Vector3(-W / 2, H / 2, f.Z), new Vector3(W / 2, H / 2, f.Z), new Vector3(W / 2, -H / 2, f.Z), new Vector3(-W / 2, -H / 2, f.Z) }.Select(p => cam.Project(p)).ToArray(); bool cut = q.Any(p => p.z < Size * 0.01f); var e = new Vector3[4];
        if (!cut) { float turn = 0; for (int i = 0; i < 4; i++) { var a = q[i].p; var b = q[(i + 1) % 4].p; turn += a.X * b.Y - b.X * a.Y; } for (int i = 0; i < 4; i++) { var a = q[i].p; var b = q[(i + 1) % 4].p; float dx = b.X - a.X, dy = b.Y - a.Y, l = MathF.Max(1e-3f, MathF.Sqrt(dx * dx + dy * dy)) * MathF.Sign(turn); e[i] = new Vector3(-dy / l, dx / l, (dy * a.X - dx * a.Y) / l); } }
        int x0 = 0, x1 = c.W, y0 = 0, y1 = c.H; if (!cut) { x0 = Math.Clamp((int)q.Min(p => p.p.X) - 1, 0, c.W); x1 = Math.Clamp((int)q.Max(p => p.p.X) + 2, 0, c.W); y0 = Math.Clamp((int)q.Min(p => p.p.Y) - 1, 0, c.H); y1 = Math.Clamp((int)q.Max(p => p.p.Y) + 2, 0, c.H); }
        var lv = f.Mips.Select(m => (p: m.GetPixels(), w: m.Width, h: m.Height, s: m.RowBytes)).ToArray(); float texel = W / lv[0].w, iF = 1 / cam.F, dep = f.Z - cam.Eye.Z; uint al = (uint)(Math.Clamp(f.Alpha, 0, 1) * 255 + 0.5f); const int Span = 16;
        Parallel.For(y0, y1, y =>
        {
            float sy = y + 0.5f; Vector3 d0 = cam.Ray(0.5f, sy), dx = cam.Right * iF; float Cov(float sx) { float v = float.MaxValue; for (int i = 0; i < 4; i++) v = MathF.Min(v, e[i].X * sx + e[i].Y * sy + e[i].Z); return v; }
            // the size of a screen pixel on the picture decides which version is read; two are mixed, so nothing jumps while the camera moves
            float Lod(Vector3 d) { float t = dep / d.Z, foot = MathF.Abs(t) * iF * MathF.Sqrt(1 + (d.X * d.X + d.Y * d.Y) / (d.Z * d.Z)) / texel; return foot <= 1 ? 0 : MathF.Min(MathF.Log2(foot), lv.Length - 1); }
            // what changes slowly is worked out every 16 pixels and in a straight line between them
            for (int xs = x0; xs < x1; xs += Span)
            {
                int xe = Math.Min(xs + Span, x1); Vector3 da = d0 + dx * xs, db = d0 + dx * (xe - 1); bool whole = false; if (!cut) { float ca = Cov(xs + 0.5f), cb = Cov(xe - 0.5f); whole = ca >= 1 && cb >= 1; }
                if (dep / da.Z <= 0 && dep / db.Z <= 0) continue; float la = Lod(da), ls = (Lod(db) - la) / Math.Max(1, xe - 1 - xs), sl = SlopeAt(cam, f.Z, (xs + xe) * 0.5f, sy, cam.Ray((xs + xe) * 0.5f, sy).Z / dep);
                for (int x = xs; x < xe; x++)
                {
                    float cov = 1; if (!cut && !whole) { cov = Math.Clamp(Cov(x + 0.5f) + 0.5f, 0, 1); if (cov <= 0) continue; }
                    var d = d0 + dx * x; float t = dep / d.Z; if (!(t > 0)) continue; float px = cam.Eye.X + d.X * t, py = cam.Eye.Y + d.Y * t; if (cut && (MathF.Abs(px) > W / 2 || MathF.Abs(py) > H / 2)) continue;
                    float u = Math.Clamp(px / W + 0.5f, 0, 1), v = Math.Clamp(0.5f - py / H, 0, 1), lod = MathF.Max(0, la + ls * (x - xs)); int k = (int)lod; float fr = lod - k;
                    uint s = Sample(lv[k], u, v); if (fr > 0.02f && k + 1 < lv.Length) s = ObjDraw.Blend(Sample(lv[k + 1], u, v), s, fr); if (al < 255) s = ObjDraw.Scale(s, al); if (cov < 1) s = ObjDraw.Scale(s, (uint)(cov * 255 + 0.5f)); if (s >> 24 == 0) continue;
                    int o = y * c.W + x; c.Px[o] = ObjDraw.Over(s, c.Px[o]); if (s >> 24 > 127 || c.Z[o] == 0) { c.Z[o] = 1 / t; c.Slope[o] = sl; }
                }
            }
        });
    }
    static float SlopeAt(in SceneCam cam, float z, float x, float y, float iz) { var a = cam.Ray(x + 1, y); var b = cam.Ray(x, y + 1); float q = z - cam.Eye.Z; return MathF.Abs(a.Z / q - iz) + MathF.Abs(b.Z / q - iz); }

    static uint Sample((nint p, int w, int h, int s) b, float u, float v)
    {
        float x = u * b.w - 0.5f, y = v * b.h - 0.5f; int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y); uint fx = (uint)((x - x0) * 256), fy = (uint)((y - y0) * 256); int xa = Math.Max(x0, 0), xb = Math.Min(x0 + 1, b.w - 1); uint* r0 = (uint*)(b.p + Math.Max(y0, 0) * (nint)b.s), r1 = (uint*)(b.p + Math.Min(y0 + 1, b.h - 1) * (nint)b.s);
        if (xb != xa + 1) return Mix(Mix(r0[xa], r0[xb], fx), Mix(r1[xa], r1[xb], fx), fy);
        // the four points around the place, all colors at once
        var a = Vector128.WidenLower(Vector128.CreateScalar(*(ulong*)(r0 + xa)).AsByte()); var c = Vector128.WidenLower(Vector128.CreateScalar(*(ulong*)(r1 + xa)).AsByte()); var half = Vector128.Create((ushort)128);
        a = (a * (ushort)(256 - fy) + c * (ushort)fy + half) >>> 8; var m = (a * Vector128.Create((ulong)(256 - fx) * 0x0001000100010001UL, (ulong)fx * 0x0001000100010001UL).AsUInt16()); m = (m + Vector128.Shuffle(m, Vector128.Create((ushort)4, 5, 6, 7, 4, 5, 6, 7)) + half) >>> 8;
        return Vector128.Narrow(m, m).AsUInt32()[0];
    }
    static uint Mix(uint a, uint b, uint f) { if (a == b) return a; uint g = 256 - f, rb = ((a & 0xFF00FF) * g + (b & 0xFF00FF) * f + 0x800080) >> 8 & 0xFF00FF, ag = ((a >> 8 & 0xFF00FF) * g + (b >> 8 & 0xFF00FF) * f + 0x800080) & 0xFF00FF00; return rb | ag; }

    // ---------------------------------------------------------------- the picture

    static bool Same(in SceneCam a, in SceneCam b) => a.Eye == b.Eye && a.Fwd == b.Fwd && a.Up == b.Up && a.F == b.F && a.Cx == b.Cx && a.Cy == b.Cy;
    sealed class Kept { public SceneObj O; public SceneCam Cam; public float LX, LY; public ObjPicture Pic; }
    readonly System.Collections.Concurrent.ConcurrentDictionary<Layer, Kept> kept = new();
    /// <summary>Gives back the large buffers.</summary>
    public void Trim() { canvas = null; canvasOld = true; kept.Clear(); }

    static bool Same(SceneObj a, SceneObj b) => a.Kind == b.Kind && a.C == b.C && a.S == b.S && a.St == b.St && a.R.Equals(b.R) && a.Color == b.Color && a.Gloss == b.Gloss && a.Paint == b.Paint;

    ObjPicture Picture(SceneObj o, SceneCam cam, SKRectI all)
    {
        Kept k = o.L == null ? null : kept.GetOrAdd(o.L, _ => new Kept()); if (k?.O != null && Same(k.O, o) && Same(k.Cam, cam) && k.LX == LX && k.LY == LY) return k.Pic;
        var place = ObjDraw.InScene(o, cam); var pic = place.Cut ? null : ObjDraw.Draw(place, all, o.Color, o.Gloss, o.Paint, o.Kind, Obj3DRender.LightPos(LX, LY), k?.Pic); if (k != null) { k.O = o.Clone(); k.Cam = cam; k.LX = LX; k.LY = LY; k.Pic = pic; } return pic;
    }

    /// <summary>Draws the view into opaque BGRA pixels.</summary>
    public void Render(byte* dst, int stride, int w, int h, SceneCam cam)
    {
        if (w < 2 || h < 2) return; var all = new SKRectI(0, 0, w, h); var pics = new List<(ObjPicture, float)>();
        // the canvas and all objects at the same time
        var made = new ObjPicture[Objects.Count + 1]; Parallel.For(0, made.Length, i => made[i] = i == 0 ? Canvas(w, h, cam) : Picture(Objects[i - 1], cam, all));
        pics.Add((made[0], 1)); for (int i = 1; i < made.Length; i++) if (made[i] != null) pics.Add((made[i], Objects[i - 1].Alpha));
        uint* d = (uint*)dst; int s = stride / 4; ObjDraw.Merge(pics, all, d, s);
        // backdrop: a calm, even gradient
        Vector3 a = Dark ? new(0x2C, 0x30, 0x3C) : new(0xF4, 0xF6, 0xFA), b = Dark ? new(0x1C, 0x1F, 0x28) : new(0xD3, 0xDA, 0xE6);
        Parallel.For(0, h, y => { float t = (y + 0.5f) / h; var c = a + (b - a) * (t * t * (3 - 2 * t)); uint* row = d + (long)y * s; fixed (float* di = BrushTex.Dither) for (int x = 0; x < w; x++) { uint p = row[x]; if (p >> 24 == 255) continue; float r = di[((y & 63) << 6) | (x & 63)]; row[x] = ObjDraw.Over(p, 0xFF000000u | (uint)(c.X + r) << 16 | (uint)(c.Y + r) << 8 | (uint)(c.Z + r)); } });
    }

    // ---------------------------------------------------------------- what is under the pointer

    public readonly record struct Hit(int Obj, bool Canvas, Vector3 P, float Depth, Vector3 Local, Vector3 N);

    /// <summary>The first thing the ray meets: an object or the canvas (Obj = -1, Canvas = false: nothing).</summary>
    public Hit Pick(SceneCam cam, float x, float y)
    {
        var d = cam.Ray(x, y); var best = new Hit(-1, false, default, float.MaxValue, default, default);
        for (int i = 0; i < Objects.Count; i++)
        {
            var o = Objects[i]; var lo = o.R.ApplyT(cam.Eye - o.C) / o.S; var ld = o.R.ApplyT(d) / o.S;
            if (Obj3DRender.RayMesh(o.Kind, o.St, lo, ld, out float t, out var lp, out var ln) && t < best.Depth) best = new Hit(i, false, cam.Eye + d * t, t, lp, ln);
        }
        float tc = -cam.Eye.Z / d.Z;
        if (tc > 0 && tc < best.Depth) { var p = cam.Eye + d * tc; if (MathF.Abs(p.X) <= W / 2 && MathF.Abs(p.Y) <= H / 2) best = new Hit(-1, true, p, tc, default, new Vector3(0, 0, MathF.Sign(cam.Eye.Z))); }
        return best;
    }
}
