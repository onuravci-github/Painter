using System.Diagnostics;
using System.Numerics;
using SkiaSharp;

namespace Painter;

/// <summary>3×3 rotation matrix (column vectors, view space: x right, y up, z toward the viewer).</summary>
public readonly struct M3
{
    public readonly float A, B, C, D, E, F, G, H, I; // rows: (A B C) (D E F) (G H I)
    public M3(float a, float b, float c, float d, float e, float f, float g, float h, float i) { A = a; B = b; C = c; D = d; E = e; F = f; G = g; H = h; I = i; }

    static float Rad(float deg) => deg * MathF.PI / 180f;
    public static M3 RotX(float deg) { float c = MathF.Cos(Rad(deg)), s = MathF.Sin(Rad(deg)); return new(1, 0, 0, 0, c, -s, 0, s, c); }
    public static M3 RotY(float deg) { float c = MathF.Cos(Rad(deg)), s = MathF.Sin(Rad(deg)); return new(c, 0, s, 0, 1, 0, -s, 0, c); }
    public static M3 RotZ(float deg) { float c = MathF.Cos(Rad(deg)), s = MathF.Sin(Rad(deg)); return new(c, -s, 0, s, c, 0, 0, 0, 1); }

    public static M3 operator *(M3 x, M3 y) => new(
        x.A * y.A + x.B * y.D + x.C * y.G, x.A * y.B + x.B * y.E + x.C * y.H, x.A * y.C + x.B * y.F + x.C * y.I,
        x.D * y.A + x.E * y.D + x.F * y.G, x.D * y.B + x.E * y.E + x.F * y.H, x.D * y.C + x.E * y.F + x.F * y.I,
        x.G * y.A + x.H * y.D + x.I * y.G, x.G * y.B + x.H * y.E + x.I * y.H, x.G * y.C + x.H * y.F + x.I * y.I);

    public Vector3 Apply(Vector3 v) => new(A * v.X + B * v.Y + C * v.Z, D * v.X + E * v.Y + F * v.Z, G * v.X + H * v.Y + I * v.Z);
    /// <summary>Applies the transpose (the inverse for a rotation matrix: view → object).</summary>
    public Vector3 ApplyT(Vector3 v) => new(A * v.X + D * v.Y + G * v.Z, B * v.X + E * v.Y + H * v.Z, C * v.X + F * v.Y + I * v.Z);
    /// <summary>Rotation by an angle (degrees) around a unit axis.</summary>
    public static M3 Axis(Vector3 u, float deg)
    {
        float a = deg * MathF.PI / 180f, c = MathF.Cos(a), s = MathF.Sin(a), t = 1 - c;
        return new(t * u.X * u.X + c, t * u.X * u.Y - s * u.Z, t * u.X * u.Z + s * u.Y,
                   t * u.X * u.Y + s * u.Z, t * u.Y * u.Y + c, t * u.Y * u.Z - s * u.X,
                   t * u.X * u.Z - s * u.Y, t * u.Y * u.Z + s * u.X, t * u.Z * u.Z + c);
    }

    /// <summary>Object → view: first yaw (y axis), then pitch (x), then roll (z).</summary>
    public static M3 Euler(float yaw, float pitch, float roll) => RotZ(roll) * RotX(pitch) * RotY(yaw);

    public (float yaw, float pitch, float roll) ToEuler()
    {
        float pitch = MathF.Asin(Math.Clamp(H, -1f, 1f));
        float yaw, roll;
        if (MathF.Abs(H) < 0.9999f) { yaw = MathF.Atan2(-G, I); roll = MathF.Atan2(-B, E); }
        else { yaw = 0; roll = MathF.Atan2(D, A); }
        const float k = 180f / MathF.PI;
        return (Round(yaw * k), Round(pitch * k), Round(roll * k));
    }
    static float Round(float d) => MathF.Round(d * 100f) / 100f;

    /// <summary>Cleans up accumulated floating-point error.</summary>
    public M3 Orthonormal()
    {
        var x = Vector3.Normalize(new Vector3(A, D, G));
        var y = new Vector3(B, E, H);
        y = Vector3.Normalize(y - x * Vector3.Dot(x, y));
        var z = Vector3.Cross(x, y);
        return new(x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z);
    }
}

/// <summary>Draws 3D objects (cube, sphere…) lit and shaded onto a transparent bitmap.
/// Its own small software rasterizer: triangle mesh + z-buffer + per-pixel lighting, edges are smoothed with supersampling.</summary>
public static unsafe partial class Obj3DRender
{
    public static readonly string[] Kinds = { "cube", "sphere", "hemisphere", "cone", "pyramid", "cylinder", "capsule", "torus" };

    public static string Name(string kind) => kind switch
    {
        "cube" => Loc.T("obj3d.cube"), "sphere" => Loc.T("obj3d.sphere"), "hemisphere" => Loc.T("obj3d.hemisphere"), "cone" => Loc.T("obj3d.cone"), "pyramid" => Loc.T("obj3d.pyramid"),
        "cylinder" => Loc.T("obj3d.cylinder"), "capsule" => Loc.T("obj3d.capsule"), "torus" => Loc.T("obj3d.torus"), _ => kind
    };

    // ======================= meshes =======================

    /// <summary>Src: the points before widening (the paint texture is laid out on them); Map: Src × Map = P.</summary>
    internal sealed class Mesh { public Vector3[] P, N, Src; public int[] I; public Vector3 Map = Vector3.One; }

    sealed class MB
    {
        public readonly List<Vector3> P = new(), N = new();
        public readonly List<int> I = new();
        public int V(Vector3 p, Vector3 n) { P.Add(p); N.Add(Vector3.Normalize(n)); return P.Count - 1; }
        public void Tri(int a, int b, int c) { I.Add(a); I.Add(b); I.Add(c); }
        public void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }

        /// <summary>Revolves the (r, y, nr, ny) profile around the y axis. Normals blend smoothly along the profile.</summary>
        public void Revolve(List<Vector4> prof, int seg)
        {
            int s0 = P.Count, m = prof.Count;
            for (int i = 0; i < m; i++)
                for (int j = 0; j < seg; j++)
                {
                    float a = MathF.PI * 2 * j / seg, cs = MathF.Cos(a), sn = MathF.Sin(a);
                    var q = prof[i];
                    V(new Vector3(q.X * cs, q.Y, q.X * sn), new Vector3(q.Z * cs, q.W, q.Z * sn));
                }
            for (int i = 0; i + 1 < m; i++)
                for (int j = 0; j < seg; j++)
                {
                    int j2 = (j + 1) % seg;
                    Quad(s0 + i * seg + j, s0 + (i + 1) * seg + j, s0 + (i + 1) * seg + j2, s0 + i * seg + j2);
                }
        }

        /// <summary>Builds a convex polyhedron rounded with radius b (Minkowski sum: flat faces,
        /// cylinder strips on the edges, sphere patches at the corners). Edge and corner normals use the same parameters, so there are no cracks.</summary>
        public void Rounded(Vector3[] pts, int[][] faces, float b, int K)
        {
            var c = Vector3.Zero; foreach (var p in pts) c += p; c /= pts.Length;
            var fn = new Vector3[faces.Length];
            for (int f = 0; f < faces.Length; f++)
            {
                var F = faces[f];
                var n = Vector3.Normalize(Vector3.Cross(pts[F[1]] - pts[F[0]], pts[F[2]] - pts[F[0]]));
                if (Vector3.Dot(n, pts[F[0]] - c) < 0) n = -n;
                fn[f] = n;
                int s0 = P.Count;
                foreach (var i in F) V(pts[i] + n * b, n);
                for (int i = 1; i + 1 < F.Length; i++) Tri(s0, s0 + i, s0 + i + 1);
            }
            static Vector3 Mix(Vector3 a, Vector3 b, float t) => Vector3.Normalize(Vector3.Lerp(a, b, t));
            // edges: (u, v) → two faces
            var edges = new Dictionary<(int, int), List<int>>();
            for (int f = 0; f < faces.Length; f++)
                for (int i = 0; i < faces[f].Length; i++)
                {
                    int u = faces[f][i], v = faces[f][(i + 1) % faces[f].Length];
                    var key = u < v ? (u, v) : (v, u);
                    if (!edges.TryGetValue(key, out var lst)) edges[key] = lst = new List<int>();
                    lst.Add(f);
                }
            foreach (var (key, fl) in edges)
            {
                if (fl.Count != 2) continue;
                var (u, v) = key; var n1 = fn[fl[0]]; var n2 = fn[fl[1]];
                int s0 = P.Count;
                for (int k = 0; k <= K; k++) { var n = Mix(n1, n2, k / (float)K); V(pts[u] + n * b, n); V(pts[v] + n * b, n); }
                for (int k = 0; k < K; k++) Quad(s0 + 2 * k, s0 + 2 * k + 1, s0 + 2 * k + 3, s0 + 2 * k + 2);
            }
            // corners: a spherical triangle (center, face1, face2) for each edge
            for (int u = 0; u < pts.Length; u++)
            {
                var cn = Vector3.Zero;
                for (int f = 0; f < faces.Length; f++) if (faces[f].Contains(u)) cn += fn[f];
                cn = Vector3.Normalize(cn);
                foreach (var (key, fl) in edges)
                {
                    if (fl.Count != 2 || (key.Item1 != u && key.Item2 != u)) continue;
                    var na = fn[fl[0]]; var nb = fn[fl[1]];
                    var id = new int[K + 1, K + 1];
                    for (int i = 0; i <= K; i++)          // i: distance step from the center
                        for (int j = 0; j <= i; j++)
                        {
                            Vector3 n;
                            if (i == 0) n = cn;
                            else { var e = Mix(na, nb, j / (float)i); n = Mix(cn, e, i / (float)K); }
                            // the edge row (i == K) must match the edge strip's normals exactly
                            if (i == K) n = Mix(na, nb, j / (float)K);
                            id[i, j] = V(pts[u] + n * b, n);
                        }
                    for (int i = 0; i < K; i++)
                        for (int j = 0; j <= i; j++)
                        {
                            Tri(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                            if (j < i) Tri(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                        }
                }
            }
        }

        /// <summary>Centers the bounding box and scales so the farthest point is at distance 1.</summary>
        public Mesh Build()
        {
            var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
            foreach (var p in P) { mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
            var c = (mn + mx) / 2; float r = 0;
            foreach (var p in P) r = MathF.Max(r, (p - c).Length());
            var q = P.Select(p => (p - c) / r).ToArray(); return new Mesh { P = q, Src = q, N = N.ToArray(), I = I.ToArray() };
        }
    }

    static Vector4 Pr(float r, float y, float nr, float ny) { var n = Vector2.Normalize(new Vector2(nr, ny)); return new Vector4(r, y, n.X, n.Y); }

    /// <summary>Arc centered at (cx,cy) with radius rad: a0→a1 degrees, k steps.</summary>
    static void Arc(List<Vector4> l, float cx, float cy, float rad, float a0, float a1, int k, bool skipFirst = false)
    {
        for (int i = skipFirst ? 1 : 0; i <= k; i++)
        {
            float a = (a0 + (a1 - a0) * i / k) * MathF.PI / 180f;
            l.Add(Pr(cx + rad * MathF.Cos(a), cy + rad * MathF.Sin(a), MathF.Cos(a), MathF.Sin(a)));
        }
    }

    const int Seg = 96;

    static Mesh Make(string kind)
    {
        var m = new MB();
        switch (kind)
        {
            case "sphere":
            {
                var l = new List<Vector4>(); Arc(l, 0, 0, 1, -90, 90, 48); m.Revolve(l, Seg); break;
            }
            case "hemisphere":
            {
                const float b = 0.035f;
                var l = new List<Vector4> { Pr(0, 0, 0, -1), Pr(1 - b, 0, 0, -1) };
                Arc(l, 1 - b, b, b, -90, 0, 5, true);
                Arc(l, 0, b, 1, 0, 90, 28, true);
                m.Revolve(l, Seg); break;
            }
            case "cone":
            {
                // side surface + base; the base edge is slightly rounded like the other objects
                const float h = 1.9f, b = 0.06f;
                float L = MathF.Sqrt(h * h + 1);
                float rc = (h - b * L - b) / h;            // center (r) of the rounding arc, y = b
                float aS = MathF.Atan2(1, h) * 180f / MathF.PI; // angle of the side surface normal
                var l = new List<Vector4> { Pr(0, 0, 0, -1), Pr(rc, 0, 0, -1) };
                Arc(l, rc, b, b, -90, aS, 8, true);
                var e = l[^1];
                for (int i = 1; i <= 8; i++) { float t = i / 8f; l.Add(new Vector4(e.X * (1 - t), e.Y + (h - e.Y) * t, e.Z, e.W)); }
                m.Revolve(l, Seg); break;
            }
            case "cylinder":
            {
                const float b = 0.07f, h = 1f;
                var l = new List<Vector4> { Pr(0, -h, 0, -1), Pr(1 - b, -h, 0, -1) };
                Arc(l, 1 - b, -h + b, b, -90, 0, 6, true);
                Arc(l, 1 - b, h - b, b, 0, 90, 6);
                l.Add(Pr(0, h, 0, 1));
                m.Revolve(l, Seg); break;
            }
            case "capsule":
            {
                const float h = 0.75f;
                var l = new List<Vector4>();
                Arc(l, 0, -h, 1, -90, 0, 24);
                Arc(l, 0, h, 1, 0, 90, 24);
                m.Revolve(l, Seg); break;
            }
            case "torus":
            {
                const float R = 1f, r = 0.42f;
                var l = new List<Vector4>(); Arc(l, R, 0, r, -180, 180, 48); m.Revolve(l, Seg); break;
            }
            case "pyramid":
            {
                const float hb = 0.78f, top = 0.82f;
                var pts = new[] { new Vector3(-1, -hb, -1), new Vector3(1, -hb, -1), new Vector3(1, -hb, 1), new Vector3(-1, -hb, 1), new Vector3(0, top, 0) };
                var faces = new[] { new[] { 0, 1, 4 }, new[] { 1, 2, 4 }, new[] { 2, 3, 4 }, new[] { 3, 0, 4 }, new[] { 3, 2, 1, 0 } };
                m.Rounded(pts, faces, 0.06f, 7);
                break;
            }
            default: // cube: slightly rounded corners (flat faces)
            {
                const float b = 0.075f; const int E = 6;
                var ts = new List<float>();
                for (int k = E; k >= 0; k--) ts.Add(-(1 - b) - b * MathF.Tan(MathF.PI / 4 * k / E));
                for (int k = 0; k <= E; k++) ts.Add((1 - b) + b * MathF.Tan(MathF.PI / 4 * k / E));
                var faces = new (Vector3 n, Vector3 u, Vector3 v)[]
                {
                    (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
                    (Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
                    (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
                };
                int n = ts.Count;
                foreach (var f in faces)
                {
                    int s0 = m.P.Count;
                    for (int i = 0; i < n; i++)
                        for (int j = 0; j < n; j++)
                        {
                            var q = f.n + f.u * ts[i] + f.v * ts[j];
                            var core = Vector3.Clamp(q, new Vector3(-(1 - b)), new Vector3(1 - b));
                            var d = Vector3.Normalize(q - core);
                            m.V(core + d * b, d);
                        }
                    for (int i = 0; i + 1 < n; i++)
                        for (int j = 0; j + 1 < n; j++)
                            m.Quad(s0 + i * n + j, s0 + (i + 1) * n + j, s0 + (i + 1) * n + j + 1, s0 + i * n + j + 1);
                }
                break;
            }
        }
        return m.Build();
    }

    static readonly Dictionary<string, Mesh> meshes = new();
    internal static Mesh Get(string kind)
    {
        lock (meshes)
        {
            if (!meshes.TryGetValue(kind, out var m)) meshes[kind] = m = Make(Kinds.Contains(kind) ? kind : "cube");
            return m;
        }
    }

    static readonly Dictionary<(string, Vector3), Mesh> widened = new();
    /// <summary>The mesh of a widened object, scaled so that its bounding sphere has radius 1 again.</summary>
    internal static Mesh Get(string kind, Vector3 st)
    {
        var m = Get(kind); if (st == Vector3.One) return m;
        lock (widened)
        {
            if (widened.TryGetValue((kind, st), out var w)) return w;
            if (widened.Count > 40) widened.Clear(); // every step of a drag has its own
            var map = st / Span(kind, st); var ni = Vector3.One / map;
            w = new Mesh { Src = m.P, I = m.I, Map = map, P = new Vector3[m.P.Length], N = new Vector3[m.N.Length] };
            for (int i = 0; i < m.P.Length; i++) { w.P[i] = m.P[i] * map; w.N[i] = Vector3.Normalize(m.N[i] * ni); }
            return widened[(kind, st)] = w;
        }
    }
    /// <summary>Radius of the bounding sphere after widening (1 for an object as it was made).</summary>
    public static float Span(string kind, Vector3 st) { if (st == Vector3.One) return 1; float r = 0; foreach (var p in Get(kind).P) r = MathF.Max(r, (p * st).LengthSquared()); return MathF.Sqrt(r); }

    // ======================= lighting =======================
    // View space: object center at the origin, inside the unit sphere; camera on +z at distance Dist.
    // The key light is a nearby point light at the top-left front: flat faces get a slight gradient too (no dead flat color),
    // and a glossy cube/pyramid shows a broad highlight. The fill light comes from the right, weak and cool.

    /// <summary>Camera distance (object = unit sphere). 3.3 gives a ~35° field of view: visible perspective (near edges larger,
    /// parallel edges converge) without distortion. Versions before 0.0.3 used 6 (~19°, nearly orthographic: objects looked flat).</summary>
    public const float Dist = 3.3f;
    /// <summary>Camera distance of pre-0.0.3 files: their stored stroke dabs (paint format 1) are in that view's screen space.</summary>
    public const float LegacyDist = 6f;
    static readonly Vector3 Cam = new(0, 0, Dist);
    /// <summary>ndc half-extent of the unit sphere seen from distance d.</summary>
    static float NdcR(float d) => 1f / MathF.Sqrt(d * d - 1);
    static readonly float KeyD0 = new Vector3(-3.2f, 5.4f, 4.4f).Length();

    /// <summary>Light direction (unit circle in the front view: x right, y up) → position of the key light.</summary>
    public static Vector3 LightPos(float lx, float ly)
    {
        float r2 = lx * lx + ly * ly;
        if (r2 > 0.97f) { float k = MathF.Sqrt(0.97f / r2); lx *= k; ly *= k; r2 = 0.97f; }
        return Vector3.Normalize(new Vector3(lx, ly, MathF.Sqrt(1 - r2))) * KeyD0;
    }
    static readonly Vector3 FillDir = Vector3.Normalize(new Vector3(0.75f, -0.15f, 0.65f));
    static readonly Vector3 KeyCol = new(1.00f, 0.97f, 0.93f);
    static readonly Vector3 FillCol = new(0.82f, 0.89f, 1.00f);
    static readonly Vector3 Sky = new(0.24f, 0.25f, 0.275f), Ground = new(0.12f, 0.115f, 0.11f);
    static readonly Vector3 EnvSky = new(0.95f, 0.97f, 1.0f), EnvGround = new(0.30f, 0.29f, 0.29f);
    const float KeyI = 1.08f, FillI = 0.10f;

    internal static readonly float[] ToSrgb = BuildLut();
    static float[] BuildLut()
    {
        var t = new float[4097];
        for (int i = 0; i <= 4096; i++)
        {
            float x = i / 4096f;
            t[i] = 255f * (x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f);
        }
        return t;
    }
    internal static float Lin(byte c) { float x = c / 255f; return x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f); }
    internal static float Luma(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    /// <summary>Brings bright values toward 1 with a soft ceiling (instead of hard clipping).</summary>
    internal static float Soft(float x) => x <= 0.8f ? x : 0.8f + 0.2f * (1 - MathF.Exp(-(x - 0.8f) / 0.2f));
    internal static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }

    /// <summary>Color-dependent constants: a color that keeps saturation in shadow (same luminance, more saturated).</summary>
    internal readonly struct Mat
    {
        public readonly Vector3 Base, Sat; public readonly bool Gloss;
        public Mat(Vector3 c, bool gloss)
        {
            Base = c; Gloss = gloss;
            var p = new Vector3(MathF.Pow(c.X, 1.35f), MathF.Pow(c.Y, 1.35f), MathF.Pow(c.Z, 1.35f));
            float lp = Luma(p), lc = Luma(c);
            Sat = lp > 1e-5f ? p * (lc / lp) : c;
        }
    }

    static Vector3 Shade(Vector3 n, Vector3 P, in Mat m, Vector3 KeyPos)
    {
        var v = Vector3.Normalize(Cam - P);
        float nv = Vector3.Dot(n, v);
        if (nv < 0) { n = Vector3.Normalize(n - v * (nv * 1.02f)); nv = 0; }
        float hemi = 0.5f + 0.5f * n.Y;

        var toL = KeyPos - P; float dl = toL.Length(); var l = toL / dl;
        float att = KeyD0 / dl;                       // nearby light: the side closer to the light is slightly brighter
        float kd0 = MathF.Max(0, (Vector3.Dot(n, l) + 0.04f) / 1.04f);
        float kd = kd0 * MathF.Sqrt(kd0) * att;      // slightly steeper than Lambert: faces turned away from the light separate more
        float fd = MathF.Max(0, (Vector3.Dot(n, FillDir) + 0.15f) / 1.15f);
        // ambient light is slightly stronger at the top: a slight vertical gradient on flat faces in shadow too
        var amb = Vector3.Lerp(Ground, Sky, hemi) * (0.86f + 0.16f * Math.Clamp(P.Y * 0.5f + 0.5f, 0f, 1f));
        // warm bounce light off the ground in the object's own color: keeps the bottom faces from looking muddy
        var light = amb + KeyCol * (kd * KeyI) + FillCol * (fd * FillI);
        float lum = Luma(light);
        // saturation in shadow: keeps dark areas from shifting to gray/olive
        float st = Smooth(0.75f, 0.12f, lum) * 0.85f;
        var bc = Vector3.Lerp(m.Base, m.Sat, st);
        var col = bc * light + m.Base * m.Base * (0.16f * (1 - hemi)) + m.Base * (0.035f * (1 - hemi));

        var h = Vector3.Normalize(l + v);
        float nh = MathF.Max(0, Vector3.Dot(n, h));
        float edge = 1 - nv;
        if (m.Gloss)
        {
            float e2 = edge * edge;
            float fr = 0.04f + 0.96f * e2 * e2 * edge;
            var r = n * (2 * nv) - v;
            // reflected environment: light above, mid gray below; brighter on the key light side (so the faces stand apart)
            var env = Vector3.Lerp(EnvGround, EnvSky, Smooth(-0.35f, 0.55f, r.Y)) * (0.62f + 0.5f * Smooth(-0.5f, 0.9f, Vector3.Dot(r, l)));
            col = col * (1 - fr * 0.55f) + env * (fr * 0.55f);
            float s = MathF.Pow(nh, 200f) * 1.5f + MathF.Pow(nh, 36f) * 0.20f + MathF.Pow(nh, 9f) * 0.07f;
            var hf = Vector3.Normalize(FillDir + v);
            s *= att;
            s += MathF.Pow(MathF.Max(0, Vector3.Dot(n, hf)), 30f) * 0.07f;
            col += KeyCol * s;
        }
        else
        {
            col += KeyCol * (MathF.Pow(nh, 10f) * 0.06f * att + kd * kd * kd * 0.045f); // very bright faces get a bit lighter
            col += Sky * (edge * edge * edge * 0.16f * hemi);
        }
        return col;
    }

    // ======================= surface paint =======================
    // Paint is stored in a texture in object space (like Paint 3D): for star-shaped objects (cube, sphere, cone…) a cube map
    // looked up by direction from the center, for the torus a (major angle, minor angle) map. While a brush stroke is being painted
    // it is circles on the screen of the current view (Dab3D); when the stroke ends it is baked into the texture: each texel's surface
    // point is projected into that view and painted if it is inside a dab and visible from that view (depth map). The texture is made
    // of 32×32 tiles; unchanged tiles are shared between versions (undo stays cheap). Drawing cost doesn't depend on the number of strokes.

    /// <summary>Texture layout: cube map (6 faces) or torus map (1 face, wraps in both directions).</summary>
    internal sealed class Atlas
    {
        public readonly bool Torus; public readonly int Faces, FW, FH, TX, TPF; public readonly float Rn;
        Atlas(bool torus, int faces, int fw, int fh, float rn)
        {
            Torus = torus; Faces = faces; FW = fw; FH = fh; Rn = rn;
            TX = fw / PaintTex.T; TPF = TX * (fh / PaintTex.T);
        }
        public int Tiles => Faces * TPF;
        public static readonly Atlas Cube = new(false, 6, 1024, 1024, 0);
        static Atlas torus;
        public static Atlas For(string kind)
        {
            if (kind != "torus") return Cube;
            if (torus != null) return torus;
            var m = Get("torus");
            float lo = float.MaxValue, hi = 0;
            foreach (var p in m.P) { float r = MathF.Sqrt(p.X * p.X + p.Z * p.Z); lo = MathF.Min(lo, r); hi = MathF.Max(hi, r); }
            return torus = new Atlas(true, 1, 3072, 1024, (lo + hi) / 2);
        }

        public static float Comp(Vector3 p, int f) => f switch { 0 => p.X, 1 => -p.X, 2 => p.Y, 3 => -p.Y, 4 => p.Z, _ => -p.Z };
        public static Vector3 Dir(int f, float s, float t) => f switch
        {
            0 => new(1, t, s), 1 => new(-1, t, s), 2 => new(s, 1, t), 3 => new(s, -1, t), 4 => new(s, t, 1), _ => new(s, t, -1)
        };
        /// <summary>(s, t) ∈ [-1, 1] on cube face f; c = Comp(p, f) must be &gt; 0.</summary>
        public static (float s, float t) ST(Vector3 p, int f, float c) => f < 2 ? (p.Z / c, p.Y / c) : f < 4 ? (p.X / c, p.Z / c) : (p.X / c, p.Y / c);

        /// <summary>Texture position of a surface point in object space (in pixels, pixel center at +0.5).</summary>
        public void Map(Vector3 p, out int face, out float fu, out float fv)
        {
            if (Torus)
            {
                face = 0;
                float r = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
                fu = (MathF.Atan2(p.Z, p.X) * (0.5f / MathF.PI) + 0.5f) * FW;
                fv = (MathF.Atan2(p.Y, r - Rn) * (0.5f / MathF.PI) + 0.5f) * FH;
                return;
            }
            float ax = MathF.Abs(p.X), ay = MathF.Abs(p.Y), az = MathF.Abs(p.Z), s, t;
            if (ax >= ay && ax >= az) { face = p.X >= 0 ? 0 : 1; s = p.Z / ax; t = p.Y / ax; }
            else if (ay >= az) { face = p.Y >= 0 ? 2 : 3; s = p.X / ay; t = p.Z / ay; }
            else { face = p.Z >= 0 ? 4 : 5; s = p.X / az; t = p.Y / az; }
            fu = (s + 1) * 0.5f * FW; fv = (t + 1) * 0.5f * FH;
        }
    }

    internal static readonly float[] Lin8 = Enumerable.Range(0, 256).Select(i => Lin((byte)i)).ToArray();
    static byte Enc(float lin) => (byte)(ToSrgb[(int)(Math.Clamp(lin, 0f, 1f) * 4096)] + 0.5f);

    /// <summary>Bilinear sample from the texture: premultiplied linear paint color and coverage.</summary>
    internal static void SampleTex(PaintTex tex, Atlas at, Vector3 p, out Vector3 prem, out float a)
    {
        prem = Vector3.Zero; a = 0;
        at.Map(p, out int face, out float fu, out float fv);
        float x = fu - 0.5f, y = fv - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        var tiles = tex.Tiles; int fb = face * at.TPF;
        for (int k = 0; k < 4; k++)
        {
            int ix = x0 + (k & 1), iy = y0 + (k >> 1);
            float w = ((k & 1) != 0 ? fx : 1 - fx) * ((k >> 1) != 0 ? fy : 1 - fy);
            if (w <= 0) continue;
            if (at.Torus) { ix = (ix % at.FW + at.FW) % at.FW; iy = (iy % at.FH + at.FH) % at.FH; }
            else { ix = Math.Clamp(ix, 0, at.FW - 1); iy = Math.Clamp(iy, 0, at.FH - 1); }
            var tl = tiles[fb + (iy >> 5) * at.TX + (ix >> 5)];
            if (tl == null) continue;
            int o = (((iy & 31) << 5) + (ix & 31)) << 2;
            byte A = tl[o + 3];
            if (A == 0) continue;
            float al = A * (1f / 255f) * w;
            prem += new Vector3(Lin8[tl[o]], Lin8[tl[o + 1]], Lin8[tl[o + 2]]) * al;
            a += al;
        }
    }

    /// <summary>The object's depth map from a view (view z, larger = closer to the camera).</summary>
    sealed class DepthMap
    {
        /// <summary>ndc half-extent covered by the map for camera distance d (a bit more than the image).</summary>
        public static float RangeFor(float d) => 1.18f * NdcR(d);
        public int N; public float Scale;           // ndc → pixel
        public float Dist;                          // camera distance of this view
        public float[] Z;

        public static DepthMap Build(Mesh mesh, M3 R, int N, float dist)
        {
            var dm = new DepthMap { N = N, Scale = N / (2 * RangeFor(dist)), Z = new float[N * N], Dist = dist };
            float Scale = dm.Scale;
            int nv = mesh.P.Length;
            var sx = new float[nv]; var sy = new float[nv]; var sz = new float[nv];
            for (int i = 0; i < nv; i++)
            {
                var p = R.Apply(mesh.P[i]);
                float w = 1f / (dist - p.Z);
                sx[i] = N / 2f + p.X * w * Scale; sy[i] = N / 2f - p.Y * w * Scale; sz[i] = p.Z;
            }
            var Z = dm.Z; var idx = mesh.I; int nt = idx.Length / 3;
            int nb = Math.Min(N, Environment.ProcessorCount * 2), bh = (N + nb - 1) / nb;
            Parallel.For(0, nb, bi =>
            {
                int y0 = bi * bh, y1 = Math.Min(N, y0 + bh);
                if (y0 >= y1) return;
                Array.Fill(Z, float.MinValue, y0 * N, (y1 - y0) * N);
                for (int t = 0; t < nt; t++)
                {
                    int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
                    float ay = sy[ia], by = sy[ib], cy = sy[ic];
                    int py0 = Math.Max(y0, (int)MathF.Ceiling(MathF.Min(ay, MathF.Min(by, cy)) - 0.5f)), py1 = Math.Min(y1 - 1, (int)MathF.Floor(MathF.Max(ay, MathF.Max(by, cy)) - 0.5f));
                    if (py0 > py1) continue;
                    float ax = sx[ia], bx = sx[ib], cx = sx[ic];
                    float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                    if (MathF.Abs(area) < 1e-9f) continue;
                    float inv = 1f / area;
                    int px0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(ax, MathF.Min(bx, cx)) - 0.5f)), px1 = Math.Min(N - 1, (int)MathF.Floor(MathF.Max(ax, MathF.Max(bx, cx)) - 0.5f));
                    if (px0 > px1) continue;
                    float za = sz[ia], zb = sz[ib], zc = sz[ic];
                    for (int py = py0; py <= py1; py++)
                    {
                        float fy = py + 0.5f;
                        for (int px = px0; px <= px1; px++)
                        {
                            float fx = px + 0.5f;
                            float w0 = ((bx - fx) * (cy - fy) - (by - fy) * (cx - fx)) * inv;
                            float w1 = ((cx - fx) * (ay - fy) - (cy - fy) * (ax - fx)) * inv;
                            float w2 = 1 - w0 - w1;
                            if (w0 < -1e-5f || w1 < -1e-5f || w2 < -1e-5f) continue;
                            float z = w0 * za + w1 * zb + w2 * zc;
                            int o = py * N + px;
                            if (z > Z[o]) Z[o] = z;
                        }
                    }
                }
            });
            return dm;
        }

        float At(float nx, float ny)
        {
            int x = (int)MathF.Floor(N / 2f + nx * Scale), y = (int)MathF.Floor(N / 2f - ny * Scale);
            return (uint)x < (uint)N && (uint)y < (uint)N ? Z[y * N + x] : float.MinValue;
        }

        /// <summary>How visible is the point (view z qz) from this view (0..1)? Average of four samples:
        /// a soft transition instead of steps at self-occluding edges.</summary>
        public float Vis(float nx, float ny, float qz, float facing)
        {
            float pix = (Dist - qz) / Scale;
            float f = MathF.Max(facing, 0.03f);
            float eps = 0.008f + pix * 2.5f * MathF.Sqrt(MathF.Max(0, 1 - f * f)) / f;
            float h = 0.5f / Scale, v = 0;
            for (int k = 0; k < 4; k++)
            {
                float zm = At(nx + ((k & 1) != 0 ? h : -h), ny + ((k >> 1) != 0 ? h : -h));
                v += qz >= zm - eps ? 1 : qz >= zm - 2 * eps ? (qz - (zm - 2 * eps)) / eps : 0;
            }
            return v * 0.25f;
        }
    }

    /// <summary>A stroke's dabs in a flat grid on that view's screen (fast coverage queries).</summary>
    sealed class DabGrid
    {
        float Lo, Span;
        float[] cx, cy, rr, r2; float hard;
        int G; float invH; int[] start, items;
        public float MinX = float.MaxValue, MinY = float.MaxValue, MaxX = float.MinValue, MaxY = float.MinValue;

        public static DabGrid Build(Dab3D[] dabs, float hard, float dist)
        {
            int n = dabs.Length;
            if (n == 0) return null;
            float range = DepthMap.RangeFor(dist);
            var g = new DabGrid { cx = new float[n], cy = new float[n], rr = new float[n], r2 = new float[n], hard = Math.Clamp(hard, 0f, 1f), Lo = -range, Span = 2 * range };
            float Lo = g.Lo, Span = g.Span;
            float rmax = 0;
            for (int i = 0; i < n; i++)
            {
                var d = dabs[i]; g.cx[i] = d.X; g.cy[i] = d.Y; g.rr[i] = d.R; g.r2[i] = d.R * d.R; rmax = MathF.Max(rmax, d.R);
                g.MinX = MathF.Min(g.MinX, d.X - d.R); g.MaxX = MathF.Max(g.MaxX, d.X + d.R);
                g.MinY = MathF.Min(g.MinY, d.Y - d.R); g.MaxY = MathF.Max(g.MaxY, d.Y + d.R);
            }
            float h = Math.Clamp(rmax * 1.2f, Span / 256f, Span / 4f);
            int G = Math.Clamp((int)MathF.Ceiling(Span / h), 1, 256);
            g.G = G; g.invH = G / Span;
            var cnt = new int[G * G + 1];
            int Cl(float x) => Math.Clamp((int)((x - Lo) * g.invH), 0, G - 1);
            for (int i = 0; i < n; i++)
            {
                int x0 = Cl(g.cx[i] - g.rr[i]), x1 = Cl(g.cx[i] + g.rr[i]), y0 = Cl(g.cy[i] - g.rr[i]), y1 = Cl(g.cy[i] + g.rr[i]);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) cnt[y * G + x + 1]++;
            }
            for (int c = 1; c < cnt.Length; c++) cnt[c] += cnt[c - 1];
            g.start = (int[])cnt.Clone();
            g.items = new int[cnt[^1]];
            for (int i = 0; i < n; i++)
            {
                int x0 = Cl(g.cx[i] - g.rr[i]), x1 = Cl(g.cx[i] + g.rr[i]), y0 = Cl(g.cy[i] - g.rr[i]), y1 = Cl(g.cy[i] + g.rr[i]);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) g.items[cnt[y * G + x]++] = i;
            }
            return g;
        }

        /// <summary>Is there any dab inside the rectangle (ndc) (coarse, at cell level)?</summary>
        public bool Any(float x0, float y0, float x1, float y1)
        {
            if (x1 < MinX || x0 > MaxX || y1 < MinY || y0 > MaxY) return false;
            int Cl(float x) => Math.Clamp((int)((x - Lo) * invH), 0, G - 1);
            int gx0 = Cl(x0), gx1 = Cl(x1), gy0 = Cl(y0), gy1 = Cl(y1);
            for (int y = gy0; y <= gy1; y++) for (int x = gx0; x <= gx1; x++) if (start[y * G + x + 1] > start[y * G + x]) return true;
            return false;
        }

        /// <summary>Stroke coverage at point (nx, ny) (0..1; overlapping dabs within a stroke don't darken). px: ndc size of one output
        /// pixel (edge antialiasing).</summary>
        public float Cover(float nx, float ny, float px)
        {
            if (nx < MinX || nx > MaxX || ny < MinY || ny > MaxY) return 0;
            int gx = (int)((nx - Lo) * invH), gy = (int)((ny - Lo) * invH);
            if ((uint)gx >= (uint)G || (uint)gy >= (uint)G) return 0;
            int c = gy * G + gx;
            float cov = 0;
            for (int j = start[c], j1 = start[c + 1]; j < j1; j++)
            {
                int i = items[j];
                float ddx = nx - cx[i], ddy = ny - cy[i], d2 = ddx * ddx + ddy * ddy;
                if (d2 >= r2[i]) continue;
                float R = rr[i], d = MathF.Sqrt(d2);
                float soft = MathF.Max(R * (1 - hard) * 0.9f, MathF.Min(px * 1.1f, R * 0.5f));
                float cv = d <= R - soft ? 1 : Smooth(0, 1, (R - d) / soft);
                if (cv > cov) { cov = cv; if (cov >= 1) break; }
            }
            return cov;
        }
    }

    /// <summary>Multiplier from the stroke's selection mask (in image pixels at painting time, size×size A8).</summary>
    static float MaskAt(byte[] mask, int size, float lx, float ly)
    {
        int x = (int)MathF.Floor(lx), y = (int)MathF.Floor(ly);
        return (uint)x < (uint)size && (uint)y < (uint)size ? mask[y * size + x] * (1f / 255f) : 0;
    }

    /// <summary>Mesh for baking into the texture: large triangles are split (so each triangle falls on few cube map faces).</summary>
    static readonly Dictionary<string, Mesh> bakeMeshes = new();
    static Mesh BakeMesh(string kind)
    {
        kind = Kinds.Contains(kind) ? kind : "cube";
        lock (bakeMeshes)
        {
            if (bakeMeshes.TryGetValue(kind, out var bm)) return bm;
            var m = Get(kind);
            if (kind == "torus") return bakeMeshes[kind] = m;
            var P = new List<Vector3>(m.P); var N = new List<Vector3>(m.N); var outI = new List<int>();
            var stack = new Stack<(int, int, int)>();
            for (int t = 0; t < m.I.Length; t += 3) stack.Push((m.I[t], m.I[t + 1], m.I[t + 2]));
            const float maxE2 = 0.14f * 0.14f;
            while (stack.Count > 0)
            {
                var (a, b, c) = stack.Pop();
                float e = MathF.Max(Vector3.DistanceSquared(P[a], P[b]), MathF.Max(Vector3.DistanceSquared(P[b], P[c]), Vector3.DistanceSquared(P[c], P[a])));
                if (e <= maxE2) { outI.Add(a); outI.Add(b); outI.Add(c); continue; }
                int Mid(int u, int v) { P.Add((P[u] + P[v]) / 2); N.Add(Vector3.Normalize(N[u] + N[v])); return P.Count - 1; }
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                stack.Push((a, ab, ca)); stack.Push((ab, b, bc)); stack.Push((ca, bc, c)); stack.Push((ab, bc, ca));
            }
            return bakeMeshes[kind] = new Mesh { P = P.ToArray(), Src = P.ToArray(), N = N.ToArray(), I = outI.ToArray() };
        }
    }

    /// <summary>Duration of the last bake (for measurement).</summary>
    public static double LastBakeMs; public static int LastBakeTris, LastBakeTexels;

    /// <summary>Bakes the stroke into the texture: returns a new texture version (unchanged tiles are shared). size: image size
    /// at painting time (for edge antialiasing and visibility resolution).</summary>
    public static PaintTex Bake(string kind, PaintTex tex, Paint3D s, int size)
    {
        var sw = Stopwatch.StartNew();
        var at = Atlas.For(kind);
        float dist = s.Dist;
        var grid = DabGrid.Build(s.Dabs, s.Hard, dist);
        if (grid == null) return tex;
        size = Math.Clamp(size, 4, 4096);
        var R = M3.Euler(s.Yaw, s.Pitch, s.Roll);
        var dm = DepthMap.Build(Get(kind, s.St), R, Math.Clamp((int)MathF.Ceiling(size * 1.25f), 256, 2048), dist);
        float c0 = Math.Clamp(size, 4, 4096) / 2f, K = ProjK(Math.Clamp(size, 4, 4096), dist);
        float px = 1f / K;
        var mask = s.Mask;
        var mesh = BakeMesh(kind);
        var mP = mesh.P; var mN = mesh.N; var idx = mesh.I;
        var cov = new byte[at.Tiles][]; var map = s.St / Span(kind, s.St); var ni = Vector3.One / map; // widened object: the texture lies on its original shape

        // texel → coverage (from that view)
        float Eval(Vector3 P, Vector3 n)
        {
            var q = R.Apply(P * map);
            float iw = 1f / (dist - q.Z), nx = q.X * iw, ny = q.Y * iw;
            float c = grid.Cover(nx, ny, px);
            if (c <= 0) return 0;
            var nv = R.Apply(Vector3.Normalize(n * ni));
            var toCam = Vector3.Normalize(new Vector3(-q.X, -q.Y, dist - q.Z));
            float facing = Vector3.Dot(nv, toCam);
            if (facing <= -0.02f) return 0;
            c *= dm.Vis(nx, ny, q.Z, facing);
            if (facing < 0.06f) c *= Smooth(-0.01f, 0.06f, facing);
            if (mask != null && c > 0) c *= MaskAt(mask, size, c0 + nx * K, c0 - ny * K);
            return c;
        }
        void Put(int f, int ix, int iy, float c)
        {
            byte v = (byte)Math.Min(255, (int)(c * 255 + 0.5f));
            if (v == 0) return;
            int ti = f * at.TPF + (iy >> 5) * at.TX + (ix >> 5);
            var ct = cov[ti];
            if (ct == null) { Interlocked.CompareExchange(ref cov[ti], new byte[PaintTex.TT], null); ct = cov[ti]; }
            int o = ((iy & 31) << 5) + (ix & 31);
            if (v > ct[o]) ct[o] = v;
        }

        int nt = idx.Length / 3, nTex = 0;
        // cheap culling first (triangles near the dabs in this view and facing the camera), then the work is split evenly
        var candL = new System.Collections.Concurrent.ConcurrentBag<int>();
        Parallel.For(0, (nt + 255) / 256, blk =>
        {
            for (int t = blk * 256, te = Math.Min(nt, t + 256); t < te; t++)
            {
                int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
                var qa = R.Apply(mP[ia] * map); var qb = R.Apply(mP[ib] * map); var qc = R.Apply(mP[ic] * map);
                float ax = qa.X / (dist - qa.Z), ay = qa.Y / (dist - qa.Z), bx = qb.X / (dist - qb.Z), by = qb.Y / (dist - qb.Z), cx = qc.X / (dist - qc.Z), cy = qc.Y / (dist - qc.Z);
                if (!grid.Any(MathF.Min(ax, MathF.Min(bx, cx)) - px, MathF.Min(ay, MathF.Min(by, cy)) - px, MathF.Max(ax, MathF.Max(bx, cx)) + px, MathF.Max(ay, MathF.Max(by, cy)) + px)) continue;
                bool front = false;
                for (int k = 0; k < 3 && !front; k++)
                {
                    int vi = k == 0 ? ia : k == 1 ? ib : ic;
                    var q = R.Apply(mP[vi] * map); var nv = R.Apply(Vector3.Normalize(mN[vi] * ni));
                    if (Vector3.Dot(nv, Vector3.Normalize(new Vector3(-q.X, -q.Y, dist - q.Z))) > -0.1f) front = true;
                }
                if (front) candL.Add(t);
            }
        });
        var cand = candL.ToArray();
        int nTri = cand.Length;
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, cand.Length, Math.Max(1, cand.Length / (Environment.ProcessorCount * 8))), rng =>
        {
            int lTex = 0;
            for (int ci = rng.Item1; ci < rng.Item2; ci++)
            {
                int t = cand[ci];
                int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
                Vector3 A = mP[ia], B = mP[ib], C = mP[ic];
                Vector3 NA = mN[ia], NB = mN[ib], NC = mN[ic];

                Texels(at, A, B, C, NA, NB, NC, (f, x, y, P, n) => { lTex++; float c = Eval(P, n); if (c > 0) Put(f, x, y, c); });
            }
            Interlocked.Add(ref nTex, lTex);
        });

        // composite the coverage onto the tiles (changed tiles are copied)
        var tiles = tex != null && tex.Tiles.Length == at.Tiles ? (byte[][])tex.Tiles.Clone() : new byte[at.Tiles][];
        var col = new Vector3(Lin8[s.Color.Red], Lin8[s.Color.Green], Lin8[s.Color.Blue]);
        float op = Math.Clamp(s.Opacity, 0f, 1f);
        bool erase = s.Erase;
        Parallel.For(0, cov.Length, ti =>
        {
            if (cov[ti] != null) tiles[ti] = MixTile(tiles[ti], cov[ti], col, op, erase);
        });
        LastBakeMs = sw.Elapsed.TotalMilliseconds; LastBakeTris = nTri; LastBakeTexels = nTex;
        return new PaintTex(at.Torus, tiles);
    }

    /// <summary>Lays a color over a texture tile where ct says so (or takes the paint away). Returns a new tile, null if it is empty.</summary>
    static byte[] MixTile(byte[] old, byte[] ct, Vector3 col, float op, bool erase)
    {
        if (erase && old == null) return null;
        var nt2 = old != null ? (byte[])old.Clone() : new byte[PaintTex.TT * 4];
        bool anyA = false;
        for (int i = 0; i < PaintTex.TT; i++)
        {
            int o = i << 2;
            if (ct[i] != 0)
            {
                float a = op * ct[i] * (1f / 255f);
                float A0 = nt2[o + 3] * (1f / 255f);
                if (erase) nt2[o + 3] = (byte)(A0 * (1 - a) * 255 + 0.5f);
                else
                {
                    float oa = a + A0 * (1 - a), k0 = A0 * (1 - a) / oa, k1 = a / oa;
                    nt2[o] = Enc(Lin8[nt2[o]] * k0 + col.X * k1);
                    nt2[o + 1] = Enc(Lin8[nt2[o + 1]] * k0 + col.Y * k1);
                    nt2[o + 2] = Enc(Lin8[nt2[o + 2]] * k0 + col.Z * k1);
                    nt2[o + 3] = (byte)Math.Min(255, (int)(oa * 255 + 0.5f));
                }
            }
            if (nt2[o + 3] != 0) anyA = true;
        }
        return anyA ? nt2 : null;
    }

    /// <summary>Goes through the texture pixels a triangle covers: f(face, x, y, point on the surface, normal there).</summary>
    static void Texels(Atlas at, Vector3 A, Vector3 B, Vector3 C, Vector3 NA, Vector3 NB, Vector3 NC, Action<int, int, int, Vector3, Vector3> f3)
    {
        if (at.Torus)
        {
            at.Map(A, out _, out float ua, out float va); at.Map(B, out _, out float ub, out float vb); at.Map(C, out _, out float uc, out float vc);
            float W = at.FW, H = at.FH;
            if (MathF.Max(ua, MathF.Max(ub, uc)) - MathF.Min(ua, MathF.Min(ub, uc)) > W / 2) { if (ua < W / 2) ua += W; if (ub < W / 2) ub += W; if (uc < W / 2) uc += W; }
            if (MathF.Max(va, MathF.Max(vb, vc)) - MathF.Min(va, MathF.Min(vb, vc)) > H / 2) { if (va < H / 2) va += H; if (vb < H / 2) vb += H; if (vc < H / 2) vc += H; }
            float area = (ub - ua) * (vc - va) - (vb - va) * (uc - ua);
            if (MathF.Abs(area) < 1e-9f) return;
            float inv = 1 / area;
            int x0 = (int)MathF.Ceiling(MathF.Min(ua, MathF.Min(ub, uc)) - 0.5f), x1 = (int)MathF.Floor(MathF.Max(ua, MathF.Max(ub, uc)) - 0.5f);
            int y0 = (int)MathF.Ceiling(MathF.Min(va, MathF.Min(vb, vc)) - 0.5f), y1 = (int)MathF.Floor(MathF.Max(va, MathF.Max(vb, vc)) - 0.5f);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float fx = x + 0.5f, fy = y + 0.5f;
                    float w0 = ((ub - fx) * (vc - fy) - (vb - fy) * (uc - fx)) * inv;
                    float w1 = ((uc - fx) * (va - fy) - (vc - fy) * (ua - fx)) * inv;
                    float w2 = 1 - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f) continue;
                    f3(0, ((x % at.FW) + at.FW) % at.FW, ((y % at.FH) + at.FH) % at.FH, A * w0 + B * w1 + C * w2, Vector3.Normalize(NA * w0 + NB * w1 + NC * w2));
                }
            return;
        }

        // cube map: if all triangle vertices are in this face's half-space, project from the center onto the face plane
        var e0 = B - A; var e1 = C - A; var nT = Vector3.Cross(e0, e1);
        float nA = Vector3.Dot(nT, A);
        float d00 = Vector3.Dot(e0, e0), d01 = Vector3.Dot(e0, e1), d11 = Vector3.Dot(e1, e1), den = d00 * d11 - d01 * d01;
        if (MathF.Abs(den) < 1e-14f) return;
        float iden = 1 / den;
        for (int f = 0; f < 6; f++)
        {
            float ca = Atlas.Comp(A, f), cb = Atlas.Comp(B, f), cc = Atlas.Comp(C, f);
            if (ca <= 0.02f || cb <= 0.02f || cc <= 0.02f) continue;
            var (sa, ta) = Atlas.ST(A, f, ca); var (sb, tb) = Atlas.ST(B, f, cb); var (sc, tc) = Atlas.ST(C, f, cc);
            float smin = MathF.Min(sa, MathF.Min(sb, sc)), smax = MathF.Max(sa, MathF.Max(sb, sc));
            float tmin = MathF.Min(ta, MathF.Min(tb, tc)), tmax = MathF.Max(ta, MathF.Max(tb, tc));
            if (smax < -1 || smin > 1 || tmax < -1 || tmin > 1) continue;
            int x0 = Math.Max(0, (int)MathF.Floor((smin + 1) * 0.5f * at.FW - 0.5f)), x1 = Math.Min(at.FW - 1, (int)MathF.Ceiling((smax + 1) * 0.5f * at.FW - 0.5f));
            int y0 = Math.Max(0, (int)MathF.Floor((tmin + 1) * 0.5f * at.FH - 0.5f)), y1 = Math.Min(at.FH - 1, (int)MathF.Ceiling((tmax + 1) * 0.5f * at.FH - 0.5f));
            for (int y = y0; y <= y1; y++)
            {
                float tt = (y + 0.5f) * 2f / at.FH - 1;
                for (int x = x0; x <= x1; x++)
                {
                    float ss = (x + 0.5f) * 2f / at.FW - 1;
                    var d = Atlas.Dir(f, ss, tt);
                    float dd = Vector3.Dot(nT, d);
                    if (MathF.Abs(dd) < 1e-12f) continue;
                    float k = nA / dd;
                    if (k <= 0) continue;
                    var P = d * k;
                    var v2 = P - A;
                    float d20 = Vector3.Dot(v2, e0), d21 = Vector3.Dot(v2, e1);
                    float wb = (d11 * d20 - d01 * d21) * iden, wc = (d00 * d21 - d01 * d20) * iden, wa = 1 - wb - wc;
                    if (wa < -1e-3f || wb < -1e-3f || wc < -1e-3f) continue;
                    f3(f, x, y, P, Vector3.Normalize(NA * wa + NB * wb + NC * wc));
                }
            }
        }
    }

    /// <summary>From image pixels (size square) to view ndc: ndc = ((x - c0) / K, -(y - c0) / K).</summary>
    public static (float c0, float K) Screen(int size) { size = Math.Clamp(size, 4, 4096); return (size / 2f, ProjK(size)); }

    // ======================= hit testing (picking/painting) =======================

    /// <summary>A point on the surface (object space): P position, N normal, D direction toward the camera, UnitsPerPx: object units
    /// per image pixel at that depth.</summary>
    public readonly record struct Hit3D(Vector3 P, Vector3 N, Vector3 D, float UnitsPerPx);

    static float ProjK(float size) => ProjK(size, Dist);
    static float ProjK(float size, float d) => 0.43f * size * MathF.Sqrt(d * d - 1);

    /// <summary>Where a ray (object space, any length) first meets the object: t along the ray, the point and the normal there.</summary>
    internal static bool RayMesh(string kind, Vector3 st, Vector3 o, Vector3 dir, out float best, out Vector3 hp, out Vector3 n)
    {
        best = float.MaxValue; hp = n = default;
        // bounding sphere
        float aq = dir.LengthSquared(), bq = Vector3.Dot(o, dir), cq = o.LengthSquared() - 1.0004f;
        if (bq * bq - aq * cq < 0) return false;
        var mesh = Get(kind, st);
        var P = mesh.P; var I = mesh.I;
        int bt = -1; float bu = 0, bv = 0;
        for (int t = 0; t < I.Length; t += 3)
        {
            var a = P[I[t]]; var e1 = P[I[t + 1]] - a; var e2 = P[I[t + 2]] - a;
            var pv = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-16f) continue;
            float inv = 1 / det;
            var tv = o - a;
            float u = Vector3.Dot(tv, pv) * inv;
            if (u < -1e-5f || u > 1.00001f) continue;
            var qv = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(dir, qv) * inv;
            if (v < -1e-5f || u + v > 1.00001f) continue;
            float tt = Vector3.Dot(e2, qv) * inv;
            if (tt > 1e-4f && tt < best) { best = tt; bt = t; bu = u; bv = v; }
        }
        if (bt < 0) return false;
        hp = o + dir * best;
        n = Vector3.Normalize(mesh.N[I[bt]] * (1 - bu - bv) + mesh.N[I[bt + 1]] * bu + mesh.N[I[bt + 2]] * bv);
        return true;
    }

    /// <summary>The surface point under point (x, y) of the image (info.Size square); null if it misses.
    /// Uses the same projection as rendering, so it matches what is seen on screen exactly.</summary>
    public static Hit3D? Pick(Obj3DInfo info, float x, float y)
    {
        int size = Math.Clamp(info.Size, 4, 4096);
        float K = ProjK(size), c0 = size / 2f;
        var dv = Vector3.Normalize(new Vector3((x - c0) / K, -(y - c0) / K, -1));
        var R = M3.Euler(info.Yaw, info.Pitch, info.Roll);
        var o = R.ApplyT(Cam); var dir = R.ApplyT(dv);
        if (!RayMesh(info.Kind, info.St, o, dir, out float best, out var hp, out var n)) return null;
        float pz = Dist + dv.Z * best; // z in view space
        return new Hit3D(hp, n, -dir, (Dist - pz) / K);
    }

    // ======================= rasterization =======================

    static readonly object renderLock = new();
    static float[] zbuf, bw0, bw1; static int[] tbuf;
    const int KeepSamples = 1700 * 1700;
    // large intermediate buffers are released a few seconds after the last render (so ~45 MB doesn't stay in memory)
    static readonly System.Threading.Timer freeTimer = new(_ => { lock (renderLock) { zbuf = bw0 = bw1 = null; tbuf = null; } }, null, Timeout.Infinite, Timeout.Infinite);

    /// <summary>Supersampling factor: up to 4 for edges in the final render, lighter during live rotation.</summary>
    public static int Quality(int size, bool live) => live ? Math.Clamp(1300 / Math.Max(1, size), 1, 3) : Math.Clamp(2400 / Math.Max(1, size), 1, 4);

    /// <summary>Initial pose per kind: so the inside/top is visible (the torus hole, the cylinder cap).</summary>
    public static (float yaw, float pitch, float roll) DefaultPose(string kind) => kind switch
    {
        "torus" => (-20, 40, 0),
        "cylinder" => (-30, 26, 0),
        "cone" => (-30, 22, 0),
        "hemisphere" => (-30, 26, 0),
        "pyramid" => (-28, 17, 0),
        "capsule" => (-30, 18, -12),
        "cube" => (-32, 27, 0),
        _ => (-30, 20, 0),
    };

    static void Project(Mesh mesh, M3 R, float S, Vector3[] vp, float[] sx, float[] sy, float[] sz, float[] iw)
    {
        float K = 0.43f * S * MathF.Sqrt(Dist * Dist - 1), c0 = S / 2f;
        for (int i = 0; i < mesh.P.Length; i++)
        {
            var p = R.Apply(mesh.P[i]);
            float w = 1f / (Dist - p.Z);
            vp[i] = p; iw[i] = w;
            sx[i] = c0 + p.X * K * w; sy[i] = c0 - p.Y * K * w; sz[i] = p.Z;
        }
    }

    /// <summary>View-space point (object units, unit bounding sphere) → image position as a fraction of the box side, relative to
    /// the box center (x right, y down). Same perspective as rendering (used by the gizmo).</summary>
    public static (float x, float y) ProjectFrac(Vector3 q)
    {
        float k = 0.43f * MathF.Sqrt(Dist * Dist - 1) / MathF.Max(0.05f, Dist - q.Z);
        return (q.X * k, -q.Y * k);
    }
    /// <summary>A point q on the unit sphere faces the camera when q.Z &gt; FrontZ.</summary>
    public const float FrontZ = 1f / Dist;

    /// <summary>The object's bounding box within the image (0..1 fractions; box = info.Size square).</summary>
    public static SKRect Extent(Obj3DInfo info)
    {
        var mesh = Get(info.Kind, info.St);
        int n = mesh.P.Length;
        var vp = new Vector3[n]; var sx = new float[n]; var sy = new float[n]; var sz = new float[n]; var iw = new float[n];
        Project(mesh, M3.Euler(info.Yaw, info.Pitch, info.Roll), 1f, vp, sx, sy, sz, iw);
        return new SKRect(sx.Min(), sy.Min(), sx.Max(), sy.Max());
    }

    /// <summary>Extent for a shape and pose that change with every mouse move (nothing is kept).</summary>
    public static SKRect Extent(string kind, Vector3 st, M3 R)
    {
        var map = st / Span(kind, st); float K = ProjK(1), x0 = float.MaxValue, y0 = x0, x1 = float.MinValue, y1 = x1;
        foreach (var q in Get(kind).P) { var p = R.Apply(q * map); float w = K / (Dist - p.Z), x = 0.5f + p.X * w, y = 0.5f - p.Y * w; x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x); y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y); }
        return new SKRect(x0, y0, x1, y1);
    }

    /// <summary>The object's own axis (0..2) that points most along a direction given in the view.</summary>
    public static int AxisAlong(M3 R, Vector3 dir) { var a = Vector3.Abs(R.ApplyT(dir)); return a.X >= a.Y && a.X >= a.Z ? 0 : a.Y >= a.Z ? 1 : 2; }
    public static Vector3 Widen(Vector3 st, int axis, float f) => axis == 0 ? st with { X = st.X * f } : axis == 1 ? st with { Y = st.Y * f } : st with { Z = st.Z * f };
    /// <summary>Finds the factor (0.04 .. 25) for which measure reaches the wanted value; measure grows with the factor.</summary>
    public static float Solve(float want, Func<float, float> measure)
    {
        float lo = MathF.Log(0.04f), hi = MathF.Log(25); for (int i = 0; i < 16; i++) { float m = (lo + hi) / 2; if (measure(MathF.Exp(m)) < want) lo = m; else hi = m; } return MathF.Exp((lo + hi) / 2);
    }

    /// <summary>Centered object image of size info.Size × info.Size on a transparent background.</summary>
    public static SKBitmap Render(Obj3DInfo info) => Render(info, 0);

    /// <summary>ss: supersampling factor (0 = best for the size; 1-2 for a fast preview while dragging).</summary>
    public static SKBitmap Render(Obj3DInfo info, int ss) => Render(info, ss, null, null, null);

    /// <summary>live: the stroke being painted, not yet baked into the texture (painted from this pose). into + region: draws only this
    /// region (image pixels) over the given bitmap (during live painting only the area under the new dabs changes).</summary>
    public static SKBitmap Render(Obj3DInfo info, int ss, Paint3D live, SKBitmap into, SKRectI? region)
    {
        int size = Math.Clamp(info.Size, 4, 4096);
        if (ss <= 0) ss = Quality(size, false);
        int S = size * ss;
        var mesh = Get(info.Kind, info.St);
        var R = M3.Euler(info.Yaw, info.Pitch, info.Roll);
        var keyPos = LightPos(info.LX, info.LY);
        var rg = SKRectI.Intersect(region ?? new SKRectI(0, 0, size, size), new SKRectI(0, 0, size, size));
        if (into != null && (into.Width != size || into.Height != size)) into = null;
        if (into == null) rg = new SKRectI(0, 0, size, size);
        var bmp = into ?? Pix.New(size, size);
        if (rg.IsEmpty) return bmp;

        int nv = mesh.P.Length;
        var vp = new Vector3[nv]; var sx = new float[nv]; var sy = new float[nv]; var sz = new float[nv]; var iw = new float[nv]; var vn = new Vector3[nv];
        Project(mesh, R, S, vp, sx, sy, sz, iw);
        for (int i = 0; i < nv; i++) vn[i] = R.Apply(mesh.N[i]);
        var baseC = new Vector3(Lin(info.Color.Red), Lin(info.Color.Green), Lin(info.Color.Blue));
        baseC = Vector3.Max(baseC, new Vector3(0.04f)); // keep the shape readable even for pure black (dark charcoal)
        var mat = new Mat(baseC, info.Gloss);
        var tex = info.Paint; var at = Atlas.For(info.Kind);
        if (tex != null && tex.Tiles.Length != at.Tiles) tex = null;
        var lg = live != null ? DabGrid.Build(live.Dabs, live.Hard, Dist) : null;
        var lcol = live == null ? baseC : live.Erase ? baseC : new Vector3(Lin8[live.Color.Red], Lin8[live.Color.Green], Lin8[live.Color.Blue]);
        float lop = live == null ? 0 : Math.Clamp(live.Opacity, 0f, 1f);
        var lmask = live?.Mask;
        float Kout = ProjK(size), c0o = size / 2f, pxN = 1f / Kout;
        var mP = mesh.Src; var mN = mesh.N; bool gloss = info.Gloss;
        bool paintAny = tex != null || lg != null;

        int Sx0 = rg.Left * ss, Sy0 = rg.Top * ss, Sw = rg.Width * ss, Sh = rg.Height * ss;
        lock (renderLock)
        {
            freeTimer.Change(Timeout.Infinite, Timeout.Infinite);
            int n = Sw * Sh;
            float[] Z, W0, W1; int[] T;
            if (n <= KeepSamples)
            {
                if (zbuf == null || zbuf.Length < n) { zbuf = new float[n]; bw0 = new float[n]; bw1 = new float[n]; tbuf = new int[n]; }
                Z = zbuf; W0 = bw0; W1 = bw1; T = tbuf;
            }
            else { Z = new float[n]; W0 = new float[n]; W1 = new float[n]; T = new int[n]; }
            var idx = mesh.I;
            int nt = idx.Length / 3;

            // each band clears and rasterizes its own rows
            int nb = Math.Min(Sh, Environment.ProcessorCount * 4);
            int bh = (Sh + nb - 1) / nb;
            int SxE = Sx0 + Sw - 1;
            Parallel.For(0, nb, bi =>
            {
                int y0 = Sy0 + bi * bh, y1 = Math.Min(Sy0 + Sh, y0 + bh);
                if (y0 >= y1) return;
                Array.Fill(T, -1, (y0 - Sy0) * Sw, (y1 - y0) * Sw);
                Array.Fill(Z, float.MinValue, (y0 - Sy0) * Sw, (y1 - y0) * Sw);
                for (int t = 0; t < nt; t++)
                {
                    int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
                    float ay = sy[ia], by = sy[ib], cy = sy[ic];
                    float minY = MathF.Min(ay, MathF.Min(by, cy)), maxY = MathF.Max(ay, MathF.Max(by, cy));
                    int py0 = Math.Max(y0, (int)MathF.Ceiling(minY - 0.5f)), py1 = Math.Min(y1 - 1, (int)MathF.Floor(maxY - 0.5f));
                    if (py0 > py1) continue;
                    float ax = sx[ia], bx = sx[ib], cx = sx[ic];
                    float minX = MathF.Min(ax, MathF.Min(bx, cx)), maxX = MathF.Max(ax, MathF.Max(bx, cx));
                    int px0 = Math.Max(Sx0, (int)MathF.Ceiling(minX - 0.5f)), px1 = Math.Min(SxE, (int)MathF.Floor(maxX - 0.5f));
                    if (px0 > px1) continue;
                    float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                    if (MathF.Abs(area) < 1e-9f) continue;
                    float inv = 1f / area;
                    float za = sz[ia], zb = sz[ib], zc = sz[ic];
                    float dw0x = -(cy - by) * inv, dw1x = -(ay - cy) * inv;
                    const float eps = -1e-5f;
                    for (int py = py0; py <= py1; py++)
                    {
                        float fy = py + 0.5f, fx = px0 + 0.5f;
                        float w0 = ((bx - fx) * (cy - fy) - (by - fy) * (cx - fx)) * inv;
                        float w1 = ((cx - fx) * (ay - fy) - (cy - fy) * (ax - fx)) * inv;
                        int row = (py - Sy0) * Sw - Sx0;
                        for (int px = px0; px <= px1; px++, w0 += dw0x, w1 += dw1x)
                        {
                            float w2 = 1 - w0 - w1;
                            if (w0 < eps || w1 < eps || w2 < eps) continue;
                            float z = w0 * za + w1 * zb + w2 * zc;
                            int o = row + px;
                            if (z <= Z[o]) continue;
                            Z[o] = z; T[o] = t; W0[o] = w0; W1[o] = w1;
                        }
                    }
                }
            });

            // shade + downsample (premul BGRA). Weights are perspective-corrected (no lighting break along the diagonal).
            byte* dst = (byte*)bmp.GetPixels(); int rb = bmp.RowBytes;
            float invN = 1f / (ss * ss); int nn2 = ss * ss;
            Parallel.For(rg.Top, rg.Bottom, oy =>
            {
                byte* d = dst + oy * (long)rb + rg.Left * 4;
                for (int ox = rg.Left; ox < rg.Right; ox++, d += 4)
                {
                    float r = 0, g = 0, b = 0; int cnt = 0;
                    for (int jy = 0; jy < ss; jy++)
                    {
                        int py = oy * ss + jy, row = (py - Sy0) * Sw - Sx0;
                        for (int jx = 0; jx < ss; jx++)
                        {
                            int o = row + ox * ss + jx;
                            int t = T[o];
                            if (t < 0) continue;
                            int ia = idx[t * 3], ib = idx[t * 3 + 1], ic = idx[t * 3 + 2];
                            float q0 = W0[o] * iw[ia], q1 = W1[o] * iw[ib], q2 = (1 - W0[o] - W1[o]) * iw[ic];
                            float qs = 1f / (q0 + q1 + q2); q0 *= qs; q1 *= qs; q2 *= qs;
                            var nn = Vector3.Normalize(vn[ia] * q0 + vn[ib] * q1 + vn[ic] * q2);
                            var P = vp[ia] * q0 + vp[ib] * q1 + vp[ic] * q2;
                            Vector3 col;
                            if (paintAny)
                            {
                                var alb = baseC; bool painted = false;
                                if (tex != null)
                                {
                                    var po = mP[ia] * q0 + mP[ib] * q1 + mP[ic] * q2;
                                    SampleTex(tex, at, po, out var prem, out float pa);
                                    if (pa > 0.001f) { alb = prem + baseC * (1 - pa); painted = true; }
                                }
                                if (lg != null)
                                {
                                    float iwp = 1f / (Dist - P.Z), nx = P.X * iwp, ny = P.Y * iwp;
                                    float cv = lg.Cover(nx, ny, pxN);
                                    if (cv > 0)
                                    {
                                        float facing = Vector3.Dot(nn, Vector3.Normalize(new Vector3(-P.X, -P.Y, Dist - P.Z)));
                                        if (facing < 0.06f) cv *= Smooth(-0.01f, 0.06f, facing);
                                        if (lmask != null) cv *= MaskAt(lmask, size, c0o + nx * Kout, c0o - ny * Kout);
                                        float a = lop * cv;
                                        if (a > 0) { alb = alb * (1 - a) + lcol * a; painted = true; }
                                    }
                                }
                                col = painted ? Shade(nn, P, new Mat(Vector3.Max(alb, new Vector3(0.04f)), gloss), keyPos) : Shade(nn, P, mat, keyPos);
                            }
                            else col = Shade(nn, P, mat, keyPos);
                            r += ToSrgb[(int)(Math.Clamp(Soft(col.X), 0f, 1f) * 4096)];
                            g += ToSrgb[(int)(Math.Clamp(Soft(col.Y), 0f, 1f) * 4096)];
                            b += ToSrgb[(int)(Math.Clamp(Soft(col.Z), 0f, 1f) * 4096)];
                            cnt++;
                        }
                    }
                    if (cnt == 0) { *(uint*)d = 0; continue; }
                    int a2 = (cnt * 255 + nn2 / 2) / nn2;
                    d[0] = (byte)Math.Min(a2, (int)(b * invN + 0.5f)); d[1] = (byte)Math.Min(a2, (int)(g * invN + 0.5f)); d[2] = (byte)Math.Min(a2, (int)(r * invN + 0.5f));
                    d[3] = (byte)a2;
                }
            });
            freeTimer.Change(4000, Timeout.Infinite);
        }
        bmp.NotifyPixelsChanged();
        return bmp;
    }

}

/// <summary>Surface paint of a 3D object: a texture of 32×32 tiles in object space (cube map or torus map). Immutable;
/// each stroke builds a new version, unchanged tiles are shared (undo snapshots are cheap). Tile pixel: sRGB color
/// (straight) + coverage.</summary>
public sealed class PaintTex
{
    public const int T = 32, TT = T * T;
    internal readonly byte[][] Tiles;
    public readonly bool Torus;
    internal PaintTex(bool torus, byte[][] tiles) { Torus = torus; Tiles = tiles; }
    public int TileCount { get { int n = 0; foreach (var t in Tiles) if (t != null) n++; return n; } }
}
