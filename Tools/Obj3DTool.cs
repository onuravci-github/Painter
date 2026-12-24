using Vector3 = System.Numerics.Vector3;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>
/// 3D objects in the flat view, the way Paint 3D does it. A click never makes anything: on an object it chooses it, beside the objects it lets go.
/// Press and drag beside the objects makes a new one, growing with the drag; a drag that starts on an object moves it. Around the chosen object
/// stands the frame (HandleFrame): corners resize, edges widen, the round buttons turn, tilt, spin and move it in depth.
/// The same handling serves the select and move tools (Grab, Drag, Drop), so every object can be taken at any time, one by one.
/// The object itself changes with every mouse move and is drawn from its shape each time: there is no preview and nothing to finish.
/// </summary>
public sealed class Obj3DTool : Tool
{
    public override string Id => "3d";
    public string Kind = "cube";
    public bool Gloss;

    enum Part { None, Body, Free, Roll, Tilt, Turn, Depth, Handle }
    enum Mode { None, Press, Create, Hold }  // Press: pressed beside the objects, nothing has happened yet; Hold: something of an object is held
    Mode mode; Part held, hover; int handle; // handle: square handle 0..7
    Layer L; DocState before; bool moved;
    Point downDip; SKPoint downDoc; SKMatrix xf0; Obj3DInfo o0; M3 rot0, rot; SKRect box0; float zNear, turned; double ang0; Point lastDip;
    Layer near;                              // the object under the pointer
    Cursor cur = Cursors.Cross;

    /// <summary>How far the pointer moves before a press becomes a drag (the system's setting).</summary>
    public static double DragDistance =>
#if MAC
        4;
#else
        Math.Max(3, SystemParameters.MinimumHorizontalDragDistance);
#endif
    /// <summary>Degrees per DIP on the round buttons.</summary>
    internal const float TurnSpeed = 0.6f;

    public override bool HoverOverlay => true;
    public override Cursor Cursor => cur;
    public override void Activate() { near = null; hover = Part.None; cur = Cursors.Cross; }
    public override void Deactivate() { if (mode != Mode.None) Up(new ToolInput { Doc = downDoc, Dip = lastDip }); near = null; }

    /// <summary>The object with the frame: the active layer, if it is an object that can be seen.</summary>
    public Layer Chosen => D?.Active is Layer a && DocScene.Shown(a) ? a : null;
    public bool Holding => mode is Mode.Hold or Mode.Create;

    /// <summary>Lets go of the object: the drawing layer below becomes the active one, so a brush draws on the canvas.</summary>
    public void LetGo() { if (Chosen == null) return; if (Doc.PlainTarget(D) is Layer p) DocOps.SetActive(D, p); V.Overlay.InvalidateVisual(); }

    // ---------------- mouse: also called by the select and move tools ----------------

    /// <summary>Takes what is under the pointer: a handle of the chosen object, or the nearest object there (and chooses it). False: there is none.</summary>
    public bool Grab(ToolInput p)
    {
        var a = Chosen; var g = a != null ? At(a, p.Dip) : Part.None; var l = g != Part.None ? a : DocScene.Pick(D, p.Doc, (float)(3 / Math.Max(1e-4, V.DipPerDoc))); if (l == null && a != null && Shown(a).Contains(p.Dip)) l = a; if (l == null) return false; // (inside its frame the chosen object can be held too)
        if (g == Part.None) g = p.Ctrl ? Part.Free : Part.Body; Begin(l, g, p); return true;
    }

    void Begin(Layer l, Part g, ToolInput p)
    {
        if (D.Active != l) DocOps.SetActive(D, l);
        L = l; held = hover = g; mode = Mode.Hold; moved = false; downDip = lastDip = p.Dip; downDoc = p.Doc; before = D.Capture(); xf0 = l.Xf; o0 = l.Obj3D; rot0 = rot = M3.Euler(o0.Yaw, o0.Pitch, o0.Roll); box0 = DocScene.Box(l); zNear = DocScene.Touch(l); turned = 0; ang0 = Angle(p.Dip);
        V.Overlay.InvalidateVisual();
    }

    /// <summary>The pointer moved while something is held.</summary>
    public void Drag(ToolInput p)
    {
        if (mode != Mode.Hold || L == null) return;
        if (!moved && Dist(p.Dip, downDip) < (held is Part.Body or Part.Free ? DragDistance : 1.5)) return;
        moved = true; var old = L.DocBounds; bool soft = W.Settings.Magnet && !p.Alt;
        switch (held)
        {
            case Part.Body:
            {
                // whole screen pixels: the object slides without its edges shimmering
                float dx = p.Doc.X - downDoc.X, dy = p.Doc.Y - downDoc.Y; if (p.Shift) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }
                L.Xf = DocOps.Mul(DocOps.T(MathF.Round(dx * V.Z) / V.Z, MathF.Round(dy * V.Z) / V.Z), xf0); break;
            }
            case Part.Depth: L.Obj3D = o0 with { Z = Math.Clamp(o0.Z + (float)((p.Dip.Y - downDip.Y) / V.DipPerDoc * 1.5), MathF.Min(o0.Z, zNear), 6 * Math.Max(D.W, D.H)) }; break;
            case Part.Handle: if (handle % 2 == 0) Resize(p.Doc); else Widen(p.Doc); break;
            default:
            {
                var (dx, dy, side) = Local(L, (float)(p.Dip.X - downDip.X), (float)(p.Dip.Y - downDip.Y));
                if (held == Part.Turn) { turned = HandleFrame.Snap(dx * TurnSpeed, p.Shift, soft); rot = M3.RotY(turned) * rot0; }
                else if (held == Part.Tilt) { turned = HandleFrame.Snap(dy * TurnSpeed, p.Shift, soft); rot = M3.RotX(turned) * rot0; }
                else if (held == Part.Roll) { float a = (float)(Angle(p.Dip) - ang0); while (a > 180) a -= 360; while (a < -180) a += 360; turned = HandleFrame.Snap(a, p.Shift, soft); rot = M3.RotZ(-turned * side) * rot0; }
                else { float k = 180f / Math.Max(80, 2 * DocScene.Radius(L) * (float)V.DipPerDoc); var (fx, fy, _) = Local(L, (float)(p.Dip.X - lastDip.X), (float)(p.Dip.Y - lastDip.Y)); rot = M3.RotY(fx * k) * M3.RotX(fy * k) * rot; }
                rot = rot.Orthonormal(); var (yaw, pitch, roll) = rot.ToEuler(); L.Obj3D = o0 with { Yaw = yaw, Pitch = pitch, Roll = roll }; break;
            }
        }
        lastDip = p.Dip; Changed(old);
    }

    void Changed(SKRect old) { L.Version++; var r = SKRect.Union(old, L.DocBounds); r.Inflate(2, 2); V.InvalidateDocRect(r); V.Overlay.InvalidateVisual(); }

    /// <summary>The button was let go: what is on the screen is already the result, it only becomes one undo step.</summary>
    public void Drop()
    {
        var l = L; var g = held; bool did = mode == Mode.Hold && moved && l != null && (!l.Xf.Equals(xf0) || l.Obj3D != o0); var b = before; mode = Mode.None; L = null; before = null; held = Part.None; moved = false; if (l == null) return;
        if (did) { if (l.Obj3D != o0) DocScene.Refresh(l); l.TouchAll(); DocOps.Commit(D, g switch { Part.Body => Loc.T("xform.move"), Part.Handle => Loc.T("xform.resize"), Part.Depth => Loc.T("frame.depth"), _ => Loc.T("otool.rotate") }, b); }
        V.Overlay.InvalidateVisual();
    }

    /// <summary>Esc: back to how it was before the drag.</summary>
    public bool CancelDrag()
    {
        if (mode == Mode.None) return false; var b = before; bool back = mode == Mode.Create || (mode == Mode.Hold && moved); mode = Mode.None; L = null; before = null; held = Part.None; moved = false;
        if (back && b != null) { D.Restore(b); V.InvalidateAll(); } V.Overlay.InvalidateVisual(); return true;
    }

    /// <summary>The pointer moves without a button: marks what it would take. Returns the pointer's shape, null if there is no object.</summary>
    public Cursor Over(ToolInput p)
    {
        var a = Chosen; int h0 = handle; var g = a != null ? At(a, p.Dip) : Part.None; var n = g != Part.None ? a : DocScene.Pick(D, p.Doc, (float)(3 / Math.Max(1e-4, V.DipPerDoc)));
        if (n == null && a != null && Shown(a).Contains(p.Dip)) n = a;
        if (g == Part.None && n != null && n == a) g = Part.Body;
        if (g != hover || n != near || (g == Part.Handle && h0 != handle)) { hover = g; near = n; V.Overlay.InvalidateVisual(); }
        return n == null ? null : g == Part.Handle ? Shown(a).CursorFor(handle) : g is Part.Roll or Part.Tilt or Part.Turn or Part.Depth ? Cursors.Hand : p.Ctrl ? RotateCursor(V.Dpi) : Cursors.SizeAll;
    }

    // ---------------- the shape tool ----------------

    public override void Down(ToolInput p)
    {
        if (p.Alt) { W.PickColorAt(p.Doc); return; }
        downDip = lastDip = p.Dip; downDoc = p.Doc; if (Grab(p)) { SetCursor(Cursors.SizeAll); return; }
        mode = Mode.Press; moved = false;
    }

    public override void Move(ToolInput p)
    {
        if (mode == Mode.None || !p.Left) { if (mode == Mode.None) SetCursor(Over(p) ?? Cursors.Cross); return; }
        if (mode == Mode.Hold) { Drag(p); return; }
        if (mode == Mode.Press) { if (Dist(p.Dip, downDip) < DragDistance) return; Create(); }
        // from the pressed corner to the pointer
        var old = L.DocBounds; float dx = p.Doc.X - downDoc.X, dy = p.Doc.Y - downDoc.Y, s = Math.Max(2, Math.Max(Math.Abs(dx), Math.Abs(dy))), k = s / (box0.Width > box0.Height ? box0.Width : box0.Height);
        float x = downDoc.X + (dx < 0 ? -s : 0) + (s - box0.Width * k) / 2, y = downDoc.Y + (dy < 0 ? -s : 0) + (s - box0.Height * k) / 2;
        L.Xf = new SKMatrix(k, 0, x - box0.Left * k, 0, k, y - box0.Top * k, 0, 0, 1); L.Obj3D = L.Obj3D with { Z = DocScene.InFront(D, L) }; lastDip = p.Dip; Changed(old);
    }

    void Create()
    {
        before = D.Capture(); mode = Mode.Create; var (yaw, pitch, roll) = Obj3DRender.DefaultPose(Kind); var o = new Obj3DInfo(Kind, W.Color.WithAlpha(255), Gloss, yaw, pitch, roll, DocScene.Side, null, W.Settings.LightX, W.Settings.LightY) { Z = 0 };
        L = new Layer { Name = Obj3DRender.Name(Kind), Obj3D = o, Bmp = Obj3DRender.Render(o), Xf = SKMatrix.CreateScale(0.01f, 0.01f) }; L.Xf = DocOps.Mul(DocOps.T(downDoc.X, downDoc.Y), L.Xf); box0 = DocScene.Box(L); D.Layers.Insert(DocScene.IndexForObject(D), L); D.Active = L;
    }

    public override void Up(ToolInput p)
    {
        if (mode == Mode.Press) { mode = Mode.None; LetGo(); }
        else if (mode == Mode.Create) { var b = before; mode = Mode.None; L = null; before = null; DocOps.Commit(D, Loc.T("otool.shape"), b); }
        else if (mode == Mode.Hold) Drop();
        SetCursor(Over(p) ?? Cursors.Cross); V.Overlay.InvalidateVisual();
    }

    void SetCursor(Cursor c) { if (c != cur) { cur = c; V.UpdateCursor(); } }

    public override bool Key(Key k, ModifierKeys m)
    {
        if (k == System.Windows.Input.Key.Escape) { if (CancelDrag()) return true; if (Chosen != null) { LetGo(); return true; } return false; }
        return mode == Mode.None && Nudge(k, m);
    }
    /// <summary>Arrow keys move the chosen object.</summary>
    public bool Nudge(Key k, ModifierKeys m)
    {
        var l = Chosen; if (l == null) return false; float s = m.HasFlag(ModifierKeys.Shift) ? 10 : 1, dx = k == System.Windows.Input.Key.Left ? -s : k == System.Windows.Input.Key.Right ? s : 0, dy = k == System.Windows.Input.Key.Up ? -s : k == System.Windows.Input.Key.Down ? s : 0; if (dx == 0 && dy == 0) return false;
        DocOps.SetProp(D, Loc.T("xform.nudge"), () => l.Xf = DocOps.Mul(DocOps.T(dx, dy), l.Xf)); return true;
    }

    // ---------------- resizing ----------------

    /// <summary>A corner: the opposite corner of the frame stays.</summary>
    void Resize(SKPoint doc)
    {
        var fix = xf0.MapPoint(Handles.At(box0, (handle + 4) % 8)); var v = xf0.MapPoint(Handles.At(box0, handle)) - fix; var q = doc - downDoc + v; float s = Math.Clamp((q.X * v.X + q.Y * v.Y) / Math.Max(1e-3f, v.X * v.X + v.Y * v.Y), 0.01f, 200);
        float side = o0.Size * L.Scale; L.Xf = DocOps.Mul(DocOps.Mul(DocOps.T(fix.X, fix.Y), DocOps.Mul(SKMatrix.CreateScale(s, s), DocOps.T(-fix.X, -fix.Y))), xf0);
        KeepTouch();
    }
    /// <summary>What lay on the canvas still does after it became larger or flatter.</summary>
    void KeepTouch() { if (MathF.Abs(o0.Z - zNear) < 0.5f + zNear * 0.002f) L.Obj3D = L.Obj3D with { Z = DocScene.Touch(L) }; }

    /// <summary>An edge: the object gets wider (or flatter) along the one of its axes that points that way; the opposite edge stays.</summary>
    void Widen(SKPoint doc)
    {
        if (!xf0.TryInvert(out var inv)) return;
        bool across = handle is 3 or 7, low = handle is 1 or 7; var d = inv.MapPoint(doc) - inv.MapPoint(downDoc); float N = o0.Size, len0 = across ? box0.Width : box0.Height, want = MathF.Max(len0 * 0.05f + 2, len0 + (across ? d.X : d.Y) * (low ? -1 : 1));
        int ax = Obj3DRender.AxisAlong(rot0, across ? Vector3.UnitX : Vector3.UnitY); float span0 = Obj3DRender.Span(o0.Kind, o0.St);
        (SKRect e, float n, Vector3 st) At(float f) { var st = Obj3DRender.Widen(o0.St, ax, f); return (Obj3DRender.Extent(o0.Kind, st, rot0), N * Obj3DRender.Span(o0.Kind, st) / span0, st); }
        float k = Obj3DRender.Solve(want, f => { var (q, m, _) = At(f); return (across ? q.Width : q.Height) * m; }); var (e, n, s) = At(k);
        float cx = across ? low ? box0.Right - (e.Right - 0.5f) * n : box0.Left - (e.Left - 0.5f) * n : box0.MidX - (e.MidX - 0.5f) * n, cy = !across ? low ? box0.Bottom - (e.Bottom - 0.5f) * n : box0.Top - (e.Top - 0.5f) * n : box0.MidY - (e.MidY - 0.5f) * n;
        L.Obj3D = o0 with { St = s / MathF.Max(s.X, MathF.Max(s.Y, s.Z)) }; L.Xf = DocOps.Mul(xf0, DocOps.Mul(DocOps.T(cx - n / 2, cy - n / 2), SKMatrix.CreateScale(n / N, n / N))); KeepTouch();
    }

    // ---------------- frame ----------------

    double Angle(Point dip) { var c = V.DocToDip(DocScene.Center(L)); return Math.Atan2(dip.Y - c.Y, dip.X - c.X) * 180 / Math.PI; }

    /// <summary>A direction on the screen in the layer's own axes (the layer may be turned or mirrored).</summary>
    static (float dx, float dy, float sign) Local(Layer l, float dx, float dy)
    {
        var m = l.Xf; float det = m.ScaleX * m.ScaleY - m.SkewX * m.SkewY; if (MathF.Abs(det) < 1e-12f) return (dx, dy, 1);
        float lx = (m.ScaleY * dx - m.SkewX * dy) / det, ly = (-m.SkewY * dx + m.ScaleX * dy) / det, len = MathF.Sqrt(dx * dx + dy * dy), ll = MathF.Sqrt(lx * lx + ly * ly); return ll < 1e-8f ? (dx, dy, MathF.Sign(det)) : (lx * len / ll, ly * len / ll, MathF.Sign(det));
    }

    HandleFrame Shown(Layer l)
    {
        var b = DocScene.Box(l); float pad = (float)(7 / Math.Max(1e-4, l.Scale * V.DipPerDoc)); b.Inflate(pad, pad); Point P(int i) => V.DocToDip(l.Xf.MapPoint(Handles.At(b, i))); return Buttons3D(new HandleFrame(V, P(0), P(2), P(4), P(6)));
    }
    /// <summary>The four round buttons of a 3D object, on the sides where Paint 3D has them.</summary>
    internal static HandleFrame Buttons3D(HandleFrame f) => f.With(Side.Top, "f_rotate", Loc.T("frame.roll")).With(Side.Right, "f_tilt", Loc.T("frame.tilt")).With(Side.Bottom, "f_turn", Loc.T("frame.turn")).With(Side.Left, "f_depth", Loc.T("frame.depth_tip"));
    /// <summary>For the tests: the frame of the chosen object.</summary>
    internal HandleFrame Frame => Chosen is Layer l ? Shown(l) : null;

    Part At(Layer l, Point dip)
    {
        int h = Shown(l).Hit(dip); if (h >= HandleFrame.Button) return (Side)(h - HandleFrame.Button) switch { Side.Top => Part.Roll, Side.Right => Part.Tilt, Side.Bottom => Part.Turn, _ => Part.Depth };
        if (h >= 0) { handle = h; return Part.Handle; } return Part.None;
    }
    int Index(Part g) => g switch { Part.Roll => HandleFrame.Of(Side.Top), Part.Tilt => HandleFrame.Of(Side.Right), Part.Turn => HandleFrame.Of(Side.Bottom), Part.Depth => HandleFrame.Of(Side.Left), Part.Handle => handle, _ => -1 };

    public override void Overlay(DrawingContext dc) => ShowFrame(dc);

    /// <summary>The frame of the chosen object, a thin one around the object under the pointer; while turning, a ring with the angle.</summary>
    public void ShowFrame(DrawingContext dc)
    {
        if (mode == Mode.None && V.HoverIn && near != null && near != Chosen && D.Layers.Contains(near) && DocScene.Shown(near)) { var h = Shown(near); h.Buttons.Clear(); h.Draw(dc, -1, HandleFrame.Button); }
        var l = Chosen; if (l == null) return; bool drag = mode == Mode.Hold && moved; string txt = null; var f = Shown(l);
        if (mode == Mode.Create || (drag && held is Part.Body or Part.Free)) f.Buttons.Clear();
        else if (drag) txt = held switch { Part.Handle => $"{Math.Round(DocScene.Box(l).Width * l.Scale)} × {Math.Round(DocScene.Box(l).Height * l.Scale)} px", Part.Depth => Loc.F("frame.depth_pill", Math.Round(l.Obj3D.Z)), _ => $"{Math.Round(turned)}°" };
        if (drag && held is Part.Turn or Part.Tilt or Part.Roll)
        {
            float s = l.Obj3D.Size; Point P(Vector3 q) { var (fx, fy) = Obj3DRender.ProjectFrac(q); return V.DocToDip(l.Xf.MapPoint(new SKPoint(s / 2 + fx * s, s / 2 + fy * s))); }
            TurnRing(dc, P, held == Part.Turn ? Vector3.UnitY : held == Part.Tilt ? Vector3.UnitX : Vector3.UnitZ, turned * (held == Part.Roll ? -1 : 1), q => q.Z >= -0.02f);
        }
        f.Draw(dc, mode != Mode.None || !V.HoverIn ? -1 : Index(hover), drag ? Index(held) : -1, txt);
    }

    /// <summary>A ring around an axis: pale all the way round, bright over the angle turned so far. proj: point around the object's center
    /// (unit sphere) → screen; front: is that side towards the viewer?</summary>
    internal static void TurnRing(DrawingContext dc, Func<Vector3, Point> proj, Vector3 axis, float deg, Func<Vector3, bool> front)
    {
        // it starts in front (or on top for the axis that looks at us)
        var u = axis.Z > 0.9f ? Vector3.UnitY : Vector3.UnitZ; u = Vector3.Normalize(u - axis * Vector3.Dot(u, axis)); var v = Vector3.Cross(axis, u); const float r = 1.04f;
        Point At(float a) => proj((u * MathF.Cos(a) + v * MathF.Sin(a)) * r); bool F(float a) => front((u * MathF.Cos(a) + v * MathF.Sin(a)) * r);
        StreamGeometry Arc(float a0, float a1, bool? want)
        {
            var g = new StreamGeometry(); int n = Math.Max(2, (int)(MathF.Abs(a1 - a0) / 0.06f));
            using (var x = g.Open()) { bool open = false; for (int i = 0; i <= n; i++) { float a = a0 + (a1 - a0) * i / n; if (want != null && F(a) != want) { open = false; continue; } if (!open) x.BeginFigure(At(a), false, false); else x.LineTo(At(a), true, true); open = true; } }
            g.Freeze(); return g;
        }
        var acc = ((SolidColorBrush)OverlayView.Accent).Color; Pen P(byte al, double w) => new(new SolidColorBrush(Color.FromArgb(al, acc.R, acc.G, acc.B)), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var white = new Pen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, P(90, 1.2), Arc(0, MathF.PI * 2, false)); var fr = Arc(0, MathF.PI * 2, true); dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), 4), fr); dc.DrawGeometry(null, P(170, 1.6), fr);
        float t = deg * MathF.PI / 180; if (MathF.Abs(t) > 0.01f) { var g = Arc(0, t, null); dc.DrawGeometry(null, white, g); dc.DrawGeometry(null, P(255, 3), g); }
        dc.DrawEllipse(Brushes.White, P(255, 2), At(0), 3.4, 3.4); dc.DrawEllipse(OverlayView.Accent, new Pen(Brushes.White, 1.6), At(t), 5.4, 5.4);
    }

    // ---------------- color / material / light ----------------

    static long lastStyleId; static readonly WeakReference<Layer> lastStyleL = new(null); static readonly WeakReference<Doc> lastStyleD = new(null);
    static DateTime lastStyleT;

    /// <summary>Changes the object's color/material (undoable). Consecutive changes while dragging the color merge into a single step.</summary>
    public static void Restyle(Doc d, Layer L, SKColor color, bool gloss, bool merge = true)
    {
        if (L?.Obj3D == null) return; color = color.WithAlpha(255); if (L.Obj3D.Color == color && L.Obj3D.Gloss == gloss) return;
        if (merge && lastStyleL.TryGetTarget(out var pl) && pl == L && lastStyleD.TryGetTarget(out var pd) && pd == d && d.Undo.CurrentId == lastStyleId && lastStyleId != 0 && (DateTime.Now - lastStyleT).TotalSeconds < 1.5) d.Undo.Undo(); // undo the previous intermediate step, merge into one step
        var before = d.Capture(); bool wasGloss = L.Obj3D.Gloss; L.Obj3D = L.Obj3D with { Color = color, Gloss = gloss }; DocScene.Refresh(L); DocOps.Commit(d, gloss != wasGloss ? Loc.T("otool.surface") : Loc.T("otool.color"), before);
        lastStyleId = d.Undo.CurrentId; lastStyleL.SetTarget(L); lastStyleD.SetTarget(d); lastStyleT = DateTime.Now;
    }

    /// <summary>Converts the on-screen light direction (lx right, ly up) into the layer's own render space, so a rotated or
    /// mirrored object is also lit from where the sun is.</summary>
    internal static (float lx, float ly) LocalLight(Layer L, float lx, float ly)
    {
        var m = L.Xf;
        float a = m.ScaleX, b = m.SkewX, c = m.SkewY, e = m.ScaleY, det = a * e - b * c;
        float len = MathF.Sqrt(lx * lx + ly * ly);
        if (MathF.Abs(det) < 1e-9f || len < 1e-6f) return (lx, ly);
        float dx = lx, dy = -ly; // document direction (y down)
        float ux = (e * dx - b * dy) / det, uy = (-c * dx + a * dy) / det;
        float ul = MathF.Sqrt(ux * ux + uy * uy);
        if (ul < 1e-9f) return (lx, ly);
        return (ux / ul * len, -uy / ul * len);
    }

    /// <summary>Inverse of LocalLight: the on-screen direction of the layer's light.</summary>
    internal static (float lx, float ly) WorldLight(Layer L)
    {
        float lx = L.Obj3D.LX, ly = L.Obj3D.LY, len = MathF.Sqrt(lx * lx + ly * ly);
        var m = L.Xf;
        float ux = m.ScaleX * lx + m.SkewX * -ly, uy = m.SkewY * lx + m.ScaleY * -ly, ul = MathF.Sqrt(ux * ux + uy * uy);
        if (ul < 1e-9f || len < 1e-6f) return (lx, ly);
        return (ux / ul * len, -uy / ul * len);
    }

    /// <summary>Changes the light direction of all 3D objects. While dragging (before = null) nothing is recorded; with before it becomes one undo step.</summary>
    public static int Relight(Doc d, float lx, float ly, DocState before)
    {
        int n = 0;
        foreach (var L in d.Layers)
        {
            if (L.Obj3D == null) continue; var (tx, ty) = LocalLight(L, lx, ly);
            if (L.Obj3D.LX != tx || L.Obj3D.LY != ty) { L.Obj3D = L.Obj3D with { LX = tx, LY = ty }; L.Version++; n++; } else if (before != null) n++;
        }
        if (before != null && n > 0) { foreach (var L in d.Layers) if (L.Obj3D != null) DocScene.Refresh(L); DocOps.Commit(d, Loc.T("otool.light_dir"), before); }
        return n;
    }

    // ---------------- middle button, cursor ----------------

    /// <summary>The middle button turns the 3D object under the pointer freely, whatever tool is chosen.</summary>
    public bool MiddleDown(ToolInput p) { if (D == null || mode != Mode.None || DocScene.Pick(D, p.Doc) is not Layer l) return false; Begin(l, Part.Free, p); return true; }

    static readonly Dictionary<int, Cursor> rotCursors = new();

    /// <summary>Circular arrow cursor; rendered according to the display scale (100% → 32 px, 150% → 48 px).</summary>
    static Cursor RotateCursor(double dpi)
    {
        int n = Math.Clamp((int)Math.Round(32 * dpi / 8) * 8, 32, 128);
        if (!rotCursors.TryGetValue(n, out var c)) rotCursors[n] = c = MakeRotateCursor(n);
        return c;
    }

    /// <summary>Circular arrow cursor (drawn at runtime, loaded as a .cur).</summary>
    static unsafe Cursor MakeRotateCursor(int N)
    {
        try
        {
            using var bmp = Pix.New(N, N);
            using (var c = new SKCanvas(bmp))
            {
                c.Scale(N / 32f);
                var path = new SKPath();
                var rc = new SKRect(7, 7, 25, 25);
                path.AddArc(rc, -60, 290);
                // arrowhead (at the end of the arc, clockwise)
                float a = (-60 + 290) * MathF.PI / 180f;
                var tip = new SKPoint(16 + 9 * MathF.Cos(a), 16 + 9 * MathF.Sin(a));
                var tan = new SKPoint(-MathF.Sin(a), MathF.Cos(a)); var nrm = new SKPoint(MathF.Cos(a), MathF.Sin(a));
                var head = new SKPath();
                head.MoveTo(tip.X + tan.X * 6, tip.Y + tan.Y * 6);
                head.LineTo(tip.X + nrm.X * 5 - tan.X * 1, tip.Y + nrm.Y * 5 - tan.Y * 1);
                head.LineTo(tip.X - nrm.X * 5 - tan.X * 1, tip.Y - nrm.Y * 5 - tan.Y * 1);
                head.Close();
                using var white = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 5, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
                using var dark = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF1C1F26), Style = SKPaintStyle.Stroke, StrokeWidth = 2, StrokeCap = SKStrokeCap.Round };
                using var darkF = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF1C1F26) };
                c.DrawPath(path, white); c.DrawPath(head, white);
                using (var wf = new SKPaint { IsAntialias = true, Color = SKColors.White }) c.DrawPath(head, wf);
                c.DrawPath(path, dark); c.DrawPath(head, darkF);
                c.DrawCircle(16, 16, 2.6f, white); c.DrawCircle(16, 16, 1.6f, darkF);
            }
#if MAC
            return new Cursor(Pix.ToBitmapSource(bmp), new Avalonia.PixelPoint(N / 2, N / 2));
#else
            // .cur: ICONDIR + ICONDIRENTRY + BITMAPINFOHEADER + 32bpp BGRA (bottom-up) + AND mask
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            int xorSize = N * N * 4, andSize = N * 4, dataSize = 40 + xorSize + andSize;
            w.Write((short)0); w.Write((short)2); w.Write((short)1);
            w.Write((byte)N); w.Write((byte)N); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)(N / 2)); w.Write((short)(N / 2)); // hotspot: center
            w.Write(dataSize); w.Write(22);
            w.Write(40); w.Write(N); w.Write(N * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(xorSize); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            byte* px = (byte*)bmp.GetPixels();
            for (int y = N - 1; y >= 0; y--)
                for (int x = 0; x < N; x++)
                {
                    byte* q = px + y * bmp.RowBytes + x * 4;
                    int al = q[3];
                    // premul → straight
                    byte B = al == 0 ? (byte)0 : (byte)Math.Min(255, q[0] * 255 / al), G = al == 0 ? (byte)0 : (byte)Math.Min(255, q[1] * 255 / al), R = al == 0 ? (byte)0 : (byte)Math.Min(255, q[2] * 255 / al);
                    w.Write(B); w.Write(G); w.Write(R); w.Write((byte)al);
                }
            for (int i = 0; i < andSize; i++) w.Write((byte)0);
            w.Flush(); ms.Position = 0;
            return new Cursor(ms);
#endif
        }
        catch { return Cursors.Hand; }
    }
}

/// <summary>Painting on a 3D object with the brushes, in the flat view: the paint sits on the surface where the pointer touches it and turns with
/// the object. One undo step per stroke.</summary>
public sealed class Obj3DPaint
{
    readonly Doc D; readonly Layer L; readonly MainWindow W; readonly DocState before; readonly Obj3DRender.SurfaceStroke surf; readonly float step; readonly bool erase, quiet; SKPoint? last; int hits;

    public SKPoint Last => last ?? default;
    public bool Missed => hits == 0;

    public static float Hardness(BrushKind k) => k switch
    {
        BrushKind.Airbrush => 0f, BrushKind.Blender => 0.2f, BrushKind.Watercolor => 0.45f, BrushKind.Brush or BrushKind.Eraser or BrushKind.WetPaint => 0.8f, _ => 0.95f
    };

    /// <summary>quiet: no message if the object isn't touched (when the stroke also runs on the canvas).</summary>
    public static Obj3DPaint Begin(Doc d, Layer L, MainWindow w, BrushKind k, SKColor col, float size, float opacity, bool quiet = false) => new(d, L ?? d.Active, w, k, col, size, opacity, quiet);

    Obj3DPaint(Doc d, Layer l, MainWindow w, BrushKind k, SKColor col, float size, float op, bool quiet)
    {
        D = d; L = l; W = w; this.quiet = quiet; before = d.Capture(); erase = k == BrushKind.Eraser; var o = l.Obj3D; step = Math.Max(1, size * 0.2f);
        surf = new Obj3DRender.SurfaceStroke(o.Kind, o.St, o.Paint, col, op * (erase ? 1 : col.Alpha / 255f), Hardness(k), erase, size / 2 / DocScene.Radius(l));
        if (d.Sel != null)
        {
            var R = M3.Euler(o.Yaw, o.Pitch, o.Roll); var sel = new SKPath(d.Sel); var xf = l.Xf; float s = o.Size; var gate = new object();
            surf.Where = q => { var (fx, fy) = Obj3DRender.ProjectFrac(R.Apply(q)); var p = xf.MapPoint(new SKPoint(s / 2 + fx * s, s / 2 + fy * s)); lock (gate) return sel.Contains(p.X, p.Y); };
        }
        d.Undo.BeginGroup(erase ? Loc.T("otool.erase") : Loc.T("otool.paint")); // no undo while the stroke is under way
    }

    public void Add(SKPoint p)
    {
        var a = last ?? p; int n = last == null ? 1 : Math.Clamp((int)MathF.Ceiling(SKPoint.Distance(a, p) / step), 1, 400); last = p;
        for (int i = 1; i <= n; i++)
        {
            var q = new SKPoint(a.X + (p.X - a.X) * i / n, a.Y + (p.Y - a.Y) * i / n);
            if (DocScene.Pick(D, q) == L && DocScene.Hit(L, q) is (_, var h)) { surf.Add(h.P, h.N); hits++; } else surf.Lift();
        }
        surf.Apply(); if (surf.Tex == L.Obj3D.Paint) return;
        L.Obj3D = L.Obj3D with { Paint = surf.Tex }; L.Version++; D.NotifyPixels(L.DocBounds);
    }

    /// <summary>Shift+click: straight line from the end of the previous stroke.</summary>
    public void Line(SKPoint a, SKPoint b) { last = null; Add(a); Add(b); }

    public void End()
    {
        D.Undo.EndGroup(); if (!surf.Any) { if (!quiet) W?.Toast(Loc.T("otool.brush_missed")); return; }
        DocScene.Refresh(L); DocOps.Commit(D, erase ? Loc.T("otool.erase") : Loc.T("otool.paint"), before);
    }

    /// <summary>Where the brush/bucket goes: (obj) the object under the point; otherwise (plain) the drawing layer.</summary>
    public static (Layer obj, Layer plain) Targets(Doc d, SKPoint doc, float tolR) => DocScene.Pick(d, doc) is Layer o ? (o, null) : (null, Doc.PlainTarget(d));

    /// <summary>Did a stroke that started on the canvas reach a 3D object?</summary>
    public static Layer ObjAt(Doc d, SKPoint doc, Layer above) => DocScene.Pick(d, doc);
}
