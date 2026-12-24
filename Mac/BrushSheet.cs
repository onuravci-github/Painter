#if LOCAL_TESTS
using SkiaSharp;

namespace Painter;

/// <summary>Pictures of every brush for judging them by eye (test builds only): slow, fast, curved and overlapping strokes, small and large, on light and dark.</summary>
static class BrushSheet
{
    /// <summary>Feeds a curve to a stroke with points `step` pixels apart (small = slow hand, large = fast hand).</summary>
    public static void Path(Doc d, BrushKind k, SKColor c, float size, float op, float step, Func<float, SKPoint> f, float len)
    {
        var st = Stroke.Begin(d, k, c, size, op);
        int n = Math.Max(1, (int)(len / step));
        for (int i = 0; i <= n; i++) st.Add(f(i / (float)n), i * 8);
        st.End();
    }
    static SKPoint P(double x, double y) => new((float)x, (float)y);

    public static void Row(Doc d, BrushKind k, SKColor c, SKColor c2, float y)
    {
        float op = BrushDefs.DefOpacity(k), big = k == BrushKind.Pencil ? 14 : 44, mid = k == BrushKind.Pencil ? 6 : 22;
        // slow wave · fast wave (few points) · small · overlapping loops · crossing · big
        Path(d, k, c, mid, op, 3, t => P(130 + t * 250, y + 60 + Math.Sin(t * 9) * 32), 330);
        Path(d, k, c, mid, op, 55, t => P(410 + t * 250, y + 60 + Math.Sin(t * 9) * 32), 330);
        foreach (var (s, i) in new[] { 2f, 4f, 8f, 14f }.Select((s, i) => (s, i))) Path(d, k, c, s, op, 6, t => P(690 + t * 150, y + 18 + i * 28 + Math.Sin(t * 6 + i) * 6), 160);
        Path(d, k, c, mid, op, 5, t => P(890 + t * 190 + Math.Cos(t * 25) * 28, y + 60 + Math.Sin(t * 25) * 36), 1100);
        Path(d, k, c, big, op, 6, t => P(1150 + t * 170, y + 30 + t * 60), 180);
        Path(d, k, c2, big, op, 6, t => P(1150 + t * 170, y + 92 - t * 62), 180);
        Path(d, k, c, big * 2, op, 8, t => P(1400 + t * 170, y + 60 + Math.Sin(t * 5) * 18), 190);
    }

    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (bool dark in new[] { false, true })
        {
            var d = Doc.Blank(1640, 128 * BrushDefs.All.Length, dark ? SKColor.Parse("#1E2230") : SKColors.White); int i = 0;
            foreach (var k in BrushDefs.All) { if (k == BrushKind.Eraser) { using var c = new SKCanvas(d.Active.Bmp); using var p = new SKPaint { Color = SKColors.SteelBlue }; c.DrawRect(110, i * 128, 1530, 128, p); } if (k == BrushKind.Blender) { float y = i * 128 + 6; Bands(d, SKRect.Create(115, y, 275, 116), "#E63946", "#FFD23F"); Bands(d, SKRect.Create(400, y, 270, 116), "#3A86FF", "#5BE0C2"); Bands(d, SKRect.Create(685, y, 165, 116), "#111111", "#FFFFFF"); Bands(d, SKRect.Create(870, y, 250, 116), "#F15BB5", "#FFD23F", "#3A86FF"); Bands(d, SKRect.Create(1130, y, 215, 116), "#5E2BFF", "#F0476A"); Bands(d, SKRect.Create(1360, y, 255, 116), "#17A398", "#FFD23F"); }
                Row(d, k, dark ? SKColor.Parse("#FFB454") : SKColor.Parse("#2F6FED"), dark ? SKColor.Parse("#5BE0C2") : SKColor.Parse("#F0476A"), i++ * 128); }
            using var b = Render.Flatten(d);
            using (var c = new SKCanvas(b)) using (var p = new SKPaint { Color = dark ? SKColors.White : SKColors.Black, IsAntialias = true, TextSize = 15 }) { i = 0; foreach (var k in BrushDefs.All) c.DrawText(BrushDefs.Name(k), 6, i++ * 128 + 66, p); }
            Pix.Save(b, System.IO.Path.Combine(dir, dark ? "sheet-dark.png" : "sheet-light.png")); d.DisposeAll();
        }
        Mix(dir);
        using (var o = Pix.New(74 * Art.BrushKeys.Length, 74, SKColors.White)) { using (var c = new SKCanvas(o)) for (int j = 0; j < Art.BrushKeys.Length; j++) using (var a = Art.RenderBrush(Art.BrushKeys[j])) c.DrawBitmap(a, j * 74 + 1, 1); Pix.Save(o, System.IO.Path.Combine(dir, "icons.png")); }
    }

    static void Bands(Doc d, SKRect r, params string[] cols)
    {
        using var c = new SKCanvas(d.Active.Bmp); float w = r.Width / cols.Length;
        for (int i = 0; i < cols.Length; i++) if (cols[i] != "") { using var p = new SKPaint { Color = SKColor.Parse(cols[i]) }; c.DrawRect(r.Left + i * w, r.Top, w, r.Height, p); }
    }

    /// <summary>The blender over two and three colors, along and across the edge, over transparent parts, small and large.</summary>
    public static void Mix(string dir)
    {
        const BrushKind B = BrushKind.Blender; var no = SKColors.Black;
        SKRect R(float x, float y) => SKRect.Create(x, y, 380, 240);
        string[][] pairs = { new[] { "#E63946", "#3A86FF" }, new[] { "#FFD23F", "#E63946" }, new[] { "#3A86FF", "#FFD23F" }, new[] { "#111111", "#FFFFFF" }, new[] { "#E63946", "#FFD23F", "#3A86FF" }, new[] { "#17A398", "" } };
        var d = Doc.Blank(1640, 260 * pairs.Length, null); d.Transparent = true;
        for (int i = 0; i < pairs.Length; i++)
        {
            float y = 10 + i * 260;
            for (int j = 0; j < 4; j++) Bands(d, R(10 + j * 405, y), pairs[i]);
            float mid = pairs[i].Length == 3 ? 137 : 200;
            // one pull from left to right, one back; rubbing along the edge; a zigzag over it; one big sweep
            Path(d, B, no, 60, 0.7f, 5, t => P(10 + 60 + t * 270, y + 55), 270);
            Path(d, B, no, 60, 0.7f, 5, t => P(10 + 330 - t * 270, y + 125), 270);
            Path(d, B, no, 60, 1f, 5, t => P(10 + 60 + t * 270, y + 195), 270);
            Path(d, B, no, 90, 0.7f, 5, t => P(405 + mid, y + 45 + 150 * (0.5 - 0.5 * Math.Cos(t * Math.PI * 6))), 900);
            Path(d, B, no, 80, 0.7f, 8, t => P(810 + 190 + Math.Cos(t * Math.PI * 24) * 120, y + 40 + t * 160), 5700);
            Path(d, B, no, 200, 0.8f, 8, t => P(1215 + 190 - Math.Cos(t * Math.PI * 5) * 110, y + 120), 1100);
        }
        using (var b = Render.Flatten(d)) { using var o = Pix.New(b.Width, b.Height, SKColors.White); using (var c = new SKCanvas(o)) c.DrawBitmap(b, 0, 0); Pix.Save(o, System.IO.Path.Combine(dir, "sheet-blender.png")); }
        d.DisposeAll();
        // wet paint over colors
        d = Doc.Blank(1640, 420, SKColors.White); Bands(d, SKRect.Create(10, 10, 800, 400), "#E63946", "#FFD23F", "#3BB273", "#3A86FF"); Bands(d, SKRect.Create(830, 10, 800, 400), "#1E2230", "#3A4152", "#8A909C", "#FFFFFF");
        for (int j = 0; j < 2; j++)
        {
            float x = 10 + j * 820; var col = SKColor.Parse(j == 0 ? "#FFFFFF" : "#F0476A");
            Path(d, BrushKind.WetPaint, col, 40, 1, 5, t => P(x + 40 + t * 720, 60 + Math.Sin(t * 12) * 20), 740);
            Path(d, BrushKind.WetPaint, col, 40, 0.5f, 5, t => P(x + 40 + t * 720, 140 + Math.Sin(t * 12) * 20), 740);
            Path(d, BrushKind.WetPaint, col, 90, 1, 5, t => P(x + 60 + t * 680, 250 + Math.Sin(t * 12) * 20), 740);
            Path(d, BrushKind.WetPaint, col, 16, 1, 5, t => P(x + 40 + t * 720, 355 + Math.Sin(t * 12) * 20), 740);
        }
        using (var b = Render.Flatten(d)) Pix.Save(b, System.IO.Path.Combine(dir, "sheet-wet.png")); d.DisposeAll();
    }

    /// <summary>Rules every brush has to keep, measured on pixels.</summary>
    public static void Check(Action<string, bool, object> check)
    {
        static SKColor Px(Doc d, int x, int y) => d.Active.Bmp.GetPixel(x, y);
        foreach (var k in BrushDefs.All)
        {
            var d = Doc.Blank(500, 300, null); Bands(d, SKRect.Create(0, 0, 500, 300), "#E63946", "#3A86FF"); using var was = d.Active.Bmp.Copy();
            Path(d, k, SKColors.Gold, 60, 0.8f, 7, t => P(60 + t * 380, 150 + Math.Sin(t * 7) * 60), 420);
            using var drawn = d.Active.Bmp.Copy(); d.Undo.Undo(); bool back = SampleDocs.Compare(was, d.Active.Bmp).max == 0, one = !d.Undo.CanUndo; d.Undo.Redo();
            check($"brush {k}: one stroke is one undo step, exactly back and forth", back && one && SampleDocs.Compare(drawn, d.Active.Bmp).max == 0 && SampleDocs.Compare(was, drawn).max > 20, null); d.DisposeAll();
            // the same line from few and from many pointer positions; nothing may show how often the mouse reported
            var a = Doc.Blank(600, 200, SKColors.White); var b = Doc.Blank(600, 200, SKColors.White); foreach (var q in new[] { a, b }) Bands(q, SKRect.Create(0, 0, 600, 200), "#E63946", "#FFD23F");
            Path(a, k, SKColors.Navy, 70, 0.8f, 3, t => P(80 + t * 440, 100), 440); Path(b, k, SKColors.Navy, 70, 0.8f, 110, t => P(80 + t * 440, 100), 440);
            int far = 0; for (int x = 170; x < 430; x += 3) for (int y = 40; y < 160; y += 3) { var u = Px(a, x, y); var v = Px(b, x, y); far = Math.Max(far, Math.Max(Math.Abs(u.Red - v.Red), Math.Max(Math.Abs(u.Green - v.Green), Math.Abs(u.Blue - v.Blue)))); }
            check($"brush {k}: slow and fast hand draw the same line", far <= (k is BrushKind.Ink ? 255 : k is BrushKind.Watercolor or BrushKind.Pencil ? 30 : 4), $"largest difference {far}"); a.DisposeAll(); b.DisposeAll();
        }
        {
            // from one color into the other: the way there has to be a gradient without a step
            var d = Doc.Blank(800, 300, null); Bands(d, SKRect.Create(0, 0, 800, 300), "#E63946", "#3A86FF");
            Path(d, BrushKind.Blender, SKColors.Black, 120, 0.7f, 5, t => P(250 + t * 420, 150), 420);
            int step = 0, fall = 0; for (int x = 200; x < 740; x++) { var u = Px(d, x, 150); var v = Px(d, x + 1, 150); step = Math.Max(step, Math.Max(Math.Abs(u.Red - v.Red), Math.Abs(u.Blue - v.Blue))); if (v.Red > u.Red + 2) fall++; }
            check("blender: red pulled into blue is a smooth gradient", step <= 6 && fall == 0 && Px(d, 300, 150).Red > 215 && Px(d, 560, 150).Red is > 80 and < 215, $"largest step {step}, turns {fall}, {Px(d, 560, 150)}"); d.DisposeAll();
        }
        {
            // over transparent parts: the color stays the color, only the alpha falls
            var d = Doc.Blank(600, 300, null); d.Transparent = true; Bands(d, SKRect.Create(0, 0, 600, 300), "#F2C12E", "");
            Path(d, BrushKind.Blender, SKColors.Black, 100, 0.8f, 5, t => P(200 + t * 250, 150), 250);
            int off = 0; bool faded = false; for (int x = 200; x < 520; x++) { var u = Px(d, x, 150); if (u.Alpha is < 40 or 255) continue; faded = true; off = Math.Max(off, Math.Max(Math.Abs(u.Red - 0xF2), Math.Abs(u.Green - 0xC1))); }
            check("blender: no dark fringe towards transparent", faded && off <= 7, $"color off by {off}"); d.DisposeAll();
        }
        {
            var d = Doc.Blank(400, 300, SKColors.White); Bands(d, SKRect.Create(0, 0, 400, 300), "#E63946", "#3A86FF"); using var was = d.Active.Bmp.Copy(); d.Sel = DocOps.Ellipse(new SKRect(100, 60, 300, 240));
            foreach (var k in BrushDefs.All) Path(d, k, SKColors.Lime, 80, 1, 6, t => P(20 + t * 360, 150), 360);
            bool kept = true; for (int y = 0; y < 300; y += 2) for (int x = 0; x < 400; x += 2) if (!d.Sel.Contains(x, y) && !d.Sel.Contains(x + 2, y + 2) && !d.Sel.Contains(x - 2, y - 2) && !d.Sel.Contains(x + 2, y - 2) && !d.Sel.Contains(x - 2, y + 2) && was.GetPixel(x, y) != Px(d, x, y)) kept = false;
            check("brushes stay inside the selection", kept, null); d.DisposeAll();
        }
    }

    /// <summary>Time per pointer event on a large picture with the largest brush, moving 60 pixels each time.</summary>
    public static string Speed(int w = 8000, int h = 6000, float size = 500)
    {
        var sb = new System.Text.StringBuilder(); var d = Doc.Blank(w, h, SKColors.White); Bands(d, SKRect.Create(0, 0, w, h), "#E63946", "#FFD23F", "#3A86FF");
        foreach (var k in BrushDefs.All)
        {
            foreach (var sz in new[] { size, 60 })
            {
                var st = Stroke.Begin(d, k, SKColors.Teal, sz, 0.8f); double sum = 0, max = 0; int n = 90;
                for (int i = 0; i < n; i++) { var t0 = System.Diagnostics.Stopwatch.StartNew(); st.Add(P(800 + i * 60, 3000 + Math.Sin(i * 0.15) * 900), i * 8); double ms = t0.Elapsed.TotalMilliseconds; if (i > 5) { sum += ms; max = Math.Max(max, ms); } }
                var t1 = System.Diagnostics.Stopwatch.StartNew(); st.End(); sb.AppendLine($"{k,-11} {sz,4} px  average {sum / (n - 6),6:0.0} ms  longest {max,6:0.0} ms  end of stroke {t1.Elapsed.TotalMilliseconds,6:0.0} ms");
            }
        }
        d.DisposeAll(); return sb.ToString();
    }
}
#endif
