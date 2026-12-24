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
        using var flat = Render.Flatten(Picture()); var s = new Scene3D { W = 1600, H = 900, Dark = dark }; s.Flats.Add(new SceneFlat { Mips = Mips(flat.Copy()), Opaque = true });
        void O(string k, string c, bool g, float x, float z, float size, float yaw, float pitch = 0, float roll = 0, float lift = 0) { var o = new SceneObj { Kind = k, Color = SKColor.Parse(c), Gloss = g, S = size, R = M3.Euler(yaw, pitch, roll) }; o.C = new Vector3(x, -450 - o.Reach(Vector3.UnitY).lo + lift + 40, z); s.Objects.Add(o); }
        O("cube", "#F0476A", false, -420, 330, 210, 28); O("sphere", "#FFB020", true, 90, 420, 150, 0); O("cone", "#3A86FF", false, 560, 260, 230, 0); O("torus", "#7A5CFF", true, -60, 760, 190, 0); O("cylinder", "#2EC4B6", true, 420, 640, 150, 0); O("pyramid", "#FFD23F", false, -760, 700, 190, 20); O("sphere", "#FFFFFF", false, -250, 520, 90, 0, 0, 0, 330);
        s.Objects[6].Alpha = 0.55f; return s;
    }

    public static unsafe SKBitmap Shot(Scene3D s, SceneCam c, int w, int h, int h2 = 0) { var b = Pix.New(w, h); s.Render((byte*)b.GetPixels(), b.RowBytes, w, h, c); return b; }

    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir); var s = Sample(false); var tg = new Vector3(0, -60, 150); int i = 0;
        foreach (var (yaw, pitch, dist, dark) in new[] { (-32f, 20f, 3600f, false), (38f, 14f, 3300f, false), (0f, 6f, 3400f, false), (-150f, 22f, 3900f, false), (-20f, 62f, 3900f, true), (-32f, 20f, 3600f, true) })
        {
            s.Dark = dark; using var b = Shot(s, SceneCam.Orbit(tg, yaw, pitch, dist, 2100, 800, 450), 1600, 900); Pix.Save(b, Path.Combine(dir, $"scene-{++i}.png"));
        }
    }

    /// <summary>Time for one finished picture: turning the camera, moving one object, an object in the flat view at several sizes.</summary>
    public static string Speed()
    {
        var sb = new System.Text.StringBuilder(); var s = Sample(false); double Time(Action<int> f, int n = 24) { double sum = 0; var t = new System.Diagnostics.Stopwatch(); for (int i = 0; i < n + 6; i++) { t.Restart(); f(i); if (i >= 6) sum += t.Elapsed.TotalMilliseconds; } return sum / n; }
        foreach (var (w, h) in new[] { (1100, 800), (1600, 900), (2560, 1440) })
        {
            var b = Pix.New(w, h); unsafe { sb.AppendLine($"3D view {w}x{h}: turning the camera {Time(i => s.Render((byte*)b.GetPixels(), b.RowBytes, w, h, SceneCam.Orbit(new Vector3(0, -60, 150), -40 + i * 3, 20, 3600, 1.3f * w, w / 2f, h / 2f))):0.0} ms, moving one object {Time(i => { s.Objects[0].C += new Vector3(2, 0, 1); s.Render((byte*)b.GetPixels(), b.RowBytes, w, h, SceneCam.Orbit(new Vector3(0, -60, 150), -30, 20, 3600, 1.3f * w, w / 2f, h / 2f)); }):0.0} ms"); } b.Dispose();
        }
        foreach (var k in new[] { "sphere", "cube", "torus" }) foreach (int px in new[] { 200, 500, 1000 }) { var o = new Obj3DInfo(k, SKColors.Tomato, true, 0, 20, 0, 512) { Z = 0 }; float q = px / 512f; sb.AppendLine($"{k} {px} px, turning: {Time(i => ObjDraw.Draw(ObjDraw.Flat(o with { Yaw = i * 4 }, SKMatrix.CreateScale(q, q), 0, 1), new SKRectI(0, 0, px, px), o.Color, true, null, k, Obj3DRender.LightPos(o.LX, o.LY))):0.0} ms"); }
        // heavy: twenty objects in a large window; one very large object
        var many = Sample(false); many.Objects.Clear(); for (int i = 0; i < 20; i++) many.Objects.Add(new SceneObj { L = new Layer(), Kind = Obj3DRender.Kinds[i % Obj3DRender.Kinds.Length], Color = SKColor.FromHsv(i * 18, 70, 90), Gloss = i % 2 == 0, S = 230, R = M3.Euler(i * 20, 20, 0), C = new Vector3(-700 + i % 5 * 350, 300 - i / 5 * 220, 240) });
        { const int w = 2560, h = 1440; var b = Pix.New(w, h); unsafe { sb.AppendLine($"20 objects, 3D view {w}x{h}: turning the camera {Time(i => many.Render((byte*)b.GetPixels(), b.RowBytes, w, h, SceneCam.Orbit(new Vector3(0, -60, 150), -40 + i * 3, 20, 3600, 1.3f * w, w / 2f, h / 2f))):0.0} ms, turning one object {Time(i => { many.Objects[0].R = M3.Euler(i * 4, 20, 0); many.Render((byte*)b.GetPixels(), b.RowBytes, w, h, SceneCam.Orbit(new Vector3(0, -60, 150), -30, 20, 3600, 1.3f * w, w / 2f, h / 2f)); }):0.0} ms"); } b.Dispose(); }
        { var d = Doc.Blank(2560, 1440, SKColors.White); for (int i = 0; i < 20; i++) { var o = new Obj3DInfo(Obj3DRender.Kinds[i % Obj3DRender.Kinds.Length], SKColor.FromHsv(i * 18, 70, 90), i % 2 == 0, 20, 20, 0, 512) { Z = 300 }; d.Layers.Add(new Layer { Obj3D = o, Bmp = Obj3DRender.Render(o), Xf = new SKMatrix(1.2f, 0, i % 5 * 480, 0, 1.2f, i / 5 * 270, 0, 0, 1) }); } var b = Pix.New(2560, 1440); using var c = new SKCanvas(b); var L = d.Layers[^1]; var all = new SKRectI(0, 0, 2560, 1440); sb.AppendLine($"20 objects, flat view 2560x1440: turning one of 614 px, whole picture {Time(i => { L.Obj3D = L.Obj3D with { Yaw = i * 4 }; DocScene.Draw(c, d.Layers.Skip(1), SKMatrix.Identity, view: all); }):0.0} ms"); b.Dispose(); }
        return sb.ToString();
    }
}
#endif
