#if LOCAL_TESTS
using System.Numerics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using SkiaSharp;
using MB = Avalonia.Input.MouseButton;

namespace Painter;

static partial class MacTests
{
    /// <summary>Works the 3D view like a person does: with mouse and keyboard on the window.</summary>
    sealed class Hand
    {
        public readonly MainWindow w; public readonly CanvasView v; public readonly View3D sc;
        public Hand(string dir) { w = Start(dir); v = w.View; sc = v.V3; }
        public Point P(double x, double y) => v.TranslatePoint(new Point(x, y), w).Value;
        public Point At(Vector3 p) { var q = sc.Cam(v.PixelWidth, v.PixelHeight).Project(p).p; return new Point(q.X / v.Dpi, q.Y / v.Dpi); }
        public void Drag(Point a, Point b, MB btn = MB.Left, RawInputModifiers m = 0)
        {
            var held = m | (btn == MB.Left ? RawInputModifiers.LeftMouseButton : btn == MB.Right ? RawInputModifiers.RightMouseButton : RawInputModifiers.MiddleMouseButton);
            a = P(a.X, a.Y); b = P(b.X, b.Y); w.MouseMove(a, m); w.MouseDown(a, btn, m); for (int i = 1; i <= 12; i++) { w.MouseMove(new Point(a.X + (b.X - a.X) * i / 12, a.Y + (b.Y - a.Y) * i / 12), held); Pump(0.012); } w.MouseUp(b, btn, m); Pump(0.05);
        }
        public void Tap(Point a) { a = P(a.X, a.Y); w.MouseMove(a); w.MouseDown(a, MB.Left); w.MouseUp(a, MB.Left); Pump(0.08); }
        public void K(Key k, RawInputModifiers m = 0) { w.KeyPress(k, m, PhysicalKey.None, null); w.KeyRelease(k, m, PhysicalKey.None, null); Pump(0.05); }
        public SceneObj Obj(Layer l) => sc.Scene.Objects.First(o => o.L == l).Clone();
        public Vector3 C(Layer l) => Obj(l).C;
        public void Open(Doc d) { w.SetDoc(d); v.Fit(); Pump(0.3); K(Key.D3); Pump(1.3, () => !sc.Animating); }
        public void Sharp() => Pump(0.12);
        /// <summary>Makes an object the way a person does: chooses the shape, presses at (x, y) on the canvas (origin in its middle) and drags over size pixels.</summary>
        public void Put(string kind, string col, float x, float y, float size) { sc.Escape(); w.SetColor(SKColor.Parse(col)); w.TObj.Kind = kind; sc.Arm(kind); Drag(At(new Vector3(x, y, 0)), At(new Vector3(x + size, y - size, 0))); }
        public static Point Shifted(Point p, double x, double y) => new(p.X + x, p.Y + y);
        /// <summary>A round button or square handle of the object's frame.</summary>
        public Point Button(Layer l, Side b) => sc.Frame(Obj(l)).ButtonAt(b);
        public Point Square(Layer l, int i) => sc.Frame(Obj(l)).Handle(i);
    }

    /// <summary>In and out, shapes, handles.</summary>
    static void SceneUi(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; var sc = H.sc;
        var d = SceneSheet.Picture(); w.SetDoc(d); v.Fit(); Pump(0.3); Shot("40-flat", w);
        H.K(Key.D3); Pump(0.25); Shot("41-entering", w); Pump(1.2, () => !sc.Animating); H.Sharp(); Shot("42-scene", w); Check("3D opens with the shape tools", sc.On && w.View.Tool == w.TObj && w.Bar3D.IsVisible);
        float yaw = sc.Yaw; H.Drag(new Point(120, 160), new Point(260, 120)); Check("dragging beside the objects turns the scene", Math.Abs(sc.Yaw - yaw) > 20, sc.Yaw); sc.LookFrom(View3D.HomeYaw, View3D.HomePitch); Pump(1.2, () => !sc.Animating);
        w.MouseMove(H.P(500, 400)); float zm = sc.ZoomMul; w.MouseWheel(H.P(500, 400), new Vector(0, 1)); Pump(0.05); Check("the wheel zooms", sc.ZoomMul > zm, sc.ZoomMul); sc.LookFrom(View3D.HomeYaw, View3D.HomePitch); Pump(1.2, () => !sc.Animating);

        // objects: made by dragging, never by a click
        Obj3DInfo O() => d.Active.Obj3D; sc.Arm("cube"); H.Tap(H.At(new Vector3(-300, 0, 0))); Check("3D view: a click makes nothing", d.Layers.Count == 1);
        H.Put("cube", "#F0476A", -560, 60, 360); Check("3D view: a drag makes an object of that size, in front of the canvas", d.Layers.Count == 2 && O()?.Kind == "cube" && Math.Abs(H.C(d.Active).X + 380) < 12 && Math.Abs(H.C(d.Active).Y + 120) < 12 && O().Z > 100 && sc.ChosenLayer == d.Active, O());
        var cube = d.Active; w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 60, 140, 260); var ball = d.Active; H.Put("cone", "#3A86FF", 420, 200, 300); H.Put("torus", "#7A5CFF", -120, 430, 200); Check("four objects", d.Layers.Count == 5); Shot("43-objects", w);
        Check("the colors of earlier objects stay", cube.Obj3D.Color == SKColor.Parse("#F0476A") && ball.Obj3D.Color == SKColor.Parse("#FFB020")); H.K(Key.Z, Cmd); Pump(0.05); Check("undo takes the last object away", d.Layers.Count == 4); H.K(Key.Z, Cmd | RawInputModifiers.Shift); Pump(0.05); Check("and brings it back", d.Layers.Count == 5);
        H.Tap(new Point(60, 700)); Check("a click beside the objects lets go", sc.ChosenLayer == null);

        // choose and move along the depth arrow
        H.Tap(H.At(H.C(cube))); Check("a click chooses an object", d.Active == cube && sc.ChosenLayer == cube); H.Sharp(); Shot("44-handles", w);
        var c0 = H.C(cube); var xf0 = cube.Xf; var q = H.Button(cube, Side.Left); H.Drag(q, Hand.Shifted(q, 0, 60)); var c1 = H.C(cube);
        Check("the left button moves in depth only", c1.Z - c0.Z > 60 && Math.Abs(c1.X - c0.X) < 0.5 && Math.Abs(c1.Y - c0.Y) < 0.5, $"{c0} → {c1}"); Check("the flat picture stays where it is", Math.Abs(cube.Xf.TransX - xf0.TransX) < 1.5 && Math.Abs(cube.Xf.TransY - xf0.TransY) < 1.5); K2();
        // turn: spin, tilt, rotate; undo each
        void K2() { H.K(Key.Z, Cmd); Pump(0.05); } M3 R() => H.Obj(cube).R; bool Turned(M3 a, Vector3 keep) { var b = R(); return (b.Apply(a.ApplyT(keep)) - keep).Length() < 0.02f && (b.Apply(a.ApplyT(new Vector3(0.6f, 0.5f, 0.62f))) - new Vector3(0.6f, 0.5f, 0.62f)).Length() > 0.2f; }
        var r0 = R(); q = H.Button(cube, Side.Bottom); H.Drag(q, Hand.Shifted(q, 70, 0)); Check("the lower button spins it around", Turned(r0, Vector3.UnitY) && Math.Abs(H.C(cube).Y - c0.Y) < 0.5, cube.Obj3D); K2();
        var right = M3.RotY(sc.Yaw).Apply(Vector3.UnitX); var back = M3.RotY(sc.Yaw).Apply(Vector3.UnitZ);
        q = H.Button(cube, Side.Right); H.Drag(q, Hand.Shifted(q, 0, 50)); Check("the right button tilts it in place", Turned(r0, right) && (H.C(cube) - c0).Length() < 0.5f, cube.Obj3D); K2();
        q = H.Button(cube, Side.Top); H.Drag(q, Hand.Shifted(q, 60, 25)); Check("the upper button rotates it", Turned(r0, back)); K2(); Check("undo brings the pose back", (R().Apply(Vector3.UnitX) - r0.Apply(Vector3.UnitX)).Length() < 0.01f);
        // resize and widen; the opposite side stays
        var o0 = H.Obj(cube); var far = H.Square(cube, 7); q = H.Square(cube, 2); H.Drag(q, Hand.Shifted(q, 40, -40)); var o1 = H.Obj(cube); Check("a corner resizes it", o1.S > o0.S * 1.1f && o1.St == Vector3.One, $"{o0.S} → {o1.S}"); K2();
        q = H.Square(cube, 3); var w0 = q.X - far.X; H.Drag(q, Hand.Shifted(q, 60, 0)); o1 = H.Obj(cube); Check("an edge widens it", o1.St != Vector3.One && Math.Abs(H.Square(cube, 3).X - H.Square(cube, 7).X - w0 - 60) < 8 && Math.Abs(H.Square(cube, 7).X - far.X) < 6, $"{o1.St} {H.Square(cube, 7)} {far}"); H.Sharp(); Shot("45-widened", w); K2();
        q = H.Square(cube, 1); H.Drag(q, Hand.Shifted(q, 0, -50)); o1 = H.Obj(cube); Check("the upper edge makes it taller", o1.St.Y >= 0.999f && o1.St.X < 0.95f, o1.St); K2();
        // look at it while turning
        q = H.P(H.Button(cube, Side.Bottom).X, H.Button(cube, Side.Bottom).Y); w.MouseMove(q); Pump(0.2); H.Sharp(); Shot("45-hover", w); w.MouseDown(q, MB.Left); for (int i = 1; i < 8; i++) { w.MouseMove(new Point(q.X + i * 11, q.Y), RawInputModifiers.LeftMouseButton); Pump(0.02); } H.Sharp(); Shot("45-turning", w); w.MouseUp(new Point(q.X + 77, q.Y), MB.Left); K2();
        // dragging the body
        var b0 = H.C(ball); H.Drag(H.At(b0), Hand.Shifted(H.At(b0), 90, 0)); Check("dragging an object moves it along the canvas", H.C(ball).X > b0.X + 40 && Math.Abs(H.C(ball).Z - b0.Z) < 0.5, $"{b0} → {H.C(ball)}");
    }

    /// <summary>Painting in the scene, the project file.</summary>
    static void SceneUi2(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; var sc = H.sc;
        var d = SceneSheet.Picture(); H.Open(d); w.TObj.Gloss = false; H.Put("cube", "#F0476A", -560, 60, 360); var cube = d.Active; w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 60, 140, 260); var ball = d.Active; H.Put("cone", "#3A86FF", 420, 200, 300); H.Put("torus", "#7A5CFF", -120, 430, 200);
        // paint: on an object and on the canvas
        w.SelectBrush(BrushKind.Brush); w.Settings.Sizes["Brush"] = 60; w.SetColor(SKColors.White); Check("the brush works inside the scene", sc.On); var bc = H.At(H.C(ball)); int steps = d.Undo.CanUndo ? 1 : 0; H.Drag(Hand.Shifted(bc, -30, -12), Hand.Shifted(bc, 30, 8)); Check("painting an object", ball.Obj3D.Paint?.TileCount > 0 && d.Undo.UndoName == Loc.T("otool.paint"), ball.Obj3D.Paint?.TileCount);
        w.SetColor(SKColor.Parse("#E63946")); var pa = H.At(new Vector3(-500, 250, 0)); var pb = H.At(new Vector3(100, 300, 0)); using (var was = Render.Flatten(d)) { H.Drag(pa, pb); using var now = Render.Flatten(d); var q = now.GetPixel(600, 175); Check("painting the canvas", q.Red > 200 && q.Green < 90, q); } H.Sharp(); Shot("46-painted", w);
        w.SelectBrush(BrushKind.Blender); H.Drag(Hand.Shifted(bc, -20, 0), Hand.Shifted(bc, 20, 0)); Check("the blender leaves objects alone", d.Undo.UndoName != Loc.T("brush.blender"));
        // kept in the file
        var f = Path.Combine(dir, "scene.painter"); var snap = FileIO.Snap(d, false); FileIO.SaveProject(snap, f); snap.Dispose(); var again = FileIO.LoadProject(f); Check("depth and paint are kept in the project", SampleDocs.Describe(again).Split('\n').Where(l => l.Contains("Obj3DInfo")).Count() == 4 && again.Layers.Where(l => l.Obj3D != null).Zip(d.Layers.Where(l => l.Obj3D != null)).All(p => p.First.Obj3D.Z == p.Second.Obj3D.Z && p.First.Obj3D.Paint?.TileCount == p.Second.Obj3D.Paint?.TileCount)); again.DisposeAll();
        H.K(Key.Escape); H.K(Key.Escape); Pump(1.2, () => !sc.Visible); Check("Esc goes back to the flat view", !sc.Visible); Pump(0.3); Shot("50-flat-again", w);
    }

    /// <summary>The camera's views, spread-out layers, older projects, a very large canvas.</summary>
    static void SceneUi3(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; var sc = H.sc;
        var d = SceneSheet.Picture(); H.Open(d); w.TObj.Gloss = false; H.Put("cube", "#F0476A", -560, 60, 360); var cube = d.Active; w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 60, 140, 260); var ball = d.Active; H.Put("cone", "#3A86FF", 420, 200, 300); H.Put("torus", "#7A5CFF", -120, 430, 200);
        w.SelectTool(w.TObj); sc.LookFrom(-88, 6); Pump(1.3, () => !sc.Animating); H.Sharp(); Shot("47-side", w); sc.LookFrom(0, 88); Pump(1.3, () => !sc.Animating); H.Sharp(); Shot("48-top", w); sc.LookFrom(View3D.HomeYaw, View3D.HomePitch); Pump(1.3, () => !sc.Animating);
        w.Settings.LayerGap3D = 1; sc.Gap = 1; DocOps.AddImage(d, Pix.New(300, 200, SKColors.HotPink.WithAlpha(160)), "photo"); sc.Structure(); H.Sharp(); Shot("49-spread", w); sc.Gap = 0; w.Settings.LayerGap3D = 0; H.K(Key.Z, Cmd); sc.Structure(); Pump(0.1);
        using (var pic = sc.Picture()) { Pix.Save(pic, Path.Combine(dir, "view.png")); Check("the view as a picture", Math.Max(pic.Width, pic.Height) >= 2500); }

        // an older project: no depth stored, objects drawn over each other
        w.SetDoc(SampleDocs.All.First(s => s.name == "objects").make()); long id0 = w.Doc.Undo.CurrentId; v.Fit(); Pump(0.2); H.K(Key.D3); Pump(1.3, () => !sc.Animating); H.Sharp(); Check("objects of older projects stand in the scene", sc.Scene.Objects.Count == 8 && sc.Scene.Objects.All(o => o.C.Z + o.Reach(Vector3.UnitZ).lo > -1) && w.Doc.Undo.CurrentId == id0, $"{sc.Scene.Objects.Count} objects, {string.Join(' ', sc.Scene.Objects.Select(o => (int)(o.C.Z + o.Reach(Vector3.UnitZ).lo)))}"); Shot("51-older", w);
        w.SetDoc(Doc.Blank(8000, 6000, SKColors.White)); v.Fit(); Pump(0.2); var tm = System.Diagnostics.Stopwatch.StartNew(); H.K(Key.D3); Pump(1.5, () => !sc.Animating); double big = 0; for (int i = 0; i < 20; i++) { sc.Turn(2, 0); Pump(0.03); big = Math.Max(big, sc.LastMs); } w.SelectBrush(BrushKind.Airbrush); w.Settings.Sizes["Airbrush"] = 500; H.Drag(H.At(new Vector3(-2000, 1000, 0)), H.At(new Vector3(2000, -500, 0))); H.Sharp(); Check("a 48 megapixel canvas in 3D", w.Doc.Undo.CanUndo, $"slowest picture {big:0} ms"); Shot("52-large", w);
    }

    /// <summary>The same frame around everything in the flat view: 3D object, selection, picture, text, shape, line.</summary>
    static void FrameUi(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; var d = SceneSheet.Picture(); w.SetDoc(d); v.Fit(); Pump(0.3); Point D(double x, double y) => v.DocToDip(new SKPoint((float)x, (float)y)); void Hover(Point p) { w.MouseMove(H.P(p.X, p.Y)); Pump(0.1); }
        void Undo() { H.K(Key.Z, Cmd); Pump(0.05); } Rect F(Layer l) { var b = l.ContentDocBounds(); var a = D(b.Left, b.Top); var e = D(b.Right, b.Bottom); return new Rect(a, e); } // the frame stands 7 outside
        Point At(Rect r, Side s) => s switch { Side.Top => new(r.Center.X, r.Y - 39), Side.Bottom => new(r.Center.X, r.Bottom + 39), Side.Left => new(r.X - 39, r.Center.Y), _ => new(r.Right + 39, r.Center.Y) };

        // a 3D object
        w.SetColor(SKColor.Parse("#F0476A")); w.TObj.Kind = "cube"; w.SelectTool(w.TObj); H.Drag(D(420, 330), D(760, 670)); var o = d.Active; var f = F(o); Check("flat: 3D object", o.Obj3D?.Kind == "cube"); Hover(At(f, Side.Bottom)); Shot("60-object", w);
        var i0 = o.Obj3D; H.Drag(At(f, Side.Bottom), Hand.Shifted(At(f, Side.Bottom), 75, 0)); Check("flat: the lower button turns it around", Math.Abs(o.Obj3D.Yaw - i0.Yaw) > 20 && o.Obj3D.Size == i0.Size, o.Obj3D); Undo();
        f = F(o); H.Drag(At(f, Side.Right), Hand.Shifted(At(f, Side.Right), 0, 60)); Check("flat: the right button tilts it", Math.Abs(o.Obj3D.Pitch - i0.Pitch) > 15 || Math.Abs(o.Obj3D.Roll) > 5, o.Obj3D); Undo();
        f = F(o); H.Drag(At(f, Side.Top), Hand.Shifted(At(f, Side.Top), 70, 30)); Check("flat: the upper button rotates it", Math.Abs(o.Obj3D.Roll - i0.Roll) > 10, o.Obj3D); Undo();
        f = F(o); var e3 = new Point(f.Right + 7, f.Center.Y); H.Drag(e3, Hand.Shifted(e3, 70, 0)); var g = F(o); Check("flat: an edge widens it, the other edge stays", o.Obj3D.St != Vector3.One && Math.Abs(g.Width - f.Width - 70) < 5 && Math.Abs(g.X - f.X) < 3, $"{o.Obj3D.St} {f} {g}"); Shot("61-widened", w); var kept = MetaJson.LoadObj(MetaJson.Save(o.Obj3D)); Check("a widened object is kept in the project", kept == o.Obj3D, $"{kept}");
        w.SelectBrush(BrushKind.Brush); w.Settings.Sizes["Brush"] = 50; w.SetColor(SKColors.White); var pm = new Point(g.X + g.Width * 0.45, g.Center.Y + 12); H.Drag(Hand.Shifted(pm, -45, -8), Hand.Shifted(pm, 45, 6)); Check("painting a widened object: where the brush went", o.Obj3D.Paint?.TileCount > 0 && Render.Sample(d, v.DipToDoc(pm)) is { Red: > 170, Green: > 150 }, Render.Sample(d, v.DipToDoc(pm))); Shot("61-painted", w); Undo(); w.SelectTool(w.TObj); Undo(); w.SetColor2(SKColors.White);
        f = F(o); var c4 = new Point(f.Right + 7, f.Bottom + 7); H.Drag(c4, Hand.Shifted(c4, 50, 50)); g = F(o); Check("flat: a corner resizes it, the other corner stays", o.Obj3D.St == Vector3.One && g.Width > f.Width * 1.15 && Math.Abs(g.X - f.X) < 3 && Math.Abs(g.Y - f.Y) < 3, $"{f} {g}"); Undo();
        w.SetColor(SKColor.Parse("#3A86FF")); w.TObj.Kind = "sphere"; H.Tap(D(60, 60)); H.Drag(D(930, 770), D(670, 510)); var ball = d.Active; Check("flat: second object on top", ball.Obj3D?.Kind == "sphere" && d.Layers.IndexOf(ball) > d.Layers.IndexOf(o)); f = F(ball); H.Drag(At(f, Side.Left), Hand.Shifted(At(f, Side.Left), 0, -160)); Check("flat: pushed back in depth, the other one covers it", ball.Obj3D.Z < o.Obj3D.Z && ball.Obj3D.Z > 0 && DocScene.Pick(d, new SKPoint(697, 556)) == o, $"{ball.Obj3D.Z} {o.Obj3D.Z}"); Shot("62-behind", w);
        f = F(ball); var bp = H.P(At(f, Side.Right).X, At(f, Side.Right).Y); w.MouseMove(bp); w.MouseDown(bp, MB.Left); for (int i = 1; i < 8; i++) { w.MouseMove(new Point(bp.X, bp.Y + i * 9), RawInputModifiers.LeftMouseButton); Pump(0.02); } Shot("63-tilting", w); w.MouseUp(new Point(bp.X, bp.Y + 63), MB.Left);

        // a selection: rotate, stamp, put down
        DocOps.SetActive(d, d.Layers.First(l => l.Obj3D == null)); w.TSelect.Shape = SelShape.Rectangle; w.SelectTool(w.TSelect); H.Drag(D(900, 420), D(1240, 700)); Pump(0.1); var s0 = d.Sel.Bounds; var sr = new Rect(D(s0.Left, s0.Top), D(s0.Right, s0.Bottom)); Hover(new Point(sr.Center.X, sr.Y - 32)); Shot("64-selection", w);
        var st = new Point(sr.Right + 32, sr.Center.Y); int n0 = d.Layers.Count; H.Tap(st); Check("selection: stamp leaves a copy and keeps the piece", w.View.Tool == w.TMove && d.Active.FloatOf != null && d.Undo.UndoName == Loc.T("frame.stamp"), d.Undo.UndoName);
        H.Drag(new Point(sr.Center.X, sr.Center.Y), Hand.Shifted(sr.Center, -60, -90)); sr = new Rect(sr.X - 60, sr.Y - 90, sr.Width, sr.Height); H.Drag(new Point(sr.Center.X, sr.Y - 32), new Point(sr.Center.X + 60, sr.Y - 12)); Check("piece: the round button on top rotates", Math.Abs(d.Active.Xf.SkewY) > 0.1, d.Active.Xf.SkewY); Shot("65-piece", w);
        H.K(Key.Return); Pump(0.1); Check("piece: Enter puts it down", !FloatOps.HasFloat(d) && d.Layers.Count == n0, d.Layers.Count);

        // a picture and a text layer with the Move tool; a shape and a curve with their own tool
        var ph = DocOps.AddImage(d, SampleDocs.Picture(500, 340), "foto"); ph.Xf = DocOps.Mul(DocOps.T(150, 120), DocOps.Mul(SKMatrix.CreateRotationDegrees(-8), SKMatrix.CreateScale(0.7f, 0.7f))); w.SelectTool(w.TMove); v.InvalidateAll(); Pump(0.1); Hover(new Point(400, 60)); Shot("66-picture", w);
        w.TVec.Kind = "star"; w.SetColor(SKColor.Parse("#FFD23F")); w.SelectTool(w.TVec); w.Settings.ObjectsOnNewLayer = false; DocOps.SetActive(d, d.Layers.First(l => l.Name == "foto")); H.Drag(D(1150, 90), D(1420, 330)); Shot("67-shape", w); n0 = d.Layers.Count; var star = d.Active; f = F(star); H.Tap(new Point(f.X - 32, f.Center.Y)); Check("shape: the check mark draws it into its layer", d.Layers.Count == n0 - 1, d.Layers.Count);
        w.Settings.ObjectsOnNewLayer = true; w.TVec.Kind = "curve"; w.TVec.CurvePoints = 2; H.Drag(D(1000, 800), D(1450, 780)); Shot("68-curve", w);
        // close to the corner: the buttons stay reachable
        w.TObj.Kind = "torus"; w.SelectTool(w.TObj); H.Drag(D(10, 10), D(260, 260)); Shot("69-corner", w); w.SetDoc(Doc.Blank(900, 600, SKColors.White)); w.Settings.ObjectsOnNewLayer = true; w.SelectTool(w.TMove); DocOps.AddImage(w.Doc, SampleDocs.Picture(60, 40), "small"); w.Doc.Active.Xf = DocOps.T(420, 280); v.Fit(); v.InvalidateAll(); Pump(0.2); Shot("70-small", w);
    }

    /// <summary>What a 3D object promises, in the flat view: it stays an object, every picture is a finished one, nothing pulls it to a ground,
    /// each can be taken on its own with every tool, and a click never makes anything.</summary>
    static void RulesUi(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; w.SetDoc(Doc.Blank(1600, 1000, SKColors.White)); v.Fit(); Pump(0.3); var d = w.Doc; Point D(double x, double y) => v.DocToDip(new SKPoint((float)x, (float)y)); int Objs() => d.Layers.Count(l => l.Obj3D != null);
        SKBitmap See() { var b = Pix.New(v.PixelWidth, v.PixelHeight); using var c = new SKCanvas(b); v.DrawScene(c); return b; }
        static int Diff(SKBitmap a, SKBitmap b) { int n = 0; var x = a.GetPixelSpan(); var y = b.GetPixelSpan(); for (int i = 0; i < x.Length; i += 4) if (x[i] != y[i] || x[i + 1] != y[i + 1] || x[i + 2] != y[i + 2]) n++; return n; }
        w.SetColor(SKColor.Parse("#2F6FED")); w.TObj.Kind = "sphere"; w.SelectTool(w.TObj); int undo = d.Undo.CurrentId.GetHashCode(); H.Tap(D(700, 800)); Check("rules: a click on empty space makes nothing", Objs() == 0 && d.Undo.CurrentId.GetHashCode() == undo);
        H.Drag(D(100, 150), D(400, 450)); H.Drag(D(560, 150), D(860, 450)); H.Drag(D(1020, 150), D(1320, 450)); var o = d.Layers.Where(l => l.Obj3D != null).ToList(); Check("rules: three drags, three objects", o.Count == 3 && o.All(l => l.Obj3D.Kind == "sphere") && w.TObj.Chosen == o[2]); if (o.Count != 3) return; Shot("80-three", w);
        for (int i = 0; i < 3; i++) { var b = o[i].ContentDocBounds(); Check($"rules: object {i + 1} is where it was drawn, on nothing", Math.Abs(b.Left - (100 + 460 * i)) < 4 && Math.Abs(b.Bottom - 450) < 4, b); }
        using (var see = Render.Flatten(d)) Check("rules: no shadow and no ground beside the object", see.GetPixel(250, 470) == SKColors.White && see.GetPixel(420, 440) == SKColors.White && see.GetPixel(250, 990) == SKColors.White);
        H.Tap(D(700, 800)); Check("rules: a click beside them lets go and makes nothing", Objs() == 3 && w.TObj.Chosen == null); H.Tap(D(710, 300)); Check("rules: a click chooses the second", Objs() == 3 && w.TObj.Chosen == o[1]);
        var x0 = o.Select(l => l.Xf).ToArray(); H.Drag(D(710, 300), D(710, 560)); Check("rules: dragging moves only that one", Objs() == 3 && Math.Abs(o[1].Xf.TransY - x0[1].TransY - 260) < 3 && o[0].Xf.Equals(x0[0]) && o[2].Xf.Equals(x0[2]));

        // every picture during a drag is the finished one: the same without anything kept from before, and the same after letting go
        void Steady(string what, Func<Point> from, double dx, double dy)
        {
            var before = See(); var a = H.P(from().X, from().Y); w.MouseMove(a); w.MouseDown(a, MB.Left); Pump(0.03); var press = See(); int start = Diff(before, press), bad = 0, moved = 0; SKBitmap last = press;
            for (int i = 1; i <= 15; i++) { w.MouseMove(new Point(a.X + dx * i / 15, a.Y + dy * i / 15), RawInputModifiers.LeftMouseButton); Pump(0.01); var now = See(); DocScene.Forget(); using var fresh = See(); bad += Diff(now, fresh); if (Diff(last, now) > 0) moved++; last = now; }
            w.MouseUp(new Point(a.X + dx, a.Y + dy), MB.Left); Pump(0.3); using var end = See(); int jump = Diff(last, end); Check($"rules: {what}: every picture is the finished one", start == 0 && bad == 0 && jump == 0 && moved > (what == "depth" ? 0 : 8), $"start {start}, drag {bad}, release {jump}, steps {moved}");
        }
        w.TObj.Kind = "cube"; w.SetColor(SKColor.Parse("#F0476A")); H.Drag(D(1000, 560), D(1300, 860)); Steady("turning", () => w.TObj.Frame.ButtonAt(Side.Bottom), 90, 10); Steady("tilting", () => w.TObj.Frame.ButtonAt(Side.Right), 5, 80); Steady("rolling", () => w.TObj.Frame.ButtonAt(Side.Top), 70, 40); Steady("resizing", () => w.TObj.Frame.Handle(4), 60, 60); Steady("widening", () => w.TObj.Frame.Handle(3), 50, 0); Steady("moving", () => v.DocToDip(DocScene.Center(w.TObj.Chosen)), -90, -40); Steady("depth", () => w.TObj.Frame.ButtonAt(Side.Left), 0, 60); var cube = w.TObj.Chosen; H.K(Key.Delete); Pump(0.1);

        // a brush, back, the select and move tools, the file: still objects, each on its own
        w.SelectBrush(BrushKind.Brush); H.Drag(D(100, 900), D(500, 930)); Check("rules: a brush leaves the objects objects", Objs() == 3); w.SelectTool(w.TMove); H.Tap(D(1170, 300)); Check("rules: move tool: a click chooses the third", d.Active == o[2] && w.View.Tool == w.TMove); w.TSelect.Shape = SelShape.Rectangle; w.SelectTool(w.TSelect); H.Drag(D(250, 300), D(250, 420)); Check("rules: select tool: dragging moves the first", d.Active == o[0] && Math.Abs(o[0].Xf.TransY - x0[0].TransY - 120) < 3 && d.Sel == null); Shot("81-select-tool", w);
        H.Drag(D(560, 850), D(760, 960)); Check("rules: beside the objects the select tool selects", d.Sel != null && Objs() == 3); DocOps.Deselect(d); DocOps.FlattenAll(d); Check("rules: flattening leaves the objects", Objs() == 3); DocOps.SetActive(d, o[0]); Check("rules: merging down leaves the objects", !DocOps.MergeDown(d) && DocOps.MergeLayers(d, d.Layers.ToList()) == null && Objs() == 3);
        var file = Path.Combine(dir, "rules.painter"); var snap = FileIO.Snap(d, false); FileIO.SaveProject(snap, file); snap.Dispose(); using var was = Render.Flatten(d); var d2 = FileIO.LoadProject(file); using (var again = Render.Flatten(d2)) Check("rules: the opened project looks the same", Diff(was, again) == 0, Diff(was, again)); w.SetDoc(d2); d = d2; v.Fit(); Pump(0.3); var p = d.Layers.Where(l => l.Obj3D != null).ToList(); Check("rules: after opening there are three objects", p.Count == 3);
        p[2].Bmp = Pix.New(p[2].Obj3D.Size, p[2].Obj3D.Size); p[2].TouchAll(); snap = FileIO.Snap(d, false); FileIO.SaveProject(snap, file); snap.Dispose(); d2 = FileIO.LoadProject(file); Check("rules: an object is one whatever picture lies in the file", d2.Layers.Count(l => l.Obj3D != null) == 3); d2.DisposeAll();
        w.SelectTool(w.TMove); var y0 = p.Select(l => l.Xf).ToArray(); H.Drag(D(250, 420), D(450, 420)); Check("rules: after opening the first moves on its own", Math.Abs(p[0].Xf.TransX - y0[0].TransX - 200) < 3 && p[1].Xf.Equals(y0[1]) && p[2].Xf.Equals(y0[2]));

        // partly hidden: the front one under the pointer; the other one where it shows. Real depth, also through each other
        w.SetDoc(Doc.Blank(1600, 1000, SKColors.White)); d = w.Doc; v.Fit(); Pump(0.2); w.TObj.Kind = "sphere"; w.SelectTool(w.TObj); w.SetColor(SKColors.Red); H.Drag(D(300, 300), D(700, 700)); var red = d.Active; H.Tap(D(1400, 900)); w.SetColor(SKColors.Blue); H.Drag(D(1000, 300), D(1400, 700)); var blue = d.Active; H.Drag(D(1200, 500), D(750, 500)); H.Tap(D(1500, 900)); H.Tap(D(640, 500)); Check("rules: where two overlap, the front one is taken", w.TObj.Chosen == DocScene.Pick(d, new SKPoint(640, 500)) && w.TObj.Chosen != null, w.TObj.Chosen?.Obj3D.Color); H.Tap(D(1500, 900)); H.Tap(D(340, 500)); Check("rules: the one behind is taken where it shows", w.TObj.Chosen == red); H.Tap(D(900, 500)); Check("rules: and the other one", w.TObj.Chosen == blue);
        red.Obj3D = red.Obj3D with { Z = 300 }; blue.Obj3D = blue.Obj3D with { Z = 300 }; red.Version++; blue.Version++; using (var cut = Render.Flatten(d)) { SKColor l = cut.GetPixel(600, 500), r = cut.GetPixel(650, 500); Check("rules: at the same depth they go through each other", l.Red > l.Blue && r.Blue > r.Red, $"{l} {r}"); } v.InvalidateAll(); Pump(0.1); Shot("82-through", w);

        using (var m0 = Pix.New(600, 20)) { var row = Enumerable.Range(0, 90).Select(i => { var o9 = new Obj3DInfo("sphere", SKColors.Red, false, 0, 0, 0, 512) { Z = 100 }; return new Layer { Obj3D = o9, Xf = new SKMatrix(0.012f, 0, i * 6.5f, 0, 0.012f, 6, 0, 0, 1) }; }).ToList(); using (var c9 = new SKCanvas(m0)) DocScene.Draw(c9, row, SKMatrix.Identity); Check("rules: ninety objects in one line are all there", Enumerable.Range(0, 90).All(i => m0.GetPixel((int)(i * 6.5f + 3.1f), 9).Alpha > 200)); }

        // copy and paste gives an object; the layer list shows one row for all of them
        w.SelectTool(w.TMove); H.Tap(D(900, 500)); DocOps.Duplicate(d); Check("rules: a copy is an object", Objs() == 3 && d.Active.Obj3D != null); Check("rules: one row for the objects in the layer list", w.LayerList.Children.Count == d.Layers.Count(l => l.Obj3D == null) + 1, w.LayerList.Children.Count);

        // 2D shapes: a click makes nothing, a drag on a shape moves it
        w.SetDoc(Doc.Blank(1600, 1000, SKColors.White)); d = w.Doc; v.Fit(); Pump(0.2); w.Settings.ObjectsOnNewLayer = true; w.TVec.Kind = "rect"; w.SelectTool(w.TVec); H.Tap(D(300, 300)); Check("rules: 2D: a click makes nothing", d.Layers.All(l => l.Vec == null)); H.Drag(D(200, 200), D(500, 400)); H.Drag(D(800, 200), D(1100, 400)); var sh = d.Layers.Where(l => l.Vec != null).ToList(); Check("rules: 2D: two drags, two shapes", sh.Count == 2, sh.Count); var b0 = sh[0].DocBounds; H.Drag(D(350, 300), D(350, 600)); Check("rules: 2D: a drag on the first shape moves it", d.Layers.Count(l => l.Vec != null) == 2 && Math.Abs(sh[0].DocBounds.Top - b0.Top - 300) < 4, sh[0].DocBounds); H.Tap(D(1300, 800)); Check("rules: 2D: a click beside lets go and makes nothing", d.Layers.Count(l => l.Vec != null) == 2);
    }
}
#endif
