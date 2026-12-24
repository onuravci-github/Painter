#if LOCAL_TESTS
using System.Numerics;
using SkiaSharp;

namespace Painter;

/// <summary>Pictures of the 3D scene from several sides, and its speed (test builds only).</summary>
static class SceneSheet
{
    static SKBitmap[] Mips(SKBitmap b) { var l = new List<SKBitmap> { b }; while (Math.Max(l[^1].Width, l[^1].Height) > 8) { var s = l[^1]; var d = Pix.New((s.Width + 1) / 2, (s.Height + 1) / 2); Pix.Downsample(s, 1, d, new SKRectI(0, 0, d.Width, d.Height)); l.Add(d); } return l.ToArray(); }

    public static Doc Picture()
    {
        var d = Doc.Blank(1600, 900, SKColors.White); using var c = new SKCanvas(d.Active.Bmp);
        using (var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(0, 900), new[] { SKColor.Parse("#7FC8F8"), SKColor.Parse("#FDE2C4") }, null, SKShaderTileMode.Clamp) }) c.DrawRect(0, 0, 1600, 900, p);
        void B(BrushKind k, string col, float s, float o, params float[] q) { var st = Stroke.Begin(d, k, SKColor.Parse(col), s, o); for (int i = 0; i < q.Length; i += 2) st.Add(new SKPoint(q[i], q[i + 1]), i * 30); st.End(); }
        B(BrushKind.Airbrush, "#FFF3C4", 260, 1, 1230, 190, 1235, 195); B(BrushKind.Brush, "#6FAF7A", 380, 1, -50, 900, 350, 760, 800, 880, 1250, 740, 1700, 880); B(BrushKind.WetPaint, "#3F8F63", 260, 1, -50, 960, 400, 880, 900, 960, 1400, 880, 1700, 960);
        B(BrushKind.Airbrush, "#FFFFFF", 120, 0.8f, 250, 180, 330, 160, 420, 185); B(BrushKind.Airbrush, "#FFFFFF", 100, 0.8f, 760, 120, 840, 110, 900, 130); return d;
    }

    public static Scene3D Sample(bool dark)
    {
        using var flat = Render.Flatten(Picture()); var s = new Scene3D { W = 1600, H = 900, Dark = dark }; s.Flats.Add(new SceneFlat { Mips = Mips(flat.Copy()) });
        void O(string k, string c, bool g, float x, float z, float size, float yaw, float pitch = 0, float roll = 0, float lift = 0) { var o = new SceneObj { Kind = k, Color = SKColor.Parse(c), Gloss = g, S = size, R = M3.Euler(yaw, pitch, roll) }; o.C = new Vector3(x, s.Floor - o.Reach(Vector3.UnitY).lo + lift, z); s.Objects.Add(o); }
        O("cube", "#F0476A", false, -420, 330, 210, 28); O("sphere", "#FFB020", true, 90, 420, 150, 0); O("cone", "#3A86FF", false, 560, 260, 230, 0); O("torus", "#7A5CFF", true, -60, 760, 190, 0); O("cylinder", "#2EC4B6", true, 420, 640, 150, 0); O("pyramid", "#FFD23F", false, -760, 700, 190, 20); O("sphere", "#FFFFFF", false, -250, 520, 90, 0, 0, 0, 330);
        s.Objects[6].Alpha = 0.55f; return s;
    }

    public static unsafe SKBitmap Shot(Scene3D s, SceneCam c, int w, int h, int ss, int shadow = 1024) { var b = Pix.New(w, h); s.Render((byte*)b.GetPixels(), b.RowBytes, w, h, c, ss, shadow); return b; }

    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir); var s = Sample(false); var tg = new Vector3(0, -60, 150); int i = 0;
        foreach (var (yaw, pitch, dist, dark) in new[] { (-32f, 20f, 3600f, false), (38f, 14f, 3300f, false), (0f, 6f, 3400f, false), (-150f, 22f, 3900f, false), (-20f, 62f, 3900f, true), (-32f, 20f, 3600f, true) })
        {
            s.Dark = dark; s.Changed(); using var b = Shot(s, SceneCam.Orbit(tg, yaw, pitch, dist, 2100, 800, 450), 1600, 900, 3, 3072); Pix.Save(b, Path.Combine(dir, $"scene-{++i}.png"));
        }
    }

    public static string Speed()
    {
        var sb = new System.Text.StringBuilder(); var s = Sample(false); { var t = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 3; i++) { Shot(s, SceneCam.Orbit(new Vector3(0, -60, 150), i, 20, 3600, 1400, 540, 400), 1080, 800, 1, 1024).Dispose(); sb.Append($"picture {i + 1} after the start: {t.Elapsed.TotalMilliseconds:0} ms · "); t.Restart(); } sb.AppendLine(); }
        foreach (var (w, h, ss, sh) in new[] { (1600, 900, 1, 1024), (1100, 620, 1, 1024), (1600, 900, 3, 3072), (2560, 1440, 1, 1024), (2560, 1440, 2, 3072) })
        {
            double sum = 0, max = 0; for (int i = 0; i < 14; i++) { var t = System.Diagnostics.Stopwatch.StartNew(); using var b = Shot(s, SceneCam.Orbit(new Vector3(0, -60, 150), -40 + i * 6, 20, 3600, 1.3f * w, w / 2f, h / 2f), w, h, ss, sh); double ms = t.Elapsed.TotalMilliseconds; if (i > 3) { sum += ms; max = Math.Max(max, ms); } }
            sb.AppendLine($"scene {w}x{h}, {ss * ss} samples: average {sum / 10:0.0} ms, longest {max:0.0} ms");
        }
        { double sum = 0, max = 0; for (int i = 0; i < 14; i++) { s.Objects[0].C += new Vector3(4, 0, 2); s.Changed(); var t = System.Diagnostics.Stopwatch.StartNew(); using var b = Shot(s, SceneCam.Orbit(new Vector3(0, -60, 150), -30, 20, 3600, 2080, 800, 450), 1600, 900, 1, 1024); double ms = t.Elapsed.TotalMilliseconds; if (i > 3) { sum += ms; max = Math.Max(max, ms); } } sb.AppendLine($"moving an object, 1600x900: average {sum / 10:0.0} ms, longest {max:0.0} ms"); }
        return sb.ToString();
    }
}
#endif
