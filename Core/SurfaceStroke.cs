using System.Numerics;
using SkiaSharp;

namespace Painter;

public static unsafe partial class Obj3DRender
{
    /// <summary>A brush stroke on an object in the 3D scene. The brush is a ball that runs along the surface (object space), so the paint sits where
    /// the pointer touched, from whatever side the camera looks. Overlaps within the stroke don't darken. Tex is the painted surface so far.</summary>
    public sealed class SurfaceStroke
    {
        readonly Atlas at; readonly Mesh mesh; readonly Vector4[] tris; readonly PaintTex start; readonly byte[][] cov; readonly Vector3 map, ni;
        readonly Vector3 col; readonly float op, hard, r; readonly bool erase; Vector3? last; Vector3 lastN;
        public PaintTex Tex { get; private set; }
        public bool Any { get; private set; }
        /// <summary>Only paint where this says so (point on the object as it is, unit sphere): the selection.</summary>
        public Func<Vector3, bool> Where;
        readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> hit = new();

        /// <summary>radius: of the brush, in object units (the object's bounding sphere has radius 1).</summary>
        public SurfaceStroke(string kind, Vector3 st, PaintTex tex, SKColor color, float opacity, float hard, bool erase, float radius)
        {
            at = Atlas.For(kind); mesh = BakeMesh(kind); map = st / Span(kind, st); ni = Vector3.One / map; tris = st == Vector3.One ? Balls(kind, mesh) : Around(mesh, map); start = tex != null && tex.Tiles.Length == at.Tiles ? tex : null; Tex = start; cov = new byte[at.Tiles][];
            col = new Vector3(Lin8[color.Red], Lin8[color.Green], Lin8[color.Blue]); op = Math.Clamp(opacity, 0.01f, 1); this.hard = Math.Clamp(hard, 0, 0.97f); this.erase = erase; r = MathF.Max(radius, 0.003f);
        }

        static readonly Dictionary<string, Vector4[]> balls = new();
        /// <summary>A ball around every triangle, for finding the ones near the brush quickly.</summary>
        static Vector4[] Balls(string kind, Mesh m)
        {
            lock (balls)
            {
                if (balls.TryGetValue(kind, out var b)) return b;
                return balls[kind] = Around(m, Vector3.One);
            }
        }
        static Vector4[] Around(Mesh m, Vector3 map)
        {
            var b = new Vector4[m.I.Length / 3];
            for (int t = 0; t < b.Length; t++) { Vector3 A = m.P[m.I[t * 3]] * map, B = m.P[m.I[t * 3 + 1]] * map, C = m.P[m.I[t * 3 + 2]] * map, c = (A + B + C) / 3; b[t] = new Vector4(c, MathF.Sqrt(MathF.Max(Vector3.DistanceSquared(A, c), MathF.Max(Vector3.DistanceSquared(B, c), Vector3.DistanceSquared(C, c))))); }
            return b;
        }

        /// <summary>The brush left the object: the next Add starts a new piece.</summary>
        public void Lift() => last = null;

        public void Add(Vector3 p, Vector3 n)
        {
            var a = last ?? p; var na = last == null ? n : lastN; var d = p - a; float l2 = d.LengthSquared();
            if (last != null && l2 < r * r * 0.0016f) return;
            last = p; lastN = n; float inv = l2 > 1e-10f ? 1 / l2 : 0, r2 = r * r, edge = MathF.Max(1 - hard, 0.004f / r);
            var near = new List<int>();
            for (int t = 0; t < tris.Length; t++)
            {
                var q = new Vector3(tris[t].X, tris[t].Y, tris[t].Z) - a; float u = Math.Clamp(Vector3.Dot(q, d) * inv, 0, 1), R = r + tris[t].W;
                if ((q - d * u).LengthSquared() <= R * R) near.Add(t);
            }
            Parallel.For(0, near.Count, i =>
            {
                int t = near[i], ia = mesh.I[t * 3], ib = mesh.I[t * 3 + 1], ic = mesh.I[t * 3 + 2];
                Texels(at, mesh.P[ia], mesh.P[ib], mesh.P[ic], mesh.N[ia], mesh.N[ib], mesh.N[ic], (f, x, y, P, N) =>
                {
                    var q = P * map - a; float u = Math.Clamp(Vector3.Dot(q, d) * inv, 0, 1), d2 = (q - d * u).LengthSquared(); if (d2 >= r2) return;
                    // not through to the other side of a thin object
                    float face = Vector3.Dot(Vector3.Normalize(N * ni), Vector3.Lerp(na, n, u)); if (face < -0.15f) return;
                    float v = Smooth(0, 1, (1 - MathF.Sqrt(d2) / r) / edge) * Smooth(-0.15f, 0.1f, face); byte b = (byte)(v * 255 + 0.5f); if (b == 0 || (Where != null && !Where(P * map))) return;
                    int ti = f * at.TPF + (y >> 5) * at.TX + (x >> 5); var ct = cov[ti];
                    if (ct == null) { Interlocked.CompareExchange(ref cov[ti], new byte[PaintTex.TT], null); ct = cov[ti]; }
                    int o = ((y & 31) << 5) + (x & 31); if (b > ct[o]) { ct[o] = b; hit.TryAdd(ti, 0); }
                });
            });
        }

        /// <summary>Lays the new paint on the surface (once for all points of a mouse move).</summary>
        public void Apply()
        {
            if (hit.IsEmpty) return;
            Any = true; var tiles = Tex != null ? (byte[][])Tex.Tiles.Clone() : new byte[at.Tiles][];
            Parallel.ForEach(hit.Keys, ti => tiles[ti] = MixTile(start?.Tiles[ti], cov[ti], col, op, erase));
            Tex = new PaintTex(at.Torus, tiles); hit.Clear();
        }
    }
}
