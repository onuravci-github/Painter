#if LOCAL_TESTS
using System.IO.Compression;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Sample documents for the tests that Windows and the Mac open and draw each other's files the same way. Built by both versions
/// (only in test builds). Everything is made in code; no fonts are drawn, because the two systems draw letters differently.
/// </summary>
static class SampleDocs
{
    public static SKBitmap Picture(int w, int h) => Photo(w, h, 1);
    static SKBitmap Photo(int w, int h, int seed)
    {
        var b = Pix.New(w, h);
        using var c = new SKCanvas(b);
        using (var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(w, h), new[] { SKColor.FromHsv(seed * 70 % 360, 70, 95), SKColor.FromHsv((seed * 70 + 120) % 360, 60, 45) }, null, SKShaderTileMode.Clamp) }) c.DrawRect(0, 0, w, h, p);
        using var q = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 140) };
        for (int i = 0; i < 6; i++) c.DrawCircle(w * (0.15f + i * 0.14f), h * (0.3f + (i * seed) % 5 * 0.1f), h * 0.09f, q);
        return b;
    }

    static void Draw(Doc d, BrushKind k, SKColor color, float size, float opacity, params float[] xy)
    {
        var st = Stroke.Begin(d, k, color, size, opacity); double ms = 0; // the ink pen follows the speed of the hand
        for (int i = 0; i + 1 < xy.Length; i += 2)
        {
            var p = new SKPoint(xy[i], xy[i + 1]);
            if (i == 0) { st.Add(p, 0); continue; }
            var o = new SKPoint(xy[i - 2], xy[i - 1]); int n = (int)Math.Max(1, SKPoint.Distance(o, p) / 6);
            for (int j = 1; j <= n; j++) st.Add(o + new SKPoint((p.X - o.X) * j / n, (p.Y - o.Y) * j / n), ms += 8);
        }
        st.End();
    }

    static Layer Vec(Doc d, VecInfo v) { var b = VecRender.Render(v, out var o); var l = DocOps.AddLayer(d, v.Kind, b, DocOps.T(o.X, o.Y)); l.Vec = v; return l; }
    static Layer Solid(Doc d, Obj3DInfo o, float x, float y) { var l = DocOps.AddLayer(d, o.Kind, Obj3DRender.Render(o), DocOps.T(x, y)); l.Obj3D = o; d.Layers.Remove(l); d.Layers.Add(l); return l; }

    public static readonly (string name, Func<Doc> make)[] All =
    {
        ("brushes", () =>
        {
            var d = Doc.Blank(480, 320, SKColors.White); int i = 0;
            foreach (var k in new[] { BrushKind.Brush, BrushKind.Marker, BrushKind.Ink })
            { float y = 40 + i++ * 52; Draw(d, k, SKColor.FromHsv(i * 60, 80, 80), k == BrushKind.Pencil ? 4 : 24, BrushDefs.DefOpacity(k), 40, y, 160, y + 24, 300, y - 12, 440, y + 10); }
            Draw(d, BrushKind.Eraser, SKColors.Black, 18, 1, 240, 20, 250, 300);
            return d;
        }),
        ("random textures", () =>
        {
            var d = Doc.Blank(480, 340, SKColors.White); int i = 0;
            foreach (var k in new[] { BrushKind.WetPaint, BrushKind.Pencil, BrushKind.Watercolor, BrushKind.Airbrush, BrushKind.Blender })
            { float y = 36 + i++ * 62; Draw(d, k, SKColor.FromHsv(i * 60, 80, 80), k == BrushKind.Pencil ? 5 : 26, BrushDefs.DefOpacity(k), 40, y, 160, y + 24, 300, y - 12, 440, y + 10); }
            return d;
        }),
        ("layers", () =>
        {
            var d = Doc.Blank(400, 300, null); d.Transparent = true;
            var a = DocOps.AddImage(d, Photo(500, 340, 1), "photo"); a.Xf = DocOps.Mul(SKMatrix.CreateRotationDegrees(14, 200, 150), DocOps.Mul(DocOps.T(70, 50), SKMatrix.CreateScale(0.5f, 0.5f)));
            var b = DocOps.AddImage(d, Photo(120, 120, 3), "faded"); b.Opacity = 0.55f; b.Xf = DocOps.T(20.5f, 160.25f);
            var c = DocOps.AddImage(d, Photo(60, 60, 5), "hidden"); c.Visible = false;
            d.Active = b; return d;
        }),
        ("vectors", () =>
        {
            var d = Doc.Blank(480, 360, SKColor.Parse("#FFF8F2E8")); int i = 0;
            foreach (var k in VecRender.Shapes) { float x = 14 + i % 5 * 92, y = 12 + i / 5 * 84; Vec(d, new VecInfo(k, new[] { new SKPoint(x, y), new SKPoint(x + 76, y + 66) }, SKColors.Black, SKColor.FromHsv(i * 27, 60, 90), true, i % 3 != 2, 3, i % 4 == 1 ? 20 : 0)); i++; }
            Vec(d, new VecInfo("curve", new[] { new SKPoint(20, 340), new SKPoint(160, 262), new SKPoint(300, 350), new SKPoint(460, 280) }, SKColors.Crimson, SKColors.Transparent, true, false, 6));
            return d;
        }),
        ("objects", () =>
        {
            var d = Doc.Blank(560, 300, SKColors.White); int i = 0;
            foreach (var k in Obj3DRender.Kinds) { var (yw, pt, rl) = Obj3DRender.DefaultPose(k); Solid(d, new Obj3DInfo(k, SKColor.FromHsv(i * 45, 55, 85), i % 2 == 1, yw, pt, rl, 140), 4 + i % 4 * 138, 4 + i / 4 * 146); i++; }
            DocScene.AfterLoad(d); return d;
        }),
        ("collage", () =>
        {
            var d = CollageOps.NewDoc(600, 600, 5); int i = 1; d.Collage.Gap = 14; d.Collage.Radius = 22; d.Collage.Bg = SKColor.Parse("#FFF4EDE2");
            foreach (var c in d.Collage.Cells) { c.Src = Photo(420, 300, i); c.Zoom = 1 + 0.2f * (i % 3); c.Rot = i == 2 ? 12 : 0; i++; }
            CollageOps.BakeAll(d); return d;
        }),
        ("text", () =>
        {
            // the letters are stored as pixels: a stand-in bitmap shows that they are kept, whatever fonts a computer has
            var d = Doc.Blank(320, 160, SKColors.White); var t = new TextInfo("Merhaba İstanbul\nğüşöçı", "Segoe UI", 40, SKColors.SeaGreen, true, true, 1);
            var l = DocOps.AddLayer(d, "yazı", Photo(240, 100, 2), DocOps.T(30, 30)); l.Text = t; return d;
        }),
    };

    /// <summary>An old .resim file as Ressam wrote it (Turkish field names and kinds).</summary>
    public static void WriteLegacy(string path)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Png(string name, SKBitmap b) { using (b) using (var es = zip.CreateEntry(name).Open()) Pix.SavePng(b, es, 3); }
        Png("katman_0.png", Photo(200, 100, 4)); Png("katman_1.png", Photo(64, 64, 2)); Png("katman_2.png", Photo(64, 64, 6)); Png("onizleme.png", Pix.New(100, 50, SKColors.Blue));
        using var w = new StreamWriter(zip.CreateEntry("belge.json").Open());
        w.Write("""
            { "surum": 1, "w": 200, "h": 100, "aktif": 1, "kagit": "#FFFFF0E0", "saydam": true, "katmanlar": [
              { "ad": "Arka plan", "dosya": "katman_0.png", "gorunur": true, "opaklik": 1, "arkaplan": true, "bg": "#FFFFFFFF", "xf": [1,0,0,0,1,0,0,0,1] },
              { "ad": "Yazı", "dosya": "katman_1.png", "gorunur": true, "opaklik": 0.5, "arkaplan": false, "bg": "#FFFFFFFF", "xf": [1,0,5,0,1,6,0,0,1], "yazi": "Merhaba", "yaziFont": "Arial", "yaziBoyut": 30, "yaziRenk": "#FF00FF00", "kalin": true, "egik": true, "hiza": 2 },
              { "ad": "Küp", "dosya": "katman_2.png", "gorunur": true, "opaklik": 1, "arkaplan": false, "bg": "#FFFFFFFF", "xf": [1,0,120,0,1,20,0,0,1], "obj3d": "kup|#FFFF0000|1|10|20|0|64|" }
            ] }
            """);
    }

    /// <summary>Writes every sample as a project and as the picture this system draws.</summary>
    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, make) in All)
        {
            var d = make(); var s = FileIO.Snap(d, false); FileIO.SaveProject(s, Path.Combine(dir, name + ".painter")); s.Dispose();
            using var b = Render.Flatten(d); Pix.Save(b, Path.Combine(dir, name + ".png")); d.DisposeAll();
        }
        WriteLegacy(Path.Combine(dir, "legacy.resim"));
        var l = FileIO.Open(Path.Combine(dir, "legacy.resim")); using (var b = Render.Flatten(l)) Pix.Save(b, Path.Combine(dir, "legacy.png")); l.DisposeAll();
    }

    /// <summary>Everything a project keeps, as text: equal texts mean the file was understood the same way.</summary>
    public static string Describe(Doc d) => $"{d.W}x{d.H} paper={d.Paper} transparent={d.Transparent} active={d.ActiveIndex} collage={(d.Collage == null ? "-" : $"{d.Collage.Template},{d.Collage.Gap},{d.Collage.Radius},{d.Collage.Bg},{string.Join("/", d.Collage.Cells.Select(c => $"{c.Zoom:0.###}:{c.Rot:0.###}:{c.Src?.Width}x{c.Src?.Height}"))}")}\n"
        + string.Join("\n", d.Layers.Select(l => $"{l.Name}|{l.Visible}|{l.Opacity:0.###}|{l.IsBackground}|{l.Bmp.Width}x{l.Bmp.Height}|{l.Xf.ScaleX:0.####},{l.Xf.SkewX:0.####},{l.Xf.TransX:0.###},{l.Xf.TransY:0.###}|{l.Text}|{l.Obj3D}|{(l.Vec == null ? "" : l.Vec.Kind + l.Vec.Rot + l.Vec.Fill + l.Vec.Width + string.Join(";", l.Vec.Pts))}"));

    /// <summary>How far two pictures are apart: the largest step of any color, the share of pixels off by more than 8 steps, the average.</summary>
    public static (int max, double off, double avg) Compare(SKBitmap a, SKBitmap b)
    {
        if (a == null || b == null || a.Width != b.Width || a.Height != b.Height) return (255, 100, 255);
        int max = 0; long off = 0, sum = 0;
        for (int y = 0; y < a.Height; y++) for (int x = 0; x < a.Width; x++)
        {
            SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
            int e = Math.Max(Math.Max(Math.Abs(p.Red * p.Alpha / 255 - q.Red * q.Alpha / 255), Math.Abs(p.Green * p.Alpha / 255 - q.Green * q.Alpha / 255)), Math.Max(Math.Abs(p.Blue * p.Alpha / 255 - q.Blue * q.Alpha / 255), Math.Abs(p.Alpha - q.Alpha)));
            max = Math.Max(max, e); sum += e; if (e > 8) off++;
        }
        double n = a.Width * (double)a.Height; return (max, off * 100 / n, sum / n);
    }

    /// <summary>Opens the samples another system wrote: same content, the same picture (small rounding differences at edges are allowed), and what we build ourselves looks the same too.</summary>
    public static void Check(string dir, Action<string, bool, object> check)
    {
        foreach (var (name, make) in All.Append(("legacy", null)))
        {
            var f = Path.Combine(dir, name + (make == null ? ".resim" : ".painter"));
            if (!File.Exists(f)) continue; // Mac/samples holds only some of them
            var d = FileIO.Open(f);
            using var theirs = Pix.Load(Path.Combine(dir, name + ".png")); using var mine = Render.Flatten(d);
            var (max, off, avg) = Compare(theirs, mine);
            check($"{name}: file from the other system is drawn the same", off < 0.6 && avg < 0.35, $"max {max}, {off:0.00}% of pixels off, average {avg:0.000}");
            if (make != null)
            {
                var own = make(); check($"{name}: same content", Describe(own) == Describe(d), Describe(own) == Describe(d) ? null : Describe(own) + "\n<>\n" + Describe(d));
                // these brushes start their grain at a random place: two strokes differ even on one computer
                if (name.StartsWith("random")) { own.DisposeAll(); d.DisposeAll(); continue; }
                using var fresh = Render.Flatten(own); var (m2, o2, a2) = Compare(theirs, fresh);
                check($"{name}: made here from scratch looks the same", o2 < 1.5 && a2 < 0.6, $"max {m2}, {o2:0.00}% of pixels off, average {a2:0.000}");
                own.DisposeAll();
            }
            // and back: saved here, opened again, nothing lost
            var tmp = Path.Combine(Path.GetTempPath(), "painter-sample-" + Guid.NewGuid().ToString("N") + ".painter");
            try { var s = FileIO.Snap(d, false); FileIO.SaveProject(s, tmp); s.Dispose(); var again = FileIO.LoadProject(tmp); using var b = Render.Flatten(again); check($"{name}: saved here and opened again", Describe(again) == Describe(d) && Compare(mine, b).max <= 1, null); again.DisposeAll(); }
            finally { File.Delete(tmp); }
            d.DisposeAll();
        }
    }
}
#endif
