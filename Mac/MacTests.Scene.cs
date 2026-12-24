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
        /// <summary>Waits until the sharp picture is there.</summary>
        public void Sharp() => Pump(4, () => sc.IsSharp);
        public void Put(string kind, string col, float x, float z, double size) { w.SetColor(SKColor.Parse(col)); w.TObj.Kind = kind; sc.Arm(kind); var a = At(new Vector3(x, sc.Scene.Floor, z)); w.MouseMove(P(a.X, a.Y)); Pump(0.05); if (size == 0) Tap(a); else Drag(a, new Point(a.X + size, a.Y)); }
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

        // shapes from the panel onto the floor
        float fl = sc.Scene.Floor; Obj3DInfo O() => d.Active.Obj3D;
        H.Put("cube", "#F0476A", -350, 360, 0); Check("a click puts a shape on the floor", d.Layers.Count == 2 && O()?.Kind == "cube" && Math.Abs(H.C(d.Active).X + 350) < 60 && !float.IsNaN(O().Z) && O().Pitch == 0, O());
        var cube = d.Active; Check("it stands on the floor", Math.Abs(H.C(cube).Y + sc.Scene.Objects[0].Reach(Vector3.UnitY).lo - fl) < 1);
        w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 150, 480, 60); var ball = d.Active; H.Put("cone", "#3A86FF", 520, 300, 80); H.Put("torus", "#7A5CFF", -60, 800, 62); Check("four objects", d.Layers.Count == 5); H.Sharp(); Shot("43-objects", w);
        var top = H.Obj(cube); H.Put("pyramid", "#FFD23F", 0, 0, 0); H.K(Key.Z, Cmd); Pump(0.1); Check("undo takes the last shape away", d.Layers.Count == 5);
        sc.Arm("sphere"); var onTop = H.At(new Vector3(top.C.X, top.C.Y + top.Reach(Vector3.UnitY).hi, top.C.Z)); w.MouseMove(H.P(onTop.X, onTop.Y)); Pump(0.1); H.Tap(onTop); float want = top.C.Y + top.Reach(Vector3.UnitY).hi; var small = d.Active;
        Check("a shape can stand on another one", d.Layers.Count == 6 && Math.Abs(H.C(small).Y + H.Obj(small).Reach(Vector3.UnitY).lo - want) < 4, $"{H.C(small)} {want}"); H.K(Key.Delete); Pump(0.1); Check("Delete removes it", d.Layers.Count == 5);

        // choose and move along the depth arrow
        H.Tap(H.At(H.C(cube))); Check("a click chooses an object", d.Active == cube && sc.ChosenLayer == cube); H.Sharp(); Shot("44-handles", w);
        var c0 = H.C(cube); var xf0 = cube.Xf; var q = H.Button(cube, Side.Left); H.Drag(q, Hand.Shifted(q, 0, 60)); var c1 = H.C(cube);
        Check("the left button moves in depth only", c1.Z - c0.Z > 60 && Math.Abs(c1.X - c0.X) < 0.5 && Math.Abs(c1.Y - c0.Y) < 0.5, $"{c0} → {c1}"); Check("the flat picture stays where it is", Math.Abs(cube.Xf.TransX - xf0.TransX) < 1.5 && Math.Abs(cube.Xf.TransY - xf0.TransY) < 1.5); K2();
        // turn: spin, tilt, rotate; undo each
        void K2() { H.K(Key.Z, Cmd); Pump(0.05); } M3 R() => H.Obj(cube).R; bool Turned(M3 a, Vector3 keep) { var b = R(); return (b.Apply(a.ApplyT(keep)) - keep).Length() < 0.02f && (b.Apply(a.ApplyT(new Vector3(0.6f, 0.5f, 0.62f))) - new Vector3(0.6f, 0.5f, 0.62f)).Length() > 0.2f; }
        var r0 = R(); q = H.Button(cube, Side.Bottom); H.Drag(q, Hand.Shifted(q, 70, 0)); Check("the lower button spins it on the floor", Turned(r0, Vector3.UnitY) && Math.Abs(H.C(cube).Y - c0.Y) < 1.5, cube.Obj3D); K2();
        var right = M3.RotY(sc.Yaw).Apply(Vector3.UnitX); var back = M3.RotY(sc.Yaw).Apply(Vector3.UnitZ);
        q = H.Button(cube, Side.Right); H.Drag(q, Hand.Shifted(q, 0, 50)); Check("the right button tilts it, resting on the floor", Turned(r0, right) && Math.Abs(H.C(cube).Y + H.Obj(cube).Reach(Vector3.UnitY).lo - fl) < 1.5, cube.Obj3D); K2();
        q = H.Button(cube, Side.Top); H.Drag(q, Hand.Shifted(q, 60, 25)); Check("the upper button rotates it", Turned(r0, back)); K2(); Check("undo brings the pose back", (R().Apply(Vector3.UnitX) - r0.Apply(Vector3.UnitX)).Length() < 0.01f);
        // resize and widen; the opposite side stays
        var o0 = H.Obj(cube); var far = H.Square(cube, 7); q = H.Square(cube, 2); H.Drag(q, Hand.Shifted(q, 40, -40)); var o1 = H.Obj(cube); Check("a corner resizes, standing still", o1.S > o0.S * 1.1f && o1.St == Vector3.One && Math.Abs(o1.C.Y + o1.Reach(Vector3.UnitY).lo - fl) < 1.5, $"{o0.S} → {o1.S}"); K2();
        q = H.Square(cube, 3); var w0 = q.X - far.X; H.Drag(q, Hand.Shifted(q, 60, 0)); o1 = H.Obj(cube); Check("an edge widens it", o1.St != Vector3.One && Math.Abs(H.Square(cube, 3).X - H.Square(cube, 7).X - w0 - 60) < 8 && Math.Abs(H.Square(cube, 7).X - far.X) < 6 && Math.Abs(o1.C.Y + o1.Reach(Vector3.UnitY).lo - fl) < 1.5, $"{o1.St} {H.Square(cube, 7)} {far}"); H.Sharp(); Shot("45-widened", w); K2();
        q = H.Square(cube, 1); H.Drag(q, Hand.Shifted(q, 0, -50)); o1 = H.Obj(cube); Check("the upper edge makes it taller", o1.St.Y >= 0.999f && o1.St.X < 0.95f && Math.Abs(o1.C.Y + o1.Reach(Vector3.UnitY).lo - fl) < 1.5, o1.St); K2();
        // look at it while turning
        q = H.P(H.Button(cube, Side.Bottom).X, H.Button(cube, Side.Bottom).Y); w.MouseMove(q); Pump(0.2); H.Sharp(); Shot("45-hover", w); w.MouseDown(q, MB.Left); for (int i = 1; i < 8; i++) { w.MouseMove(new Point(q.X + i * 11, q.Y), RawInputModifiers.LeftMouseButton); Pump(0.02); } H.Sharp(); Shot("45-turning", w); w.MouseUp(new Point(q.X + 77, q.Y), MB.Left); K2();
        // dragging the body
        var b0 = H.C(ball); H.Drag(H.At(b0), Hand.Shifted(H.At(b0), 90, 0)); Check("dragging an object moves it", H.C(ball).X > b0.X + 40 && Math.Abs(H.C(ball).Y - b0.Y) < 6, $"{b0} → {H.C(ball)}");
    }

    /// <summary>Painting in the scene, the project file.</summary>
    static void SceneUi2(string dir)
    {
        var H = new Hand(dir); var w = H.w; var v = H.v; var sc = H.sc;
        var d = SceneSheet.Picture(); H.Open(d); w.TObj.Gloss = false; H.Put("cube", "#F0476A", -350, 360, 90); var cube = d.Active; w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 150, 480, 60); var ball = d.Active; H.Put("cone", "#3A86FF", 520, 300, 80); H.Put("torus", "#7A5CFF", -60, 800, 62);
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
        var d = SceneSheet.Picture(); H.Open(d); w.TObj.Gloss = false; H.Put("cube", "#F0476A", -350, 360, 90); var cube = d.Active; w.TObj.Gloss = true; H.Put("sphere", "#FFB020", 150, 480, 60); var ball = d.Active; H.Put("cone", "#3A86FF", 520, 300, 80); H.Put("torus", "#7A5CFF", -60, 800, 62);
        w.SelectTool(w.TObj); sc.LookFrom(-88, 6); Pump(1.3, () => !sc.Animating); H.Sharp(); Shot("47-side", w); sc.LookFrom(0, 88); Pump(1.3, () => !sc.Animating); H.Sharp(); Shot("48-top", w); sc.LookFrom(View3D.HomeYaw, View3D.HomePitch); Pump(1.3, () => !sc.Animating);
        w.Settings.LayerGap3D = 1; sc.Gap = 1; DocOps.AddImage(d, Pix.New(300, 200, SKColors.HotPink.WithAlpha(160)), "photo"); sc.Structure(); H.Sharp(); Shot("49-spread", w); sc.Gap = 0; w.Settings.LayerGap3D = 0; H.K(Key.Z, Cmd); sc.Structure(); Pump(0.1);
        using (var pic = sc.Picture()) { Pix.Save(pic, Path.Combine(dir, "view.png")); Check("the view as a picture", Math.Max(pic.Width, pic.Height) >= 2500); }

        // an older project: no depth stored, objects drawn over each other
        w.SetDoc(SampleDocs.All.First(s => s.name == "objects").make()); long id0 = w.Doc.Undo.CurrentId; v.Fit(); Pump(0.2); H.K(Key.D3); Pump(1.3, () => !sc.Animating); H.Sharp(); Check("objects of older projects stand in the scene", sc.Scene.Objects.Count == 8 && sc.Scene.Objects.All(o => o.C.Z + o.Reach(Vector3.UnitZ).lo > -1) && w.Doc.Layers.Where(l => l.Obj3D != null).All(l => float.IsNaN(l.Obj3D.Z)) && w.Doc.Undo.CurrentId == id0, $"{sc.Scene.Objects.Count} objects, {string.Join(' ', sc.Scene.Objects.Select(o => (int)(o.C.Z + o.Reach(Vector3.UnitZ).lo)))}"); Shot("51-older", w);
        w.SetDoc(Doc.Blank(8000, 6000, SKColors.White)); v.Fit(); Pump(0.2); var tm = System.Diagnostics.Stopwatch.StartNew(); H.K(Key.D3); Pump(1.5, () => !sc.Animating); double big = 0; for (int i = 0; i < 20; i++) { sc.Turn(2, 0); Pump(0.03); big = Math.Max(big, sc.LastMs); } w.SelectBrush(BrushKind.Airbrush); w.Settings.Sizes["Airbrush"] = 500; H.Drag(H.At(new Vector3(-2000, 1000, 0)), H.At(new Vector3(2000, -500, 0))); H.Sharp(); Check("a 48 megapixel canvas in 3D", w.Doc.Undo.CanUndo, $"slowest frame {big:0} ms at {sc.LastQuality:0.00}, sharp picture {sc.LastSharpMs:0} ms"); Shot("52-large", w);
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
        w.SetColor(SKColor.Parse("#3A86FF")); w.TObj.Kind = "sphere"; H.Tap(D(60, 60)); H.Drag(D(930, 770), D(670, 510)); var ball = d.Active; Check("flat: second object on top", ball.Obj3D?.Kind == "sphere" && d.Layers.IndexOf(ball) > d.Layers.IndexOf(o)); f = F(ball); H.Drag(At(f, Side.Left), Hand.Shifted(At(f, Side.Left), 0, -160)); Check("flat: pushed back in depth, the other one covers it", d.Layers.IndexOf(ball) < d.Layers.IndexOf(o) && ball.Obj3D.Z < o.Obj3D.Z && ball.Obj3D.Z > 0, $"{ball.Obj3D.Z} {o.Obj3D.Z}"); Shot("62-behind", w);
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
}
#endif
