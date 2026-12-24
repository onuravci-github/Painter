using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

/// <summary>
/// The 3D view: a real scene (Scene3D) with the canvas standing on a floor and every 3D object of the document in one space, seen through a
/// camera that turns, moves and zooms. Objects are placed, moved along all three axes, turned, resized and painted right here; every
/// change is written back to the object's layer, so the flat view and the file always show the same thing.
/// While something moves the picture is drawn at a lower resolution; a moment later the sharp one is made in the background.
/// </summary>
public sealed class View3D
{
    readonly CanvasView V;
    public bool Visible, Animating;
    float t, target;
    readonly Stopwatch sw = new();
    public event Action Exited, Picked;
    /// <summary>The choice of object or shape in the scene changed.</summary>
    public event Action Changed;

    // camera
    public const float HomeYaw = 30, HomePitch = 16;
    public float Yaw = HomeYaw, Pitch = HomePitch, ZoomMul = 1;
    Vector3 look;                                    // what the camera turns around
    float yawTo = float.NaN, pitchTo, zoomTo; Vector3 lookTo; // a button turns the camera there smoothly
    public float Gap;                                // distance between spread-out layers (0: all on the canvas)

    readonly Scene3D S = new();
    /// <summary>For the tests.</summary>
    internal Scene3D Scene => S;
    Doc doc; bool stale = true, flatsStale = true; SKRect flatDirty; readonly List<Layer> flatLayers = new();
    readonly Dictionary<Layer, float> depths = new(); // where objects without a stored depth stand

    public View3D(CanvasView v)
    {
        V = v; idle.Tick += (_, _) => { idle.Stop(); StartSharp(); };
    }

    public bool On => Visible && target > 0.5f;
    MainWindow Win => V.Win;
    static bool Down(ModifierKeys k) => Keyboard.Modifiers.HasFlag(k);

    // ---------------------------------------------------------------- in and out

    public void Enter()
    {
        if (V.Doc == null) return;
        Obj3DTool.KeepAll(V.Doc); // new objects stay objects here instead of melting into a flat layer
        stale = flatsStale = true; bool fresh = doc != V.Doc; Sync(); if (fresh) Home(); Visible = true; target = 1; Animating = true; sw.Restart(); yawTo = float.NaN;
        V.UpdateCursor(); V.Overlay?.InvalidateVisual();
        V.InvalidateAll();
    }

    public void Exit()
    {
        if (!Visible) return;
        Cancel(); Arm(null);
        target = 0; Animating = true; sw.Restart();
        V.Queue();
    }

    /// <summary>Leaves at once (another document was opened).</summary>
    public void Close()
    {
        Cancel(); Arm(null); StopSharp(); Visible = Animating = false; t = target = 0; doc = null; depths.Clear(); S.Trim(); FreeFlats();
        fast?.Dispose(); sharp?.Dispose(); fast = sharp = null;
    }

    public void Tick()
    {
        float dt = (float)sw.Elapsed.TotalSeconds; sw.Restart();
        if (t != target)
        {
            float step = Math.Min(dt, 0.05f) / 0.55f;
            t = target > t ? Math.Min(target, t + step) : Math.Max(target, t - step);
            if (t == 0) { var e = Exited; Close(); V.UpdateCursor(); V.InvalidateAll(); V.Overlay?.InvalidateVisual(); e?.Invoke(); return; }
        }
        if (!float.IsNaN(yawTo))
        {
            float k = 1 - MathF.Exp(-dt * 11); Yaw += (yawTo - Yaw) * k; Pitch += (pitchTo - Pitch) * k; ZoomMul += (zoomTo - ZoomMul) * k; look += (lookTo - look) * k;
            if (MathF.Abs(yawTo - Yaw) + MathF.Abs(pitchTo - Pitch) < 0.05f && (lookTo - look).Length() < S.Size * 0.0005f && MathF.Abs(zoomTo - ZoomMul) < 0.002f) { Yaw = yawTo; Pitch = pitchTo; ZoomMul = zoomTo; look = lookTo; yawTo = float.NaN; }
            frame++;
        }
        Animating = t != target || !float.IsNaN(yawTo);
    }

    void Home() { Yaw = HomeYaw; Pitch = HomePitch; look = HomeLook(); ZoomMul = ZoomFor(Yaw, Pitch, look); }
    Vector3 HomeLook()
    {
        // between the canvas and the things in front of it
        float z = 0; foreach (var o in S.Objects) z = MathF.Max(z, o.C.Z); return new Vector3(0, -(V.Doc?.H ?? 0) * 0.04f, MathF.Min(z * 0.35f, S.Size * 0.3f));
    }
    /// <summary>Turns the camera: front, side, top or the slanted view of the start.</summary>
    public void LookFrom(float yaw, float pitch)
    {
        float turns = MathF.Round((Yaw - yaw) / 360) * 360; yawTo = yaw + turns; pitchTo = pitch; lookTo = HomeLook(); zoomTo = ZoomFor(yawTo, pitch, lookTo); Animating = true; sw.Restart(); V.Queue();
    }

    /// <summary>The closest distance from which the canvas and all objects can be seen whole.</summary>
    float ZoomFor(float yaw, float pitch, Vector3 at)
    {
        float y0 = Yaw, p0 = Pitch, z0 = ZoomMul, t0 = t, z = 1; var l0 = look; int pw = V.PixelWidth, ph = V.PixelHeight; if (pw < 10) return 1; Yaw = yaw; Pitch = pitch; look = at; t = 1;
        for (; z > 0.3f; z *= 0.94f) { ZoomMul = z; var c = Cam(pw, ph); if (S.Objects.All(o => { var (p, d) = c.Project(o.C); float r = o.S * c.F / MathF.Max(d, 1); return d > o.S * 1.2f && p.X - r > 0 && p.X + r < pw - Inset * 0.9f && p.Y - r > 0 && p.Y + r < ph - 70 * V.Dpi; })) break; }
        (Yaw, Pitch, ZoomMul, look, t) = (y0, p0, z0, l0, t0); return z;
    }

    static float Ease(float x) => x < 0.5f ? 4 * x * x * x : 1 - MathF.Pow(-2 * x + 2, 3) / 2;
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>The camera now. At t = 0 it looks straight at the canvas from exactly where the flat view shows it, so entering flows out of the picture.</summary>
    internal SceneCam Cam(int pw, int ph)
    {
        float e = Ease(t), f = MathF.Max(pw, ph) * 1.25f, d0 = f / MathF.Max(V.Z, 0.001f);
        float room = pw - Inset, fit = MathF.Max(S.W * 1.3f / room, S.H * 1.6f / ph), d1 = f * fit / ZoomMul + S.Size * 0.18f;
        return SceneCam.Orbit(look * e, Yaw * e, Pitch * e, MathF.Exp(Lerp(MathF.Log(d0), MathF.Log(d1), e)), f, Lerp(V.Ox + S.W * V.Z / 2, room / 2, e), Lerp(V.Oy + S.H * V.Z / 2, ph / 2f, e));
    }
    /// <summary>Width covered by the layer list on the right.</summary>
    float Inset => (float)Math.Min(V.FitInsetRight * V.Dpi, V.PixelWidth * 0.3);
    SceneCam Cam() => Cam(V.PixelWidth, V.PixelHeight);

    // ---------------------------------------------------------------- document → scene

    /// <summary>Layers were added, removed, moved…</summary>
    public void Structure() { if (!Visible) return; stale = flatsStale = true; V.InvalidateAll(); }
    /// <summary>Pixels of the document changed inside r.</summary>
    public void Pixels(SKRect r)
    {
        if (!Visible) return;
        if (V.Doc.Layers.Any(l => l.Obj3D != null) && drag != Drag.PaintCanvas) stale = true;
        flatDirty = flatDirty.IsEmpty ? r : SKRect.Union(flatDirty, r); frame++; V.InvalidateAll();
    }

    readonly record struct Known(SKBitmap Bmp, SKMatrix Xf, Obj3DInfo Info, float Op, SceneObj O);
    readonly Dictionary<Layer, Known> known = new();

    /// <summary>The object of a layer: where it stands in the picture gives x, y, size and rotation; the depth is stored with it.</summary>
    static SceneObj FromLayer(Layer L)
    {
        var info = L.Obj3D; var (_, axf) = Obj3DTool.Adopt(L, ref info); var m = axf ?? L.Xf;
        var (A, s) = Axes(m); var c = m.MapPoint(info.Size / 2f, info.Size / 2f);
        return new SceneObj { L = L, Kind = info.Kind, St = info.St, Color = info.Color, Gloss = info.Gloss, Paint = info.Paint, Alpha = L.Opacity, R = A * M3.Euler(info.Yaw, info.Pitch, info.Roll), S = UnitPx * info.Size * s, C = new Vector3(c.X, c.Y, info.Z) };
    }
    /// <summary>An object's size compared to the side of its picture.</summary>
    const float UnitPx = 0.43f;

    /// <summary>Rotation (and mirroring) of a layer in the scene's axes, and its scale.</summary>
    static (M3 A, float s) Axes(SKMatrix m)
    {
        float s = MathF.Sqrt(MathF.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY)); if (!(s > 1e-5f)) return (M3.RotX(0), 1);
        var x = Vector2.Normalize(new Vector2(m.ScaleX, -m.SkewY)); var y = new Vector2(-m.SkewX, m.ScaleY); y -= x * Vector2.Dot(x, y); y = y.LengthSquared() > 1e-12f ? Vector2.Normalize(y) : new Vector2(-x.Y, x.X);
        return (new M3(x.X, y.X, 0, x.Y, y.Y, 0, 0, 0, 1), s);
    }

    void Sync()
    {
        var d = V.Doc;
        if (doc != d) { doc = d; depths.Clear(); known.Clear(); stale = flatsStale = true; }
        if (S.Dark != Theme.Current.Dark) { StopSharp(); S.Dark = Theme.Current.Dark; S.Changed(); frame++; }
       
        var st = Win?.Settings; if (st != null && (S.LX != st.LightX || S.LY != st.LightY)) { StopSharp(); S.LX = st.LightX; S.LY = st.LightY; S.Changed(); frame++; }
        if (S.W != d.W || S.H != d.H || S.Board != !d.Transparent || S.Paper != d.Paper) { StopSharp(); S.W = d.W; S.H = d.H; S.Board = !d.Transparent; S.Paper = d.Paper; S.Changed(); flatsStale = true; }
        if (stale && drag is Drag.None or Drag.Orbit or Drag.Pan or Drag.PaintCanvas)
        {
            stale = false; frame++; StopSharp(); S.Objects.Clear(); S.Changed();
            foreach (var L in d.Layers)
            {
                if (L.Obj3D == null || !L.Visible || L.Opacity <= 0.02f || L.EditHidden) continue;
                if (!known.TryGetValue(L, out var k) || k.Bmp != L.Bmp || !k.Xf.Equals(L.Xf) || k.Info != L.Obj3D || k.Op != L.Opacity) known[L] = k = new Known(L.Bmp, L.Xf, L.Obj3D, L.Opacity, FromLayer(L));
                var o = k.O.Clone(); o.C = new Vector3(o.C.X - d.W / 2f, d.H / 2f - o.C.Y, 0); o.C.Z = Depth(L, o); S.Objects.Add(o);
            }
            foreach (var L in known.Keys.Where(l => !d.Layers.Contains(l)).ToList()) known.Remove(L);
        }
        if (ghost != null && !S.Objects.Contains(ghost) && ghostOn) { StopSharp(); S.Objects.Add(ghost); S.Changed(); }
        var a = d.Active; chosen = Painting ? -1 : S.Objects.FindIndex(o => o == ghost ? false : o.L == a && a != dismissed);
        if (flatsStale) BuildFlats(); else if (!flatDirty.IsEmpty) UpdateFlats(flatDirty);
        flatDirty = SKRect.Empty;
    }

    /// <summary>Depth of an object that never got one: it touches the canvas, or stands in front of the objects drawn below it.</summary>
    float Depth(Layer L, SceneObj o)
    {
        if (!float.IsNaN(L.Obj3D.Z)) return L.Obj3D.Z;
        if (depths.TryGetValue(L, out var z)) return z;
        return depths[L] = InFront(o, S.Objects);
    }
    /// <summary>Depth at which a layer's object just touches the canvas.</summary>
    internal static float TouchDepth(Layer L) => -FromLayer(L).Reach(Vector3.UnitZ).lo;
    static float InFront(SceneObj o, List<SceneObj> below)
    {
        float lo = o.Reach(Vector3.UnitZ).lo, z = -lo;
        foreach (var q in below) { float dx = q.C.X - o.C.X, dy = q.C.Y - o.C.Y; if (MathF.Sqrt(dx * dx + dy * dy) < (q.S + o.S) * 0.8f) z = MathF.Max(z, q.C.Z + q.Reach(Vector3.UnitZ).hi - lo); }
        return z;
    }

    // ---------------------------------------------------------------- the flat pictures

    float texScale = 1;
    static bool Flat(Layer L) => L.Obj3D == null;

    void FreeFlats() { foreach (var f in S.Flats) foreach (var b in f.Mips) b.Dispose(); S.Flats.Clear(); flatLayers.Clear(); }

    void BuildFlats()
    {
        StopSharp(); FreeFlats(); flatsStale = false; frame++; var d = V.Doc; texScale = Math.Min(1, 2560f / Math.Max(d.W, d.H));
        int w = Math.Max(1, (int)MathF.Round(d.W * texScale)), h = Math.Max(1, (int)MathF.Round(d.H * texScale));
        SceneFlat New(float z, float a, Layer L)
        {
            var l = new List<SKBitmap> { Pix.New(w, h) }; while (Math.Min(l[^1].Width, l[^1].Height) > 4) l.Add(Pix.New((l[^1].Width + 1) / 2, (l[^1].Height + 1) / 2));
            var f = new SceneFlat { Mips = l.ToArray(), Z = z, Alpha = a }; S.Flats.Add(f); flatLayers.Add(L); return f;
        }
        New(0, 1, null); // the canvas: paper and, unless spread out, all flat layers
        if (Gap > 0.01f) { int i = 0; foreach (var L in d.Layers) if (Flat(L) && L.Visible && !L.IsBackground) New(++i * Gap * S.Size * 0.12f, L.Opacity, L); }
        UpdateFlats(new SKRect(0, 0, d.W, d.H));
    }

    void UpdateFlats(SKRect r)
    {
        var d = V.Doc; r.Intersect(new SKRect(0, 0, d.W, d.H)); if (r.IsEmpty || S.Flats.Count == 0) return;
        StopSharp(); frame++; var m = SKMatrix.CreateScale(S.Flats[0].Mips[0].Width / (float)d.W, S.Flats[0].Mips[0].Height / (float)d.H);
        var tr = SKRectI.Inflate(Pix.Out(m.MapRect(r)), 2, 2); using var p = new SKPaint();
        for (int i = 0; i < S.Flats.Count; i++)
        {
            var f = S.Flats[i]; var b = f.Mips[0]; var br = Pix.Clip(tr, b.Width, b.Height);
            using (var c = new SKCanvas(b))
            {
                c.ClipRect(Pix.F(br)); c.Clear(i == 0 && !d.Transparent ? d.Paper : SKColors.Transparent);
                foreach (var L in d.Layers) if (Flat(L) && (flatLayers[i] == L || (i == 0 && (S.Flats.Count == 1 || L.IsBackground)))) Render.DrawLayer(c, L, m, texScale, false, p, flatLayers[i] == L ? 1f : null);
            }
            for (int k = 1; k < f.Mips.Length; k++) { br = Pix.Clip(new SKRectI(br.Left >> 1, br.Top >> 1, (br.Right + 1) / 2 + 1, (br.Bottom + 1) / 2 + 1), f.Mips[k].Width, f.Mips[k].Height); Pix.Downsample(f.Mips[k - 1], 1, f.Mips[k], br); }
        }
    }

    // ---------------------------------------------------------------- drawing

    int frame, fastFrame = -1, sharpFrame = -1; SKBitmap fast, sharp; float quality = 1; Task job; CancellationTokenSource stop;
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromMilliseconds(140) };
    /// <summary>For measuring: duration of the last quick picture, its share of the full resolution, and duration of the last sharp one.</summary>
    public double LastMs, LastSharpMs; public float LastQuality => quality;
    /// <summary>The picture on the screen is the sharp one.</summary>
    internal bool IsSharp => !Animating && sharp != null && sharpFrame == frame;
    SceneCam drawn; int drawnW, drawnH;

    void StopSharp()
    {
        idle.Stop(); if (job == null) return;
        stop.Cancel(); try { job.Wait(); } catch { } job = null;
    }

    static bool Same(in SceneCam a, in SceneCam b) => a.Eye == b.Eye && a.Fwd == b.Fwd && a.Up == b.Up && a.F == b.F && a.Cx == b.Cx && a.Cy == b.Cy;

    public unsafe void Draw(SKCanvas c, int pw, int ph)
    {
        if (V.Doc == null) return;
        Sync(); var cam = Cam(pw, ph); float e = Ease(t);
        if (!Same(cam, drawn) || pw != drawnW || ph != drawnH) { frame++; drawn = cam; drawnW = pw; drawnH = ph; }
        if (sharp != null && sharpFrame == frame) c.DrawBitmap(sharp, 0, 0);
        else
        {
            if (fastFrame != frame || fast == null)
            {
                StopSharp(); int w = Math.Max(2, (int)(pw * quality)), h = Math.Max(2, (int)(ph * quality)); if (fast == null || fast.Width != w || fast.Height != h) { fast?.Dispose(); fast = Pix.New(w, h); }
                var tm = Stopwatch.StartNew(); S.Render((byte*)fast.GetPixels(), fast.RowBytes, w, h, cam.Scaled(w / (float)pw), 1, 1024); LastMs = tm.Elapsed.TotalMilliseconds;
                // keep it fluent on slower computers: fewer pixels while something moves
                quality = Math.Clamp(quality * MathF.Sqrt(Math.Clamp(15f / (float)Math.Max(1, LastMs), 0.5f, 1.25f)), 0.4f, 1); if (quality > 0.93f) quality = 1;
                fastFrame = frame; if (!Animating && t == 1) { idle.Stop(); idle.Start(); }
            }
            using var p = new SKPaint { FilterQuality = SKFilterQuality.Low }; c.DrawBitmap(fast, new SKRect(0, 0, pw, ph), p);
        }
        if (e < 0.35f) { using var over = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * (1 - e / 0.35f))) }; c.SaveLayer(over); V.DrawScene(c); c.Restore(); }
        if (On && t > 0.6f) DrawTools(c);
        V.Overlay?.InvalidateVisual(); // frame and buttons lie on top
    }

    unsafe void StartSharp()
    {
        if (!Visible || !On || Animating || V.PixelWidth < 2 || job != null) return;
        int w = V.PixelWidth, h = V.PixelHeight, fr = frame; var cam = drawn; stop = new CancellationTokenSource(); var tk = stop.Token;
        if (sharp == null || sharp.Width != w || sharp.Height != h) { sharp?.Dispose(); sharp = Pix.New(w, h); }
        var b = sharp; sharpFrame = -1; int ss = (long)w * h < 3_200_000 ? 3 : 2; var ui = Dispatcher.CurrentDispatcher;
        job = Task.Run(() =>
        {
            var tm = Stopwatch.StartNew(); bool ok = S.Render((byte*)b.GetPixels(), b.RowBytes, w, h, cam, ss, 3072, tk);
            if (ok) ui.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (tk.IsCancellationRequested || sharp != b) return; LastSharpMs = tm.Elapsed.TotalMilliseconds; job = null; sharpFrame = fr; V.InvalidateAll(); }));
        });
    }

    /// <summary>The scene as a picture for saving, without handles.</summary>
    public unsafe SKBitmap Picture(int longSide = 2560)
    {
        Sync(); StopSharp(); int pw = V.PixelWidth, ph = V.PixelHeight; float k = Math.Max(1, longSide / (float)Math.Max(pw, ph)); int w = (int)(pw * k), h = (int)(ph * k);
        bool g = ghost != null && S.Objects.Remove(ghost); if (g) S.Changed();
        var b = Pix.New(w, h); S.Render((byte*)b.GetPixels(), b.RowBytes, w, h, Cam(pw, ph).Scaled(k), 3, 4096); frame++; return b;
    }

    // ---------------------------------------------------------------- handles

    enum Drag { None, Orbit, Pan, Plane, Roll, Tilt, Spin, Depth, Size, Widen, Place, PaintObj, PaintCanvas }
    Drag drag, hover; int hoverPart = -1, part = -1; static readonly SKColor[] Axis = { SKColor.Parse("#F0475F"), SKColor.Parse("#35B26B"), SKColor.Parse("#3B82F6") };
    static readonly Vector3[] Ax = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
    SKPoint mouse; Layer dismissed; string pill;

    bool Painting => V.Tool is BrushTool or FillTool or PickTool;
    int chosen = -1, near = -1; // the object with the frame, the one under the pointer
    SceneObj Chosen => chosen >= 0 && chosen < S.Objects.Count ? S.Objects[chosen] : null;
    public Layer ChosenLayer => On ? Chosen?.L : null;

    /// <summary>The object's outline box on the screen (device pixels); empty if it reaches behind the camera.</summary>
    static SKRect BoxOf(SceneObj o, in SceneCam cam)
    {
        float x0 = float.MaxValue, y0 = x0, x1 = float.MinValue, y1 = x1;
        foreach (var q in Obj3DRender.Get(o.Kind, o.St).P) { var (p, z) = cam.Project(o.C + o.R.Apply(q) * o.S); if (z < 1) return SKRect.Empty; x0 = MathF.Min(x0, p.X); x1 = MathF.Max(x1, p.X); y0 = MathF.Min(y0, p.Y); y1 = MathF.Max(y1, p.Y); }
        return new SKRect(x0, y0, x1, y1);
    }
    Point Dip(SKPoint p) => new(p.X / V.Dpi, p.Y / V.Dpi);

    /// <summary>The same frame as in the flat view, around the chosen object.</summary>
    internal HandleFrame Frame(SceneObj o)
    {
        var b = BoxOf(o, Cam()); if (b.IsEmpty) return null; float pad = 7 * (float)V.Dpi; b.Inflate(pad, pad);
        return Obj3DTool.Buttons3D(new HandleFrame(V, Dip(new SKPoint(b.Left, b.Top)), Dip(new SKPoint(b.Right, b.Top)), Dip(new SKPoint(b.Right, b.Bottom)), Dip(new SKPoint(b.Left, b.Bottom))));
    }

    /// <summary>What is under the pointer: a round button, a square handle, or nothing.</summary>
    (Drag d, int part) HandleAt(SKPoint m)
    {
        var o = Chosen; if (o == null || !On || Frame(o) is not HandleFrame f) return (Drag.None, -1); int h = f.Hit(Dip(m)); if (h < 0) return (Drag.None, -1);
        if (h < HandleFrame.Button) return (h % 2 == 0 ? Drag.Size : Drag.Widen, h);
        return ((Side)(h - HandleFrame.Button) switch { Side.Top => Drag.Roll, Side.Right => Drag.Tilt, Side.Bottom => Drag.Spin, _ => Drag.Depth }, h);
    }

    /// <summary>Frame, buttons, the ring while turning, and the text next to the pointer.</summary>
    public void Overlay(DrawingContext dc)
    {
        if (!On || t < 0.6f) return; var o = Chosen;
        if (!pressed && !Painting && armed == null && near >= 0 && near != chosen && near < S.Objects.Count && Frame(S.Objects[near]) is HandleFrame hf) { hf.Buttons.Clear(); hf.Draw(dc, -1, HandleFrame.Button); }
        if (o != null && !Painting && armed == null && drag is not (Drag.Orbit or Drag.Pan or Drag.Place) && Frame(o) is HandleFrame f)
        {
            bool held = pressed && moved && drag != Drag.Plane; if (pressed && drag == Drag.Plane) f.Buttons.Clear();
            if (held && drag is Drag.Roll or Drag.Tilt or Drag.Spin) { var cam = Cam(); var eye = Vector3.Normalize(cam.Eye - o.C); var (ax, sign) = TurnAxis(); Obj3DTool.TurnRing(dc, q => Dip(cam.Project(o.C + Turned(q) * o.S).p), sign, turned, q => Vector3.Dot(Turned(q), eye) > -0.02f); Vector3 Turned(Vector3 q) => camBasis.Apply(q); }
            f.Draw(dc, pressed || !V.HoverIn ? -1 : hoverPart, held ? part : -1, held ? pill : null);
        }
        if (pill != null && drag is Drag.Plane or Drag.Place) OverlayView.Pill(dc, V, pill, new Point(mouse.X / V.Dpi + 20, mouse.Y / V.Dpi + 34));
    }

    // turning works in the directions as they are seen: x to the right, y up, z towards the viewer (level with the floor)
    M3 camBasis = M3.RotY(0); float turned;
    /// <summary>The axis of the button that is held: in the world, and in the viewer's directions.</summary>
    (Vector3 world, Vector3 view) TurnAxis() { var a = drag == Drag.Spin ? Vector3.UnitY : drag == Drag.Tilt ? Vector3.UnitX : Vector3.UnitZ; return (camBasis.Apply(a), a); }

    void DrawTools(SKCanvas c)
    {
        var cam = Cam(); float k = (float)V.Dpi; Compass(c, cam, k);
        if (V.Tool is BrushTool bt && V.HoverIn && drag is not (Drag.Orbit or Drag.Pan)) BrushRing(c, cam, bt.Size / 2, k);
    }

    /// <summary>Small axes in the corner: which way is which.</summary>
    void Compass(SKCanvas c, in SceneCam cam, float k)
    {
        var m = new SKPoint(46 * k, V.PixelHeight - 46 * k); float r = 25 * k; using var s = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f * k, StrokeCap = SKStrokeCap.Round }; using var f = new SKPaint { IsAntialias = true };
        f.Color = S.Dark ? new SKColor(255, 255, 255, 20) : new SKColor(30, 40, 70, 16); c.DrawCircle(m, r * 1.42f, f);
        var cm = cam; foreach (int i in new[] { 0, 1, 2 }.OrderByDescending(i => Vector3.Dot(Ax[i], cm.Fwd)))
        {
            var e = new SKPoint(m.X + Vector3.Dot(Ax[i], cam.Right) * r, m.Y - Vector3.Dot(Ax[i], cam.Up) * r); s.Color = Axis[i]; c.DrawLine(m, e, s); f.Color = Axis[i]; c.DrawCircle(e, 6.4f * k, f);
            using var tp = new SKPaint { IsAntialias = true, TextSize = 9.5f * k, Typeface = U.Face, Color = SKColors.White, TextAlign = SKTextAlign.Center, FakeBoldText = true }; c.DrawText("XYZ".Substring(i, 1), e.X, e.Y + 3.4f * k, tp);
        }
    }

    /// <summary>The brush as a ring lying on the surface under the pointer.</summary>
    void BrushRing(SKCanvas c, in SceneCam cam, float r, float k)
    {
        var h = S.Pick(cam, mouse.X, mouse.Y); if (h.Floor || h.Depth == float.MaxValue) return;
        var n = Vector3.Normalize(h.Obj >= 0 ? S.Objects[h.Obj].R.Apply(h.N) : h.N); var u = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY, n)); var v = Vector3.Cross(n, u);
        using var path = new SKPath(); for (int i = 0; i < 64; i++) { float a = i * MathF.PI / 32; var p = cam.Project(h.P + (u * MathF.Cos(a) + v * MathF.Sin(a)) * r).p; if (i == 0) path.MoveTo(p); else path.LineTo(p); }
        path.Close(); using var s = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = SKColors.White.WithAlpha(190), StrokeWidth = 3 * k }; c.DrawPath(path, s); s.Color = new SKColor(20, 22, 28, 220); s.StrokeWidth = 1.1f * k; c.DrawPath(path, s);
    }

    // ---------------------------------------------------------------- placing shapes

    string armed; SceneObj ghost; bool ghostOn;
    /// <summary>The shape that the next click puts into the scene (null: none).</summary>
    public string Armed => armed;
    public void Arm(string kind)
    {
        if (ghost != null && S.Objects.Remove(ghost)) { StopSharp(); S.Changed(); frame++; }
        armed = kind; ghost = null; ghostOn = false; if (kind == null) { V.UpdateCursor(); return; }
        ghost = new SceneObj { Kind = kind, Color = Win.Color.WithAlpha(255), Gloss = Win.TObj.Gloss, S = S.Size * 0.12f, R = M3.Euler(Obj3DRender.DefaultPose(kind).yaw, 0, 0) };
        V.UpdateCursor(); V.InvalidateAll();
    }

    /// <summary>Stands the object on whatever is under the pointer: the floor, the canvas or another object.</summary>
    bool PutUnder(SceneObj o, SKPoint m)
    {
        var h = S.Pick(Cam(), m.X, m.Y, S.Objects.IndexOf(o)); if (h.Depth == float.MaxValue) return false;
        var n = h.Obj >= 0 ? Vector3.Normalize(S.Objects[h.Obj].R.Apply(h.N)) : h.N; if (h.Obj >= 0 && n.Y > 0.6f) n = Vector3.UnitY;
        o.C = h.P - n * o.Reach(n).lo; o.C.Y = MathF.Max(o.C.Y, S.Floor - o.Reach(Vector3.UnitY).lo); return true;
    }

    // ---------------------------------------------------------------- mouse

    SKPoint down; bool pressed, moved, wasChosen; float yaw0, pitch0; Vector3 look0; SceneObj obj, obj0; Vector3 grab, planeN; float ang0; SKRect box0; bool stood; SceneCam cam0; Stroke st; Obj3DRender.SurfaceStroke surf; Layer surfL; MouseButton button;

    public Cursor Cursor => drag == Drag.Pan ? Cursors.SizeAll : armed != null ? Cursors.Cross : V.Tool is BrushTool or FillTool or PickTool ? Cursors.Cross : hover == Drag.Plane ? Cursors.SizeAll : hoverPart >= 0 && Chosen is SceneObj co && Frame(co) is HandleFrame hf ? hf.CursorFor(hoverPart) : Cursors.Arrow;

    Vector3? OnPlane(SKPoint m, Vector3 p, Vector3 n) { var c = Cam(); var d = c.Ray(m.X, m.Y); float q = Vector3.Dot(d, n); if (MathF.Abs(q) < 1e-4f) return null; float s = Vector3.Dot(p - c.Eye, n) / q; return s > 0 && s < S.Size * 40 ? c.Eye + d * s : null; }
    public void MouseDown(SKPoint dev, int clicks, MouseButton btn, bool shift)
    {
        if (!On || pressed) return;
        pressed = true; moved = false; down = mouse = dev; button = btn; yaw0 = Yaw; pitch0 = Pitch; look0 = look; yawTo = float.NaN; pill = null; Sync();
        if (btn == MouseButton.Middle) { drag = shift ? Drag.Pan : Drag.Orbit; return; }
        if (btn != MouseButton.Left || V.SpaceDown) { drag = Drag.Pan; V.UpdateCursor(); return; }
        if (armed != null)
        {
            if (!ghostOn || !PutUnder(ghost, dev)) { drag = Drag.Orbit; return; }
            drag = Drag.Place; obj = ghost; obj0 = ghost.Clone(); return;
        }
        var h = S.Pick(Cam(), dev.X, dev.Y);
        if (Painting) { PaintDown(h); return; }
        wasChosen = Chosen != null; var (g, gp) = HandleAt(dev); part = gp; if (g == Drag.None && h.Obj >= 0) g = Drag.Plane;
        if (g == Drag.None) { drag = Drag.Orbit; return; }
        if (g == Drag.Plane) { dismissed = null; var L = S.Objects[h.Obj].L; if (doc.Active != L) { DocOps.SetActive(doc, L); Picked?.Invoke(); } chosen = h.Obj; Changed?.Invoke(); }
        obj = Chosen; if (obj == null) { drag = Drag.Orbit; return; }
        obj0 = obj.Clone(); drag = g; cam0 = Cam(); turned = 0; box0 = BoxOf(obj, cam0); camBasis = M3.RotY(Yaw); stood = Stands(obj); ang0 = PointerAngle(dev);
        switch (g)
        {
            case Drag.Plane:
                // seen from above things slide over the floor, seen from the side they move up and down too (Shift: the other way round)
                planeN = Pitch > 38 != shift ? Vector3.UnitY : Vector3.Normalize(new Vector3(MathF.Sin(Yaw * MathF.PI / 180), 0, MathF.Cos(Yaw * MathF.PI / 180))); grab = OnPlane(dev, h.Obj >= 0 ? h.P : obj.C, planeN) ?? obj.C; planeP = grab; break;
        }
        V.InvalidateAll();
    }
    Vector3 planeP;

    /// <summary>Angle of the pointer around the middle of the frame (degrees, clockwise on the screen).</summary>
    float PointerAngle(SKPoint m) => MathF.Atan2(m.Y - box0.MidY, m.X - box0.MidX) * 180 / MathF.PI;
    bool Stands(SceneObj o) => MathF.Abs(o.C.Y + o.Reach(Vector3.UnitY).lo - S.Floor) < S.Size * 0.004f;
    /// <summary>What stood on the floor before the drag stays on it, whatever its new shape or pose.</summary>
    void KeepFoot() { if (stood) obj.C.Y = S.Floor - obj.Reach(Vector3.UnitY).lo; }

    public void MouseMove(SKPoint dev, bool held)
    {
        mouse = dev;
        if (!On) return;
        if (!pressed)
        {
            Sync();
            if (armed != null) { bool was = ghostOn; ghostOn = PutUnder(ghost, dev); if (ghostOn || was) { StopSharp(); if (!ghostOn) S.Objects.Remove(ghost); S.Changed(); frame++; V.InvalidateAll(); } return; }
            var (g, gp) = Painting ? (Drag.None, -1) : HandleAt(dev); int over = g == Drag.None && !Painting ? S.Pick(Cam(), dev.X, dev.Y).Obj : -1; if (over >= 0) g = Drag.Plane; if (over != near) { near = over; V.Overlay?.InvalidateVisual(); }
            if (g != hover || gp != hoverPart) { hover = g; hoverPart = gp; V.UpdateCursor(); V.InvalidateAll(); } else if (V.Tool is BrushTool) V.InvalidateAll();
            return;
        }
        if (!held) { MouseUp(dev, button); return; }
        float k = (float)V.Dpi, dx = (dev.X - down.X) / k, dy = (dev.Y - down.Y) / k;
        if (!moved && Math.Abs(dx) + Math.Abs(dy) < 3 && drag is not (Drag.PaintCanvas or Drag.PaintObj)) return;
        moved = true; if (obj != null && drag != Drag.PaintObj) { StopSharp(); S.Changed(); frame++; }
        bool snap = Win?.Settings.Magnet != false && !Down(ModifierKeys.Alt); var cam = Cam(); float close = obj == null ? 0 : 9 * k * cam.Project(obj.C).z / cam.F;
        switch (drag)
        {
            case Drag.Orbit: Yaw = yaw0 - dx * 0.35f; Pitch = Math.Clamp(pitch0 + dy * 0.3f, -3, 89); break;
            case Drag.Pan: { var c0 = Cam(); float w = (c0.Eye - look).Length() / c0.F * k; look = look0 - c0.Right * (dx * w) + c0.Up * (dy * w); float m = S.Size * 3; look = Vector3.Clamp(look, new Vector3(-m), new Vector3(m)); break; }
            case Drag.Plane: if (OnPlane(dev, planeP, planeN) is Vector3 p) { var v = p - grab; float max = S.Size * 4; if (v.Length() < max) obj.C = obj0.C + v; if (snap) Settle(close); } pill = Where(obj); break;
            case Drag.Roll or Drag.Tilt or Drag.Spin:
            {
                float a = drag == Drag.Spin ? dx * Obj3DTool.TurnSpeed : drag == Drag.Tilt ? dy * Obj3DTool.TurnSpeed : -(PointerAngle(dev) - ang0); while (drag == Drag.Roll && a > 180) a -= 360; while (drag == Drag.Roll && a < -180) a += 360;
                turned = HandleFrame.Snap(a, Down(ModifierKeys.Shift), snap); obj.R = (M3.Axis(TurnAxis().world, turned) * obj0.R).Orthonormal(); obj.C = obj0.C; KeepFoot(); pill = $"{MathF.Round(drag == Drag.Roll ? -turned : turned)}°"; break;
            }
            case Drag.Depth:
            {
                // follows the pointer along the depth direction as it is seen; down is always nearer
                float px = cam.F / cam.Project(obj0.C).z; var z1 = new SKPoint(Vector3.Dot(Vector3.UnitZ, cam.Right), -Vector3.Dot(Vector3.UnitZ, cam.Up)); float seen = z1.Length; var dir = new SKPoint(z1.X, z1.Y + 0.5f); float dl = MathF.Max(dir.Length, 0.2f);
                float s = (dx * dir.X + dy * dir.Y) / dl * k / px / Math.Clamp(seen, 0.45f, 1); obj.C = obj0.C + Vector3.UnitZ * Math.Clamp(s, -S.Size * 4, S.Size * 4); if (snap) Settle(close * 0.6f); pill = Where(obj); break;
            }
            case Drag.Size or Drag.Widen: { Reshape(dev); pill = $"{MathF.Round(obj.S / Obj3DRender.Span(obj.Kind, obj.St) / (obj0.S / Obj3DRender.Span(obj0.Kind, obj0.St)) * 100)}%"; if (drag == Drag.Widen) { var b = BoxOf(obj, cam0); pill = $"{MathF.Round((part is 3 or 7 ? b.Width / box0.Width : b.Height / box0.Height) * 100)}%"; } break; }
            case Drag.Place: { float s = MathF.Sqrt(dx * dx + dy * dy) * k * cam.Project(obj0.C).z / cam.F; obj.S = Math.Clamp(s, S.Size * 0.02f, S.Size * 1.2f); PutUnder(obj, down); break; }
            case Drag.PaintCanvas or Drag.PaintObj: PaintMove(dev); break;
        }
        V.InvalidateAll();
    }

    /// <summary>Drags a square handle: a corner changes the size, an edge widens the object along the one of its own axes that points that way.
    /// The opposite corner or edge stays where it is seen.</summary>
    void Reshape(SKPoint dev)
    {
        int i = part, op = (i + 4) % 8; float mx = dev.X - down.X, my = dev.Y - down.Y; bool across = i is 3 or 7; var h = Handles.At(box0, i); var an = Handles.At(box0, op); obj.C = obj0.C;
        if (drag == Drag.Size)
        {
            float vx = h.X - an.X, vy = h.Y - an.Y, f = ((vx + mx) * vx + (vy + my) * vy) / MathF.Max(1, vx * vx + vy * vy); obj.S = Math.Clamp(obj0.S * f, S.Size * 0.012f, S.Size * 1.5f);
        }
        else
        {
            var view = across ? cam0.Right : cam0.Up; int ax = Obj3DRender.AxisAlong(obj0.R, view); float unit = obj0.S / Obj3DRender.Span(obj0.Kind, obj0.St), len = across ? box0.Width : box0.Height, want = MathF.Max(len * 0.05f + 2, len + (across ? mx : my) * (i is 1 or 7 ? -1 : 1));
            var t = obj0.Clone(); void Set(float f) { t.St = Obj3DRender.Widen(obj0.St, ax, f); t.S = unit * Obj3DRender.Span(t.Kind, t.St); }
            float f = Obj3DRender.Solve(want, q => { Set(q); if (t.S > S.Size * 2) return float.MaxValue; float a = float.MaxValue, b = float.MinValue; foreach (var p in Obj3DRender.Get(t.Kind).P) { var (s, _) = cam0.Project(t.C + t.R.Apply(p * t.St) * unit); float v = across ? s.X : s.Y; a = MathF.Min(a, v); b = MathF.Max(b, v); } return b - a; });
            Set(f); var st = t.St; obj.St = st / MathF.Max(st.X, MathF.Max(st.Y, st.Z)); obj.S = t.S;
        }
        for (int n = 0; n < 2; n++)
        {
            var b = BoxOf(obj, cam0); if (b.IsEmpty) break; var a = Handles.At(b, op); float w = cam0.Project(obj.C).z / cam0.F; obj.C += cam0.Right * ((an.X - a.X) * w) - cam0.Up * ((an.Y - a.Y) * w); KeepFoot();
        }
    }

    /// <summary>Magnet: rests on the floor or against the canvas when it is close.</summary>
    void Settle(float near)
    {
        float y = S.Floor - obj.Reach(Vector3.UnitY).lo; if (MathF.Abs(obj.C.Y - y) < near && drag != Drag.Depth) obj.C.Y = y;
        float z = -obj.Reach(Vector3.UnitZ).lo; if (MathF.Abs(obj.C.Z - z) < near ) obj.C.Z = z;
    }
    string Where(SceneObj o) => Loc.F("view.depth_pill", MathF.Round(o.C.Z + o.Reach(Vector3.UnitZ).lo), MathF.Round(o.C.Y + o.Reach(Vector3.UnitY).lo - S.Floor));

    public void MouseUp(SKPoint dev, MouseButton btn)
    {
        if (!pressed || btn != button) return;
        pressed = false; mouse = dev; pill = null; var d = drag; drag = Drag.None; var o = obj; obj = null;
        switch (d)
        {
            case Drag.Orbit when !moved && btn == MouseButton.Left && !Painting && wasChosen: dismissed = doc.Active; stale = true; Changed?.Invoke(); break;
            case Drag.Place: AddToDoc(o); break;
            case Drag.PaintCanvas or Drag.PaintObj: PaintEnd(); break;
            case >= Drag.Plane and <= Drag.Widen when moved && o != null: Commit(o, d is Drag.Roll or Drag.Tilt or Drag.Spin ? Loc.T("otool.rotate") : d is Drag.Size or Drag.Widen ? Loc.T("xform.resize") : d == Drag.Depth ? Loc.T("frame.depth") : Loc.T("view.move_3d"), true); break;
        }
        (hover, hoverPart) = !Painting && On ? HandleAt(dev) : (Drag.None, -1); part = -1; V.UpdateCursor(); V.InvalidateAll();
    }

    /// <summary>Esc, a lost mouse button, leaving the view: whatever is under way is undone (paint already on the surface stays).</summary>
    public bool Cancel()
    {
        if (!pressed) return false;
        var d = drag; pressed = false; drag = Drag.None; pill = null; obj = null;
        if (d is Drag.PaintCanvas or Drag.PaintObj) PaintEnd(); else if (d == Drag.Orbit) { Yaw = yaw0; Pitch = pitch0; } else if (d == Drag.Pan) look = look0; else stale = true;
        if (d == Drag.Place) Arm(null); V.UpdateCursor(); V.InvalidateAll(); return true;
    }
    /// <summary>Esc: first ends a drag, then puts the shape away, then lets go of the object. False if there was nothing to do.</summary>
    public bool Escape()
    {
        if (Cancel()) return true;
        if (armed != null) { Arm(null); Changed?.Invoke(); return true; }
        if (ChosenLayer != null && !Painting) { dismissed = doc.Active; frame++; V.InvalidateAll(); Changed?.Invoke(); return true; }
        return false;
    }

    public void Wheel(int delta) => Zoom(MathF.Pow(1.0014f, delta));
    /// <summary>Zooms towards the pointer.</summary>
    public void Zoom(float by)
    {
        if (!On) return; yawTo = float.NaN; var h = S.Pick(Cam(), mouse.X, mouse.Y); float z0 = ZoomMul; ZoomMul = Math.Clamp(ZoomMul * by, 0.25f, 14f);
        if (h.Depth < S.Size * 8 && ZoomMul > z0) look += (h.P - look) * (1 - z0 / ZoomMul) * 0.8f; V.InvalidateAll();
    }
    /// <summary>Two fingers on a trackpad turn the scene.</summary>
    public void Turn(float dx, float dy) { if (!On || pressed) return; yawTo = float.NaN; Yaw -= dx; Pitch = Math.Clamp(Pitch + dy, -3, 89); V.InvalidateAll(); }

    // ---------------------------------------------------------------- scene → document

    /// <summary>Writes an object back to its layer: position, size and rotation go into the layer, the depth into the object's data. One undo step.</summary>
    void Commit(SceneObj o, string name, bool depthMoved)
    {
        var L = o.L; if (L?.Obj3D == null || !doc.Layers.Contains(L)) { stale = true; return; }
        var before = doc.Capture(); var info = L.Obj3D; var (painted, axf) = Obj3DTool.Adopt(L, ref info); if (painted) Win?.Toast(Obj3DTool.PaintedMsg);
        var (A, _) = Axes(axf ?? L.Xf); var (yaw, pitch, roll) = (new M3(A.A, A.D, A.G, A.B, A.E, A.H, A.C, A.F, A.I) * o.R).Orthonormal().ToEuler();
        int n = PicSide(o.S); info = info with { Yaw = yaw, Pitch = pitch, Roll = roll, Size = n, Z = o.C.Z, St = o.St, Paint = o.Paint, Color = o.Color, Gloss = o.Gloss };
        float s = o.S / (UnitPx * n); L.Bmp = Obj3DTool.Mine(Obj3DRender.Render(info)); L.Obj3D = info;
        L.Xf = DocOps.Mul(new SKMatrix(A.A * s, -A.B * s, o.C.X + doc.W / 2f, -A.D * s, A.E * s, doc.H / 2f - o.C.Y, 0, 0, 1), DocOps.T(-n / 2f, -n / 2f)); L.TouchAll();
        KeepDepths(); if (depthMoved) Reorder(doc); stale = true; DocOps.Commit(doc, name, before);
    }
    static int PicSide(float s) => (int)Math.Clamp(MathF.Round(s / UnitPx), 16, Obj3DTool.MaxRender);

    /// <summary>From now on every object has a depth of its own (so moving one never shifts another).</summary>
    void KeepDepths() { foreach (var q in S.Objects) if (q.L?.Obj3D != null && float.IsNaN(q.L.Obj3D.Z)) q.L.Obj3D = q.L.Obj3D with { Z = q.C.Z }; }

    /// <summary>Flat view: gives every object a depth of its own before one of them is moved in depth. before: the document as it was.</summary>
    internal static void GiveDepths(Doc d, out DocState before)
    {
        before = d.Capture(); var done = new List<SceneObj>();
        foreach (var L in d.Layers)
        {
            if (L.Obj3D == null) continue; var o = FromLayer(L);
            if (float.IsNaN(L.Obj3D.Z)) { o.C.Z = InFront(o, done); L.Obj3D = L.Obj3D with { Z = o.C.Z }; }
            done.Add(o);
        }
    }

    /// <summary>The flat view shows nearer objects on top: the object layers are put in order of depth; what stands behind the canvas goes to the bottom.</summary>
    internal static void Reorder(Doc doc)
    {
        var L = doc.Layers; var objs = L.Where(l => l.Obj3D != null && !float.IsNaN(l.Obj3D.Z)).OrderBy(l => l.Obj3D.Z).ToList(); var back = objs.Where(l => l.Obj3D.Z < 0).ToList(); var front = objs.Where(l => l.Obj3D.Z >= 0).ToList();
        int firstFlat = L.FindIndex(l => l.Obj3D == null); var wasBack = front.Where(l => firstFlat >= 0 && L.IndexOf(l) < firstFlat && firstFlat > 0).ToHashSet();
        foreach (var l in back) L.Remove(l); L.InsertRange(0, back); foreach (var l in wasBack) { L.Remove(l); L.Add(l); }
        var slots = L.Select((l, i) => (l, i)).Where(q => front.Contains(q.l)).Select(q => q.i).ToList(); for (int i = 0; i < slots.Count; i++) L[slots[i]] = front[i];
    }

    /// <summary>A shape from the panel becomes an object layer.</summary>
    void AddToDoc(SceneObj o)
    {
        var before = doc.Capture(); int n = PicSide(o.S); var (yaw, pitch, roll) = o.R.ToEuler(); var st = Win.Settings;
        var info = new Obj3DInfo(o.Kind, o.Color, o.Gloss, yaw, pitch, roll, n, null, st.LightX, st.LightY) { Z = o.C.Z }; float s = o.S / (UnitPx * n);
        var L = new Layer { Name = Obj3DRender.Name(o.Kind), Bmp = Obj3DTool.Mine(Obj3DRender.Render(info)), Obj3D = info, Xf = DocOps.Mul(DocOps.T(o.C.X + doc.W / 2f, doc.H / 2f - o.C.Y), DocOps.Mul(SKMatrix.CreateScale(s, s), DocOps.T(-n / 2f, -n / 2f))) };
        S.Objects.Remove(o); Arm(null); doc.Layers.Add(L); doc.Active = L; dismissed = null; KeepDepths(); Reorder(doc); stale = true; DocOps.Commit(doc, Loc.T("otool.shape"), before); Changed?.Invoke();
    }

    /// <summary>Puts the chosen object upright on the floor.</summary>
    public void Stand()
    {
        Sync(); var o = Chosen; if (o == null) return; var (yaw, pitch, roll) = o.R.ToEuler(); o = o.Clone(); o.R = MathF.Abs(pitch) < 0.6f && MathF.Abs(roll) < 0.6f ? o.R : M3.Euler(yaw, 0, 0); o.C.Y = S.Floor - o.Reach(Vector3.UnitY).lo; Commit(o, Loc.T("view.stand"), false);
    }
    /// <summary>A layer was picked in the list: its object gets the handles.</summary>
    public void Choose() { dismissed = null; frame++; Sync(); V.InvalidateAll(); Changed?.Invoke(); }
    /// <summary>Is something chosen that can be put on the floor?</summary>
    public bool HasChosen => ChosenLayer != null;

    // ---------------------------------------------------------------- painting in the scene

    void PaintDown(Scene3D.Hit h)
    {
        if (V.Tool is PickTool || (Down(ModifierKeys.Alt) && V.Tool is not FillTool))
        {
            if (h.Obj >= 0) Win.SetColor(S.Objects[h.Obj].Color); else if (h.Canvas) Win.PickColorAt(new SKPoint(h.P.X + doc.W / 2f, doc.H / 2f - h.P.Y)); drag = Drag.Orbit; if (V.Tool is PickTool) Win.AfterPick(); return;
        }
        if (h.Obj < 0 && !h.Canvas) { drag = Drag.Orbit; return; } // beside everything: turn the scene
        var bt = V.Tool as BrushTool;
        if (h.Obj >= 0)
        {
            var o = S.Objects[h.Obj];
            if (bt == null) { drag = Drag.Orbit; moved = false; DocOps.SetActive(doc, o.L); Obj3DTool.Restyle(doc, o.L, Win.Color, o.Gloss, merge: false); return; }
            if (bt.Kind == BrushKind.Blender) { Win.Toast(Loc.T("tool.blender_flat")); drag = Drag.Orbit; return; }
            float sharpEdge = Obj3DPaint.Hardness(bt.Kind); drag = Drag.PaintObj; obj = o; surfL = o.L;
            surf = new Obj3DRender.SurfaceStroke(o.Kind, o.St, o.Paint, Win.Color, bt.Opacity, sharpEdge, bt.Kind == BrushKind.Eraser, bt.Size / 2 / o.S); PaintMove(mouse); V.InvalidateAll(); return;
        }
        var L = Doc.PlainTarget(doc); if (L == null) { Win.Toast(Loc.T("tool.no_layer_draw")); drag = Drag.Orbit; return; }
        if (!L.Visible) { Win.Toast(Loc.T("tool.layer_hidden_eye")); drag = Drag.Orbit; return; }
        DocOps.SetActive(doc, L); int fi = flatLayers.IndexOf(L); paintZ = fi > 0 ? S.Flats[fi].Z : 0; if (CanvasPoint(mouse) is not SKPoint q) { drag = Drag.Orbit; return; }
        if (bt == null) { drag = Drag.Orbit; DocOps.Fill(doc, q, Win.Color, Win.Settings.FillTol, Win.Settings.FillAll); return; }
        drag = Drag.PaintCanvas; st = Stroke.Begin(doc, bt.Kind, Win.Color, bt.Size, bt.Opacity); st.Add(q);
    }
    float paintZ;
    SKPoint? CanvasPoint(SKPoint m) => OnPlane(m, new Vector3(0, 0, paintZ), Vector3.UnitZ) is Vector3 p ? new SKPoint(p.X + doc.W / 2f, doc.H / 2f - p.Y) : null;

    void PaintMove(SKPoint m)
    {
        if (st != null) { if (CanvasPoint(m) is SKPoint q && Math.Abs(q.X) < doc.W * 4f && Math.Abs(q.Y) < doc.H * 4f) st.Add(q); return; }
        if (surf == null || obj == null) return;
        var h = S.Pick(Cam(), m.X, m.Y); int me = S.Objects.IndexOf(obj); if (h.Obj != me) { surf.Lift(); return; }
        surf.Add(h.Local, h.N); if (surf.Tex != obj.Paint) { StopSharp(); obj.Paint = surf.Tex; S.Painted(obj); frame++; }
    }

    void PaintEnd()
    {
        if (st != null) { st.End(); st = null; }
        if (surf != null)
        {
            var s = surf; var L = surfL; surf = null; surfL = null; var o = S.Objects.FirstOrDefault(q => q.L == L);
            if (s.Any && o != null) { DocOps.SetActive(doc, L); Commit(o, (V.Tool as BrushTool)?.Kind == BrushKind.Eraser ? Loc.T("otool.erase") : Loc.T("otool.paint"), false); }
        }
        obj = null;
    }
}
