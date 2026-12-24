using SkiaSharp;

namespace Painter;

/// <summary>Editable data of a 3D object layer. Kind: cube, sphere, hemisphere, cone, pyramid, cylinder, capsule, torus.
/// Paint: paint applied to the surface (a texture in object space; it rotates with the surface when the object turns). Immutable; each stroke
/// builds a new version (undo works with snapshots).</summary>
/// <summary>LX/LY: light direction (in the front view, inside the unit circle: x right, y up). Default is top-left.</summary>
public sealed record Obj3DInfo(string Kind, SKColor Color, bool Gloss, float Yaw, float Pitch, float Roll, int Size, PaintTex Paint = null, float LX = Obj3DInfo.DefLX, float LY = Obj3DInfo.DefLY)
{
    public const float DefLX = -0.417f, DefLY = 0.704f;
    /// <summary>Depth of the object's center in the 3D scene (document pixels; the canvas is at 0, positive is in front of it).
    /// NaN: never placed in depth (files before 0.0.5): it stands right in front of the canvas.</summary>
    public float Z { get; init; } = float.NaN;
    /// <summary>Widened / flattened: factors along the object's own axes (1, 1, 1: as it was made). Only their ratio counts, the size is in Size.</summary>
    public System.Numerics.Vector3 St { get; init; } = System.Numerics.Vector3.One;
}

/// <summary>One paint stroke on a 3D surface (while painting; baked into the texture when done): dabs of the same color/opacity
/// (overlapping dabs within a stroke don't darken). Erase: eraser (restores the object's own color). Hard: 0 soft .. 1 hard edge.
/// Yaw/Pitch/Roll: the object's pose (view) while painting. Dabs are projected from this view's screen onto the surface.
/// Mask: selection mask (in image pixels at painting time, Size×Size), or null.</summary>
public sealed record Paint3D(SKColor Color, float Opacity, bool Erase, float Hard, float Yaw, float Pitch, float Roll, Dab3D[] Dabs)
{
    public byte[] Mask { get; init; }
    /// <summary>Camera distance of the painting view (strokes stored by pre-0.0.3 files used Obj3DRender.LegacyDist).</summary>
    public float Dist { get; init; } = Obj3DRender.Dist;
    /// <summary>The object's shape while painting (Obj3DInfo.St).</summary>
    public System.Numerics.Vector3 St { get; init; } = System.Numerics.Vector3.One;
}

/// <summary>Dab: center and radius on the screen of the painting view (ndc: x right, y up; x = X / (distance − Z)).</summary>
public readonly record struct Dab3D(float X, float Y, float R);

/// <summary>
/// Vector drawing layer (line, curve, 2D shape). Pts are in document coordinates.
/// Kind: "line" (2 points), "curve" (3+ points, a smooth curve through them), or a shape name
/// ("ellipse","rectangle","rounded_rect","triangle","star","heart","arrow","pentagon","hexagon","diamond","speech_bubble","lightning","crescent","check","cross").
/// For shapes Pts = [corner A, corner B]. Rot: rotation of a shape in degrees around its box center (lines/curves keep 0: their points are rotated).
/// </summary>
public sealed record VecInfo(string Kind, SKPoint[] Pts, SKColor Stroke, SKColor Fill, bool HasStroke, bool HasFill, float Width, float Rot = 0);

/// <summary>Stores 3D and vector data as text in the project file.</summary>
public static class MetaJson
{
    static string C(SKColor c) => c.ToString();
    public static string Save(Obj3DInfo o)
    {
        if (o == null) return null;
        var s = string.Join("|", o.Kind, C(o.Color), o.Gloss ? "1" : "0", F(o.Yaw), F(o.Pitch), F(o.Roll), o.Size.ToString());
        s += "|" + (o.Paint is { TileCount: > 0 } ? SavePaint(o.Paint) : "");
        if (o.LX != Obj3DInfo.DefLX || o.LY != Obj3DInfo.DefLY || !float.IsNaN(o.Z) || o.St != System.Numerics.Vector3.One) s += "|" + F(o.LX) + "|" + F(o.LY);
        if (!float.IsNaN(o.Z) || o.St != System.Numerics.Vector3.One) s += "|" + F(o.Z);
        if (o.St != System.Numerics.Vector3.One) s += "|" + F(o.St.X) + "|" + F(o.St.Y) + "|" + F(o.St.Z);
        return s;
    }

    /// <summary>Paint texture: binary (version 2: non-empty tiles, compressed) → base64.</summary>
    static string SavePaint(PaintTex p)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(2);
        using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
        using (var w = new BinaryWriter(z))
        {
            w.Write(p.Torus); w.Write(p.Tiles.Length); w.Write(p.TileCount);
            for (int i = 0; i < p.Tiles.Length; i++)
                if (p.Tiles[i] is byte[] t) { w.Write(i); w.Write(t); }
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Version 1 (old files: list of strokes) is baked into the texture on load.</summary>
    static PaintTex LoadPaint(string b64, string kind, int size)
    {
        try
        {
            var bytes = Convert.FromBase64String(b64);
            if (bytes.Length == 0) return null;
            if (bytes[0] == 2)
            {
                using var z = new System.IO.Compression.DeflateStream(new MemoryStream(bytes, 1, bytes.Length - 1), System.IO.Compression.CompressionMode.Decompress);
                using var r = new BinaryReader(z);
                bool torus = r.ReadBoolean(); int len = r.ReadInt32(), cnt = r.ReadInt32();
                var tiles = new byte[len][];
                for (int k = 0; k < cnt; k++)
                {
                    int i = r.ReadInt32(); var t = r.ReadBytes(PaintTex.TT * 4);
                    if ((uint)i < (uint)len && t.Length == PaintTex.TT * 4) tiles[i] = t;
                }
                return new PaintTex(torus, tiles);
            }
            if (bytes[0] != 1) return null;
            using var r1 = new BinaryReader(new MemoryStream(bytes, 1, bytes.Length - 1));
            int n = r1.ReadInt32();
            PaintTex tex = null;
            for (int i = 0; i < n; i++)
            {
                var col = new SKColor(r1.ReadUInt32()); float op = r1.ReadSingle(); bool er = r1.ReadBoolean(); float hard = r1.ReadSingle();
                float yaw = r1.ReadSingle(), pitch = r1.ReadSingle(), roll = r1.ReadSingle();
                var dabs = new Dab3D[r1.ReadInt32()];
                for (int j = 0; j < dabs.Length; j++) dabs[j] = new Dab3D(r1.ReadSingle(), r1.ReadSingle(), r1.ReadSingle());
                tex = Obj3DRender.Bake(kind, tex, new Paint3D(col, op, er, hard, yaw, pitch, roll, dabs) { Dist = Obj3DRender.LegacyDist }, size);
            }
            return tex;
        }
        catch { return null; }
    }
    public static string Save(VecInfo v) => v == null ? null : string.Join("|", v.Kind, C(v.Stroke), C(v.Fill), v.HasStroke ? "1" : "0", v.HasFill ? "1" : "0", F(v.Width),
        string.Join(";", v.Pts.Select(p => F(p.X) + "," + F(p.Y)))) + (v.Rot != 0 ? "|" + F(v.Rot) : "");
    static string F(float f) => f.ToString(System.Globalization.CultureInfo.InvariantCulture);
    static float P(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Legacy compatibility: 3D and vector kinds written by the old Turkish-only versions (Ressam) → current kinds.
    /// The Turkish keys are kept on purpose so old files still load.</summary>
    static readonly Dictionary<string, string> LegacyKinds = new()
    {
        // 3D objects
        ["kup"] = "cube", ["kure"] = "sphere", ["yarimkure"] = "hemisphere", ["koni"] = "cone", ["piramit"] = "pyramid",
        ["silindir"] = "cylinder", ["kapsul"] = "capsule", ["simit"] = "torus",
        // vector lines and shapes
        ["cizgi"] = "line", ["egri"] = "curve", ["elips"] = "ellipse", ["dikdortgen"] = "rectangle", ["yuvarlak"] = "rounded_rect",
        ["ucgen"] = "triangle", ["yildiz"] = "star", ["kalp"] = "heart", ["ok"] = "arrow", ["besgen"] = "pentagon", ["altigen"] = "hexagon",
        ["baklava"] = "diamond", ["konusma"] = "speech_bubble", ["simsek"] = "lightning", ["ay"] = "crescent", ["onay"] = "check", ["carpi"] = "cross",
    };

    /// <summary>Current kind name for a stored kind (old Turkish names are mapped).</summary>
    public static string Kind(string k) => k != null && LegacyKinds.TryGetValue(k, out var n) ? n : k;

    public static Obj3DInfo LoadObj(string s)
    {
        try { if (string.IsNullOrEmpty(s)) return null; var a = s.Split('|'); a[0] = Kind(a[0]); return new Obj3DInfo(a[0], SKColor.Parse(a[1]), a[2] == "1", P(a[3]), P(a[4]), P(a[5]), int.Parse(a[6]), a.Length > 7 && a[7].Length > 0 ? LoadPaint(a[7], a[0], int.Parse(a[6])) : null,
            a.Length > 9 ? P(a[8]) : Obj3DInfo.DefLX, a.Length > 9 ? P(a[9]) : Obj3DInfo.DefLY) { Z = a.Length > 10 ? P(a[10]) : float.NaN, St = a.Length > 13 ? new(P(a[11]), P(a[12]), P(a[13])) : System.Numerics.Vector3.One }; }
        catch { return null; }
    }

    public static VecInfo LoadVec(string s)
    {
        try
        {
            if (string.IsNullOrEmpty(s)) return null;
            var a = s.Split('|');
            a[0] = Kind(a[0]);
            var pts = a[6].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(q => { var xy = q.Split(','); return new SKPoint(P(xy[0]), P(xy[1])); }).ToArray();
            return new VecInfo(a[0], pts, SKColor.Parse(a[1]), SKColor.Parse(a[2]), a[3] == "1", a[4] == "1", P(a[5]), a.Length > 7 && a[7].Length > 0 ? P(a[7]) : 0);
        }
        catch { return null; }
    }
}
