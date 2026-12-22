using Vector3 = System.Numerics.Vector3;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>3D shapes: place by dragging (or clicking) on an empty spot; clicking an object selects it and shows the rotation gizmo:
/// drag inside → any direction like a trackball, colored X/Y/Z rings → a single axis, outer ring (or Shift) → roll.</summary>
public sealed class Obj3DTool : Tool
{
    public override string Id => "3d";
    public string Kind = "cube";
    public bool Gloss;

    const float MinSide = 60, ClickSide = 360, MaxRender = 1600;
    /// <summary>Visible radius of the object / box side (Obj3DRender fits the bounding sphere into 86% of the box).</summary>
    const double SilR = 0.43;

    enum Mode { None, Place, Rotate, Move, Scale }
    Mode mode;
    /// <summary>Parts of the gizmo: the object's body moves it (Ctrl: free rotation), the rest of the sphere is free rotation
    /// (trackball), the outer ring rolls, X/Y/Z rings rotate on a single axis, corner handles resize.</summary>
    enum GizmoPart { None, Free, Roll, X, Y, Z, Body, Scale }
    GizmoPart gizHover, gizDrag;
    int scaleCorner;          // grabbed corner handle (0..3: TL, TR, BR, BL of the layer square)
    SKMatrix xf0;             // layer transform at the start of a move/resize
    SKPoint downDoc, scaleC;  // press point / resize center (document)
    float scaleD0;            // distance press point ↔ center
    SKMatrix baseXf;          // layer transform of the full-size rendering while rotating (live frames are smaller and scaled up)
    bool renderQueued; readonly System.Diagnostics.Stopwatch sinceRender = new();
    /// <summary>Timings of the last rotation drag (for measurement).</summary>
    public static double LastLiveAvgMs, LastLiveMaxMs, LastFinalMs; public static int LastLiveFrames, LastLiveSide;
    double liveSum, liveMax; int liveN;
    Vector gizTan;   // when an axis ring is grabbed: the on-screen (dip) shift of a 1 radian rotation
    bool ringTurn;   // ring facing the screen: rotates with the cursor's angle around the center (like roll)
    float ringSign;
    /// <summary>Object whose gizmo is hidden after clicking an empty spot (shown again when clicked or when the tool is selected).</summary>
    Layer dismissed;
    bool wasSel;
    bool moved;
    Point downDip, lastDip;
    SKPoint a, b;
    double lastAng;
    bool rollMode;
    // rotation
    Layer rl; DocState before; M3 rot; Obj3DInfo cur; SKBitmap live; double degPerDip = 0.5;
    SKMatrix? pendXf; bool pendPainted;
    // 3D object under the mouse
    Layer hot;
    static int hintCount;
    // placement ghost
    BitmapSource ghost; (string, SKColor, bool, int, float, float) ghostKey;

    public override bool HoverOverlay => true;
    public override Cursor Cursor
    {
        get
        {
            var g = mode == Mode.None ? gizHover : gizDrag;
            if (mode == Mode.Move || (mode == Mode.None && g == GizmoPart.Body && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))) return Cursors.SizeAll;
            if (mode == Mode.Scale || (mode == Mode.None && g == GizmoPart.Scale)) return scaleCorner % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW;
            if (mode == Mode.None && g == GizmoPart.None && hot != null) return Cursors.SizeAll; // unselected object: dragging moves it
            return mode == Mode.Rotate || (mode == Mode.None && g != GizmoPart.None) ? RotateCursor(V?.Dpi ?? 1) : Cursors.Cross;
        }
    }

    public override void Activate() { hot = null; mode = Mode.None; gizHover = GizmoPart.None; dismissed = null; }
    public override void Deactivate()
    {
        if (mode == Mode.Rotate) Finish();
        else if (mode is Mode.Move or Mode.Scale) EndTransform();
        mode = Mode.None; hot = null; rl = null; before = null; live = null;
        CommitPending(null);
    }

    // ---------------- objects on the current layer (Settings.ObjectsOnNewLayer == false) ----------------

    /// <summary>New objects that will be merged into a layer when finished: object layer → target layer. Kept after merging, so that
    /// if the merge is undone the object is editable again and is merged once more when finished.</summary>
    static readonly ConditionalWeakTable<Layer, Layer> pending = new();

    static bool Plain(Layer L) => L != null && L.Obj3D == null && L.Text == null && L.Vec == null && L.FloatOf == null;

    /// <summary>Is L a new object waiting to be merged into its layer?</summary>
    bool IsPending(Layer L) => L != null && pending.TryGetValue(L, out var t) && D.Layers.Contains(t) && Plain(t);

    /// <summary>Merges the waiting new objects (except keep) into their layers, each as one undo step. Returns true if any was merged.</summary>
    internal bool CommitPending(Layer keep)
    {
        if (D == null) return false;
        bool any = false;
        foreach (var L in D.Layers.ToList())
        {
            if (L == keep || L.Obj3D == null || !pending.TryGetValue(L, out var target)) continue;
            if (!D.Layers.Contains(target) || !Plain(target)) { pending.Remove(L); continue; } // the layer is gone: stays a separate object
            MergeInto(D, L, target);
            any = true;
        }
        if (any) { hot = null; gizHover = GizmoPart.None; V?.UpdateCursor(); V?.InvalidateAll(); V?.Overlay.InvalidateVisual(); }
        return any;
    }

    /// <summary>Draws the object layer onto the target layer (the target grows if needed; a background layer stays canvas-sized)
    /// and removes the object layer. One undo step.</summary>
    internal static void MergeInto(Doc d, Layer obj, Layer target)
    {
        if (!target.Xf.TryInvert(out var inv)) return;
        var before = d.Capture();
        var cur = new SKRectI(0, 0, target.Bmp.Width, target.Bmp.Height);
        var nr = cur;
        if (obj.Visible && !target.IsBackground)
        {
            var ob = obj.ContentDocBounds();
            if (!ob.IsEmpty)
            {
                nr = SKRectI.Union(cur, SKRectI.Inflate(Pix.Out(inv.MapRect(ob)), 1, 1));
                if (nr.Width > 16384 || nr.Height > 16384) nr = SKRectI.Intersect(nr, SKRectI.Inflate(cur, 8192 - cur.Width / 2, 8192 - cur.Height / 2));
            }
        }
        var nb = Pix.New(nr.Width, nr.Height);
        Pix.Copy(target.Bmp, cur, nb, -nr.Left, -nr.Top);
        if (obj.Visible)
        {
            using var c = new SKCanvas(nb);
            using var p = new SKPaint();
            // document → new target pixels
            var m = DocOps.Mul(DocOps.T(-nr.Left, -nr.Top), inv);
            Render.DrawLayer(c, obj, m, 1f / Math.Max(1e-4f, target.Scale), false, p, obj.Opacity, true);
        }
        target.Bmp = nb;
        target.Xf = DocOps.Mul(target.Xf, DocOps.T(nr.Left, nr.Top));
        target.TouchAll();
        bool wasActive = d.Active == obj;
        d.Layers.Remove(obj);
        if (wasActive || !d.Layers.Contains(d.Active)) d.Active = target;
        DocOps.Commit(d, Loc.T("otool.merged"), before);
    }

    // ---------------- rendered bitmaps ----------------

    /// <summary>Bitmaps rendered by this tool: to tell whether the layer's image is still our rendering or was changed by another
    /// operation (resampling, painting…).</summary>
    /// <summary>Bitmap we rendered → pixel hash at render time (to detect in-place edits such as erasing/filters).</summary>
    static readonly ConditionalWeakTable<SKBitmap, StrongBox<ulong>> ours = new();
    /// <summary>Bitmaps derived from an edited 3D image (e.g. "Resize image" after editing).</summary>
    static readonly ConditionalWeakTable<SKBitmap, object> edited = new();
    static readonly object mark = new();
    internal static SKBitmap Mine(SKBitmap b) { ours.AddOrUpdate(b, new StrongBox<ulong>(Hash(b))); return b; }

    static unsafe ulong Hash(SKBitmap b)
    {
        var px = (uint*)b.GetPixels();
        if (px == null) return 0;
        int w = b.Width, h = b.Height, stride = b.RowBytes / 4;
        ulong hv = 1469598103934665603UL;
        for (int y = 0; y < h; y++)
        {
            var row = px + (long)y * stride;
            for (int x = 0; x < w; x++) hv = (hv ^ row[x]) * 1099511628211UL;
        }
        return hv;
    }

    /// <summary>Was the layer's image changed in place after our rendering (erasing, filter…)?</summary>
    internal static bool Edited(SKBitmap b) => b != null && (edited.TryGetValue(b, out _) || (ours.TryGetValue(b, out var h) && h.Value != Hash(b)));
    internal static void MarkEdited(SKBitmap b) { if (b != null) edited.AddOrUpdate(b, mark); }

    /// <summary>If the layer's image was changed by another operation (e.g. "Resize image" crops the layer to its content and
    /// bakes the scale into the pixels), finds the object's square from the content; returns the Xf and size for the new rendering
    /// accordingly so the object doesn't jump when rotated (xf null: no change needed). painted: it looks painted over.</summary>
    internal static (bool painted, SKMatrix? xf) Adopt(Layer L, ref Obj3DInfo info)
    {
        var bmp = L.Bmp;
        bool same = bmp.Width == info.Size && bmp.Height == info.Size;
        bool wasEdited = edited.TryGetValue(bmp, out _);
        if (ours.TryGetValue(bmp, out var hb))
        {
            if (hb.Value == Hash(bmp)) return (false, null);
            if (same) return (true, null); // edited in place (same geometry)
            wasEdited = true;
        }
        else if (same) return (wasEdited, null);
        var cbi = L.ContentBounds();
        if (cbi.IsEmpty) return (false, null);
        // semi-transparent edge pixels grow the bounds by ~half a pixel on each side
        var cb = SKRect.Inflate(Pix.F(cbi), -0.5f, -0.5f);
        var ex = Obj3DRender.Extent(info);
        if (ex.Width < 1e-3f || ex.Height < 1e-3f) return (false, null);
        float fw, fh, fl, ft;
        // "Resize image" crops the layer tightly to its content and bakes the scale into the pixels (Xf stays a pure translation).
        // If the bitmap is larger than the content, the layer was extended while painting: the scale is the same but it was drawn on.
        var m = L.Xf;
        bool baked = bmp.Width == cbi.Width && bmp.Height == cbi.Height
                     && MathF.Abs(m.ScaleX - 1) < 1e-4f && MathF.Abs(m.ScaleY - 1) < 1e-4f && MathF.Abs(m.SkewX) < 1e-4f && MathF.Abs(m.SkewY) < 1e-4f;
        bool painted = !baked || wasEdited;
        if (baked)
        {
            fw = cb.Width / ex.Width; fh = cb.Height / ex.Height;
            fl = cb.Left - ex.Left * fw; ft = cb.Top - ex.Top * fh;
        }
        else
        {
            // put the object's center at the content's center (exact if the paint stayed inside the object)
            fw = fh = info.Size;
            fl = cb.MidX - ex.MidX * fw; ft = cb.MidY - ex.MidY * fh;
        }
        int n = (int)Math.Clamp(MathF.Round(MathF.Max(fw, fh)), 16, MaxRender);
        info = info with { Size = n };
        return (painted, DocOps.Mul(L.Xf, DocOps.Mul(DocOps.T(fl, ft), SKMatrix.CreateScale(fw / n, fh / n))));
    }

    internal static string PaintedMsg => Loc.T("otool.painted_lost");

    // ---------------- hit testing ----------------

    /// <summary>Is the point on the object itself (its non-transparent pixels)? tol: tolerance in document pixels.</summary>
    static bool Inside(Layer L, SKPoint doc, float tol)
    {
        if (!L.Xf.TryInvert(out var inv)) return false;
        var lp = inv.MapPoint(doc);
        float t = tol / Math.Max(1e-4f, L.Scale);
        var r = L.LocalRect; r.Inflate(t, t);
        if (!r.Contains(lp)) return false;
        var bm = L.Bmp;
        bool Hit(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            return ix >= 0 && iy >= 0 && ix < bm.Width && iy < bm.Height && bm.GetPixel(ix, iy).Alpha >= 24;
        }
        if (Hit(lp.X, lp.Y)) return true;
        for (int i = 0; i < 8; i++)
        {
            float an = i * MathF.PI / 4;
            if (Hit(lp.X + MathF.Cos(an) * t, lp.Y + MathF.Sin(an) * t)) return true;
        }
        return false;
    }

    /// <summary>The topmost (visible) 3D object under the point.</summary>
    Layer HitObj(SKPoint doc)
    {
        float tol = (float)(4 / Math.Max(1e-4, V.DipPerDoc));
        for (int i = D.Layers.Count - 1; i >= 0; i--)
        {
            var L = D.Layers[i];
            if (L.Obj3D != null && L.Visible && L.Opacity > 0.02f && Inside(L, doc, tol)) return L;
        }
        return null;
    }

    Point CenterDip(Layer L) => V.DocToDip(L.Xf.MapPoint(new SKPoint(L.Bmp.Width / 2f, L.Bmp.Height / 2f)));
    /// <summary>The object's on-screen radius (projection of the bounding sphere).</summary>
    double RadiusDip(Layer L) => SilR * Math.Max(L.Bmp.Width, L.Bmp.Height) * L.Scale * V.DipPerDoc;

    void SetHot(Layer h)
    {
        if (h == hot) return;
        hot = h;
        if (h != null) hintCount++;
        V.UpdateCursor();
        V.Overlay.InvalidateVisual();
    }

    // ---------------- mouse ----------------

    public override void Down(ToolInput p)
    {
        if (p.Alt) { W.PickColorAt(p.Doc); return; }
        downDip = lastDip = p.Dip; moved = false; downDoc = p.Doc;
        // first the selected object's gizmo (the rings extend beyond the object), then the object under the mouse
        var A = Sel();
        var g = A != null ? GizmoHit(A, p.Dip) : GizmoPart.None;
        var L = g != GizmoPart.None ? A : HitObj(p.Doc);
        wasSel = A != null;
        // clicking anything other than the waiting new object finishes it (merged into its layer)
        if (CommitPending(L))
        {
            if (L == null) { wasSel = true; mode = Mode.Place; a = b = p.Doc; V.Overlay.InvalidateVisual(); return; }
            A = Sel(); g = A == L ? GizmoHit(A, p.Dip) : GizmoPart.None;
        }
        if (L != null && g == GizmoPart.None) g = Inside(L, p.Doc, 0) ? GizmoPart.Body : GizmoPart.Free;
        if (L != null && g == GizmoPart.Body && p.Ctrl) g = GizmoPart.Free;
        if (L != null && g is GizmoPart.Body or GizmoPart.Scale)
        {
            dismissed = null;
            if (D.Active != L) DocOps.SetActive(D, L);
            mode = g == GizmoPart.Body ? Mode.Move : Mode.Scale; rl = L; before = D.Capture(); xf0 = L.Xf;
            gizDrag = g; gizHover = g; hot = L;
            scaleC = L.Xf.MapPoint(new SKPoint(L.Bmp.Width / 2f, L.Bmp.Height / 2f));
            scaleD0 = Math.Max(1e-3f, SKPoint.Distance(p.Doc, scaleC));
            V.UpdateCursor(); V.Overlay.InvalidateVisual();
            return;
        }
        if (L != null)
        {
            dismissed = null;
            if (D.Active != L) DocOps.SetActive(D, L);
            mode = Mode.Rotate; rl = L; before = D.Capture(); cur = L.Obj3D; live = null; rollMode = p.Shift;
            liveSum = liveMax = 0; liveN = 0; renderQueued = false;
            gizDrag = g; gizHover = g;
            (pendPainted, pendXf) = Adopt(L, ref cur);   // applied at the first live render (so it doesn't jump on press)
            baseXf = pendXf ?? L.Xf;
            rot = M3.Euler(cur.Yaw, cur.Pitch, cur.Roll);
            if (g is GizmoPart.X or GizmoPart.Y or GizmoPart.Z)
            {
                // ring facing the screen (axis pointing at us): the object turns as the cursor circles the center — dragging along the ring always turns the same way
                var av = rot.Apply(AxisVec(g));
                ringTurn = MathF.Abs(av.Z) > 0.45f; ringSign = MathF.Sign(av.Z);
                gizTan = RingTangent(L, g, p.Dip);
            }
            lastAng = Angle(p.Dip);
            // trackball speed: ~180° when dragging across the object's diameter
            var xf = pendXf ?? L.Xf;
            double sc = Math.Sqrt(Math.Abs(xf.ScaleX * xf.ScaleY - xf.SkewX * xf.SkewY));
            degPerDip = 180.0 / Math.Max(80, 2 * SilR * cur.Size * sc * V.DipPerDoc);
            hot = L;
            V.UpdateCursor();
        }
        else { mode = Mode.Place; a = b = p.Doc; }
        V.Overlay.InvalidateVisual();
    }

    double Angle(Point dip) { var c = CenterDip(rl); return Math.Atan2(dip.Y - c.Y, dip.X - c.X) * 180 / Math.PI; }

    /// <summary>Converts the on-screen drag direction to the layer's own axes (if the layer is rotated/mirrored).</summary>
    (float dx, float dy, float sign) ToLocal(Layer L, float dx, float dy)
    {
        var m = L.Xf;
        float det = m.ScaleX * m.ScaleY - m.SkewX * m.SkewY;
        if (MathF.Abs(det) < 1e-8f) return (dx, dy, 1);
        // inverse of the linear part
        float lx = (m.ScaleY * dx - m.SkewX * dy) / det, ly = (-m.SkewY * dx + m.ScaleX * dy) / det;
        float len = MathF.Sqrt(dx * dx + dy * dy), ll = MathF.Sqrt(lx * lx + ly * ly);
        if (ll < 1e-8f) return (dx, dy, 1);
        return (lx * len / ll, ly * len / ll, MathF.Sign(det));
    }

    public override void Move(ToolInput p)
    {
        if (mode == Mode.None)
        {
            // the waiting new object is no longer the active layer (another layer was picked): finish it
            if (D.Active != null && D.Layers.Any(l => l != D.Active && l.Obj3D != null && IsPending(l))) CommitPending(D.Active);
            var A = Sel();
            int corner0 = scaleCorner;
            var g = A != null ? GizmoHit(A, p.Dip) : GizmoPart.None;
            if (g != gizHover || corner0 != scaleCorner) { gizHover = g; V.UpdateCursor(); V.Overlay.InvalidateVisual(); }
            SetHot(g != GizmoPart.None ? A : HitObj(p.Doc));
            return;
        }
        if (!p.Left) return;
        if (!moved && Dist(p.Dip, downDip) > 3) moved = true;
        if (mode == Mode.Place) { b = p.Doc; V.Overlay.InvalidateVisual(); return; }
        if (mode is Mode.Move or Mode.Scale)
        {
            if (!moved || rl == null) return;
            var old = rl.DocBounds;
            if (mode == Mode.Move) rl.Xf = DocOps.Mul(DocOps.T(p.Doc.X - downDoc.X, p.Doc.Y - downDoc.Y), xf0);
            else
            {
                float s = SKPoint.Distance(p.Doc, scaleC) / scaleD0;
                float side = Math.Max(rl.Bmp.Width, rl.Bmp.Height) * Math.Max(1e-4f, Scale(xf0));
                s = Math.Max(s, MinSide / Math.Max(1f, side));
                rl.Xf = DocOps.Mul(DocOps.Mul(DocOps.T(scaleC.X, scaleC.Y), DocOps.Mul(SKMatrix.CreateScale(s, s), DocOps.T(-scaleC.X, -scaleC.Y))), xf0);
            }
            V.InvalidateDocRect(SKRect.Union(old, rl.DocBounds));
            V.Overlay.InvalidateVisual();
            return;
        }

        // rotate
        double ang = Angle(p.Dip);
        rollMode = p.Shift;
        if (moved)
        {
            if (!p.Shift && gizDrag is GizmoPart.X or GizmoPart.Y or GizmoPart.Z)
            {
                if (ringTurn)
                {
                    if (Dist(p.Dip, CenterDip(rl)) < 12) { lastAng = ang; lastDip = p.Dip; return; }
                    double da = ang - lastAng;
                    if (da > 180) da -= 360; else if (da < -180) da += 360;
                    var (_, _, sg) = ToLocal(rl, 1, 0);
                    rot = rot * M3.Axis(AxisVec(gizDrag), (float)(-da * sg * ringSign));
                }
                else
                {
                    // ring seen edge-on: along the tangent at the ring point nearest the cursor (recomputed on every move)
                    gizTan = RingTangent(rl, gizDrag, p.Dip);
                    var dv = p.Dip - lastDip;
                    double rad = (dv.X * gizTan.X + dv.Y * gizTan.Y) / Math.Max(1e-6, gizTan.LengthSquared);
                    rot = rot * M3.Axis(AxisVec(gizDrag), (float)(rad * 180 / Math.PI));
                }
            }
            else if (p.Shift || gizDrag == GizmoPart.Roll)
            {
                if (Dist(p.Dip, CenterDip(rl)) < 12) { lastAng = ang; lastDip = p.Dip; return; } // the angle is unstable at the center
                double da = ang - lastAng;
                if (da > 180) da -= 360; else if (da < -180) da += 360;
                var (_, _, sg) = ToLocal(rl, 1, 0);
                rot = M3.RotZ((float)(-da * sg)) * rot; // y points down on screen: clockwise = negative roll
            }
            else
            {
                var (dx, dy, _) = ToLocal(rl, (float)(p.Dip.X - lastDip.X), (float)(p.Dip.Y - lastDip.Y));
                rot = M3.RotY((float)(dx * degPerDip)) * M3.RotX((float)(dy * degPerDip)) * rot;
            }
            rot = rot.Orthonormal();
            var (y, pi, r) = rot.ToEuler();
            cur = cur with { Yaw = y, Pitch = pi, Roll = r };
            QueueRender();
        }
        lastAng = ang; lastDip = p.Dip;
    }

    static float Scale(SKMatrix m) => MathF.Sqrt(MathF.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY));

    /// <summary>Side of the live (drag) rendering: about 90% of the object's on-screen size in device pixels, at most 640 —
    /// the full-size image is rendered on release.</summary>
    public static int LiveSide(int size, double screenPx) => (int)Math.Round(Math.Clamp(Math.Min(size, screenPx * 0.9), Math.Min(size, 160), Math.Min(size, 640)));
    /// <summary>Supersampling of the live rendering (smooth edges for small images).</summary>
    public static int LiveSS(int side) => side <= 480 ? 2 : 1;

    /// <summary>Live rendering at low priority, so consecutive mouse moves coalesce into one frame (the newest pose); still renders
    /// at least every 40 ms if events keep pouring in.</summary>
    void QueueRender()
    {
        if (!sinceRender.IsRunning || sinceRender.ElapsedMilliseconds > 40) { RenderLive(); return; }
        if (renderQueued) return;
        renderQueued = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (!renderQueued) return;
            renderQueued = false;
            if (mode == Mode.Rotate && rl != null) RenderLive();
        }));
    }

    void RenderLive()
    {
        renderQueued = false;
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        double screen = cur.Size * Scale(baseXf) * V.DipPerDoc * V.Dpi;
        int n = LiveSide(cur.Size, screen);
        Show(Obj3DRender.Render(cur with { Size = n }, LiveSS(n)), n);
        double ms = t0.Elapsed.TotalMilliseconds; liveSum += ms; liveMax = Math.Max(liveMax, ms); liveN++;
        LastLiveSide = n;
        sinceRender.Restart();
    }

    /// <summary>Puts the live image (side n, shown scaled up to the object's size) on the layer (intermediate bitmaps don't enter
    /// the undo history; they are disposed).</summary>
    void Show(SKBitmap nb, int n)
    {
        var old = live;
        if (pendXf != null)
        {
            pendXf = null;
            if (pendPainted) { W.Toast(PaintedMsg); pendPainted = false; }
        }
        rl.Xf = n == cur.Size ? baseXf : DocOps.Mul(baseXf, SKMatrix.CreateScale(cur.Size / (float)n, cur.Size / (float)n));
        rl.Bmp = nb; rl.Obj3D = cur; live = nb;
        rl.TouchAll();
        D.NotifyPixels(rl.DocBounds);
        V.Overlay.InvalidateVisual();
        old?.Dispose();
    }

    public override void Up(ToolInput p)
    {
        var m = mode;
        // clicking an empty spot while an object is selected only deselects it (new object: drag, or click when nothing is selected)
        if (m == Mode.Place && !moved && wasSel) { dismissed = D.Active; m = Mode.None; mode = Mode.None; }
        if (m == Mode.Place) Place();
        else if (m == Mode.Rotate) Finish();
        else if (m is Mode.Move or Mode.Scale) EndTransform();
        mode = Mode.None;
        rl = null; before = null; live = null; gizDrag = GizmoPart.None;
        if (m != Mode.None)
        {
            var A = Sel();
            gizHover = A != null ? GizmoHit(A, p.Dip) : GizmoPart.None;
            hot = gizHover != GizmoPart.None ? A : HitObj(p.Doc);
            V.UpdateCursor();
        }
        V.Overlay.InvalidateVisual();
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if (k == System.Windows.Input.Key.Enter && mode == Mode.None && CommitPending(null)) return true;
        if (k == System.Windows.Input.Key.Escape && mode is Mode.Move or Mode.Scale)
        {
            if (rl != null && before != null) { rl.Xf = xf0; V.InvalidateAll(); }
            mode = Mode.None; rl = null; before = null;
            V.Overlay.InvalidateVisual();
            return true;
        }
        if (k == System.Windows.Input.Key.Escape && mode == Mode.Rotate)
        {
            renderQueued = false;
            // cancel the rotation: return to the initial state
            var lv = live; live = null;
            if (before != null) D.Restore(before);
            lv?.Dispose();
            mode = Mode.None; rl = null; before = null;
            V.Overlay.InvalidateVisual();
            return true;
        }
        if (k == System.Windows.Input.Key.Escape && mode == Mode.Place) { mode = Mode.None; V.Overlay.InvalidateVisual(); return true; }
        if ((k == System.Windows.Input.Key.LeftShift || k == System.Windows.Input.Key.RightShift) && mode == Mode.Rotate) V.Overlay.InvalidateVisual();
        return false;
    }

    void Finish()
    {
        renderQueued = false;
        bool painted = pendPainted;
        pendXf = null; pendPainted = false;
        if (rl == null || !moved) return;
        var o = rl.Obj3D;
        if (live == null && o != null && o.Yaw == cur.Yaw && o.Pitch == cur.Pitch && o.Roll == cur.Roll) return; // didn't turn
        if (painted && live == null) W.Toast(PaintedMsg);
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        var fin = Mine(Obj3DRender.Render(cur));
        LastFinalMs = t0.Elapsed.TotalMilliseconds;
        LastLiveAvgMs = liveN > 0 ? liveSum / liveN : 0; LastLiveMaxMs = liveMax; LastLiveFrames = liveN;
        var old = live;
        rl.Xf = baseXf; rl.Bmp = fin; rl.Obj3D = cur;
        rl.TouchAll();
        old?.Dispose(); live = null;
        DocOps.Commit(D, Loc.T("otool.rotate"), before);
    }

    /// <summary>End of a move/resize drag: one undo step. After resizing, the object is rendered again at its new size (sharp),
    /// unless it was painted over in a way that re-rendering would lose.</summary>
    void EndTransform()
    {
        if (rl == null || !moved || rl.Xf.Equals(xf0)) return;
        bool resize = mode == Mode.Scale;
        if (resize && rl.Obj3D != null)
        {
            var info = rl.Obj3D;
            var keepXf = rl.Xf;
            rl.Xf = xf0; // Adopt works on the layer as it was before the drag
            var (painted, axf) = Adopt(rl, ref info);
            var start = axf ?? xf0;
            rl.Xf = keepXf;
            if (!painted)
            {
                // total transform = drag scale (around the center) ∘ start
                var dragM = DocOps.Mul(keepXf, Inv(xf0));
                var full = DocOps.Mul(dragM, start);
                int n = (int)Math.Clamp(MathF.Round(info.Size * Scale(full)), 16, MaxRender);
                if (n != info.Size || axf != null)
                {
                    var ni = info with { Size = n };
                    rl.Bmp = Mine(Obj3DRender.Render(ni));
                    rl.Obj3D = ni;
                    rl.Xf = DocOps.Mul(full, SKMatrix.CreateScale(info.Size / (float)n, info.Size / (float)n));
                    rl.TouchAll();
                }
            }
        }
        D.Undo.Push(new StateStep(resize ? Loc.T("xform.resize") : Loc.T("xform.move"), before, D.Capture()));
        D.NotifyAll();
    }

    static SKMatrix Inv(SKMatrix m) => m.TryInvert(out var i) ? i : SKMatrix.Identity;

    SKRect PlaceBox()
    {
        if (!moved) return new SKRect(a.X - ClickSide / 2, a.Y - ClickSide / 2, a.X + ClickSide / 2, a.Y + ClickSide / 2);
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float s = Math.Max(MinSide, Math.Max(Math.Abs(dx), Math.Abs(dy)));
        float x = dx < 0 ? a.X - s : a.X, y = dy < 0 ? a.Y - s : a.Y;
        return new SKRect(x, y, x + s, y + s);
    }

    Obj3DInfo NewInfo(int size)
    {
        var (yaw, pitch, roll) = Obj3DRender.DefaultPose(Kind);
        return new Obj3DInfo(Kind, W.Color.WithAlpha(255), Gloss, yaw, pitch, roll, size, null, W.Settings.LightX, W.Settings.LightY);
    }

    void Place()
    {
        var box = PlaceBox();
        float side = box.Width;
        int size = (int)MathF.Round(Math.Min(side, MaxRender));
        float sc = side / size;
        var info = NewInfo(size);
        var bmp = Mine(Obj3DRender.Render(info));
        var xf = sc == 1f ? DocOps.T(MathF.Round(box.Left), MathF.Round(box.Top))
                          : DocOps.Mul(DocOps.T(box.Left, box.Top), SKMatrix.CreateScale(sc, sc));
        var bf = D.Capture();
        var L = new Layer { Name = Obj3DRender.Name(Kind), Bmp = bmp, Xf = xf, Obj3D = info };
        // objects on the current layer: the object stays editable on a temporary layer above it until finished, then it is merged
        var target = D.Active;
        if (!W.Settings.ObjectsOnNewLayer && Plain(target) && target.Visible) pending.AddOrUpdate(L, target);
        D.Layers.Insert(D.ActiveIndex + 1, L);
        D.Active = L;
        DocOps.Commit(D, Loc.T("otool.shape"), bf);
    }

    // ---------------- overlay drawing ----------------

    static readonly Pen Halo = Frz(new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 4));
    static readonly Pen HaloThin = Frz(new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 3));
    static Pen dashPen, ringPen, ringRollPen, thinPen; static Brush penBrush;
    static Pen Frz(Pen p) { p.Freeze(); return p; }

    /// <summary>Pens that depend on the accent color (rebuilt if the theme changes).</summary>
    static void Pens()
    {
        var acc = OverlayView.Accent;
        if (penBrush == acc && dashPen != null) return;
        penBrush = acc;
        dashPen = Frz(new Pen(acc, 1.2) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) });
        ringPen = Frz(new Pen(acc, 1.6));
        ringRollPen = Frz(new Pen(acc, 2.6));
        thinPen = Frz(new Pen(acc, 1.1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) });
    }

    public override void Overlay(DrawingContext dc)
    {
        Pens();
        if (mode == Mode.Place && moved)
        {
            var box = PlaceBox();
            var tl = V.DocToDip(new SKPoint(box.Left, box.Top)); var br = V.DocToDip(new SKPoint(box.Right, box.Bottom));
            var r = new Rect(tl, br);
            // ghost: rendered close to the box's on-screen size (at most 768 px, cached in steps of 64)
            int want = (int)Math.Clamp(Math.Ceiling(r.Width * V.Dpi / 64) * 64, 64, 512);
            var key = (Kind, W.Color, Gloss, want, W.Settings.LightX, W.Settings.LightY);
            if (ghost == null || ghostKey != key)
            {
                using var g = Obj3DRender.Render(NewInfo(want), want <= 384 ? 2 : 1);
                ghost = Pix.ToBitmapSource(g); ghostKey = key;
            }
            dc.PushOpacity(0.8);
            dc.DrawImage(ghost, r);
            dc.Pop();
            dc.DrawRectangle(null, HaloThin, r);
            dc.DrawRectangle(null, dashPen, r);
            OverlayView.Pill(dc, V, $"{(int)MathF.Round(box.Width)} px", new Point(r.X + r.Width / 2, r.Bottom + 18));
            return;
        }

        if (mode is Mode.Rotate or Mode.Move or Mode.Scale)
        {
            if (rl != null && D.Layers.Contains(rl) && rl.Obj3D != null) Gizmo(dc, rl, true);
            return;
        }
        if (mode != Mode.None) return;
        var A = Sel();
        if (hot != null && hot != A && D.Layers.Contains(hot) && hot.Obj3D != null) HotRing(dc, hot);
        if (A != null) Gizmo(dc, A, false);
    }

    // ---------------- rotation gizmo ----------------

    /// <summary>The selected (active, visible) 3D object.</summary>
    Layer Sel()
    {
        var L = D?.Active;
        return L != null && L.Obj3D != null && L.Visible && L != dismissed && D.Layers.Contains(L) ? L : null;
    }

    static Vector3 AxisVec(GizmoPart g) => g == GizmoPart.X ? Vector3.UnitX : g == GizmoPart.Y ? Vector3.UnitY : Vector3.UnitZ;

    /// <summary>Ring plane: two unit vectors perpendicular to the axis (object space).</summary>
    static (Vector3 u, Vector3 v) RingBasis(GizmoPart g) => g switch
    {
        GizmoPart.X => (Vector3.UnitY, Vector3.UnitZ),
        GizmoPart.Y => (Vector3.UnitZ, Vector3.UnitX),
        _ => (Vector3.UnitX, Vector3.UnitY),
    };

    /// <summary>On-screen position (dip) of a point on the unit sphere in view space.</summary>
    Point Proj(Layer L, Vector3 q)
    {
        float w = L.Bmp.Width, h = L.Bmp.Height, s = Math.Max(w, h);
        var (fx, fy) = Obj3DRender.ProjectFrac(q); // same perspective as the rendering
        return V.DocToDip(L.Xf.MapPoint(new SKPoint(w / 2 + fx * s, h / 2 + fy * s)));
    }

    /// <summary>Corner handles (resize): the corners of the layer's square, a little outside the roll ring if the square is small.</summary>
    Point[] Corners(Layer L)
    {
        float w = L.Bmp.Width, h = L.Bmp.Height;
        var c = CenterDip(L);
        double minR = RollR(L) + 10;
        var pts = new[] { new SKPoint(0, 0), new SKPoint(w, 0), new SKPoint(w, h), new SKPoint(0, h) }
            .Select(q => V.DocToDip(L.Xf.MapPoint(q))).ToArray();
        for (int i = 0; i < 4; i++)
        {
            var v = pts[i] - c;
            if (v.Length < minR && v.Length > 1e-6) pts[i] = c + v * (minR / v.Length);
        }
        return pts;
    }

    M3 RotOf(Layer L) => L == rl && mode == Mode.Rotate ? rot : M3.Euler(L.Obj3D.Yaw, L.Obj3D.Pitch, L.Obj3D.Roll);

    const int RingN = 96;
    /// <summary>The ring's points (dip) and whether each faces the front.</summary>
    (Point[] pts, bool[] front) Ring(Layer L, GizmoPart g)
    {
        var R = RotOf(L); var (u, v) = RingBasis(g);
        var pts = new Point[RingN + 1]; var fr = new bool[RingN + 1];
        for (int i = 0; i <= RingN; i++)
        {
            float a = i * MathF.PI * 2 / RingN;
            var q = R.Apply(u * MathF.Cos(a) + v * MathF.Sin(a));
            pts[i] = Proj(L, q); fr[i] = q.Z >= Obj3DRender.FrontZ - 0.02f;
        }
        return (pts, fr);
    }

    double RollR(Layer L) => RadiusDip(L) + 16;
    /// <summary>On a small object the X/Y/Z rings aren't shown (they'd cover the object and their grab bands would fill it): free rotation + roll only.</summary>
    bool Rings(Layer L) => RadiusDip(L) >= 48;

    GizmoPart GizmoHit(Layer L, Point dip)
    {
        var c = CenterDip(L);
        double r = RadiusDip(L);
        if (r < 10) return GizmoPart.None;
        double dc = Dist(dip, c);
        // corner handles: resize
        var cs = Corners(L);
        for (int i = 0; i < 4; i++)
            if (Dist(dip, cs[i]) < 9) { scaleCorner = i; return GizmoPart.Scale; }
        // over the object, moving has priority: a ring is grabbed only when very close (4 dip)
        bool inside = Inside(L, V.DipToDoc(dip), 0);
        if (Rings(L))
        {
            // axis rings (only their front halves can be grabbed)
            GizmoPart best = GizmoPart.None; double bd = inside ? 4 : 7;
            foreach (var g in new[] { GizmoPart.X, GizmoPart.Y, GizmoPart.Z })
            {
                var (pts, fr) = Ring(L, g);
                for (int i = 0; i < RingN; i++)
                {
                    if (!fr[i] || !fr[i + 1]) continue;
                    double d = SegDist(dip, pts[i], pts[i + 1]);
                    if (d < bd) { bd = d; best = g; }
                }
            }
            if (best != GizmoPart.None) return best;
        }
        if (Math.Abs(dc - RollR(L)) < 8) return GizmoPart.Roll;
        if (inside) return Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? GizmoPart.Free : GizmoPart.Body;
        if (dc < r) return GizmoPart.Free;
        return GizmoPart.None;
    }

    static double SegDist(Point p, Point a, Point b)
    {
        var ab = b - a; double l2 = ab.LengthSquared;
        double t = l2 < 1e-9 ? 0 : Math.Clamp(((p - a).X * ab.X + (p - a).Y * ab.Y) / l2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    /// <summary>The ring's tangent at the grabbed point: how far it moves on screen (dip) for a 1 radian rotation.</summary>
    Vector RingTangent(Layer L, GizmoPart g, Point dip)
    {
        var R = RotOf(L); var (u, v) = RingBasis(g); var ax = AxisVec(g);
        double bd = double.MaxValue; Vector3 bc = u;
        for (int i = 0; i < RingN; i++)
        {
            float a = i * MathF.PI * 2 / RingN;
            var cpt = u * MathF.Cos(a) + v * MathF.Sin(a);
            var q = R.Apply(cpt);
            if (q.Z < Obj3DRender.FrontZ - 0.02f) continue;
            double d = Dist(Proj(L, q), dip);
            if (d < bd) { bd = d; bc = cpt; }
        }
        var q0 = R.Apply(bc); var t = R.Apply(Vector3.Cross(ax, bc));
        const float e = 0.01f;
        Vector tan = (Proj(L, q0 + t * e) - Proj(L, q0)) / e;
        // if the ring is turned edge-on the tangent gets short: keep it from being too slow/unstable
        double min = RadiusDip(L) * 0.35;
        if (tan.Length < min) tan = tan.Length < 1e-6 ? new Vector(min, 0) : tan * (min / tan.Length);
        return tan;
    }

    static readonly Color[] AxisCol = { Color.FromRgb(0xE5, 0x48, 0x4D), Color.FromRgb(0x2F, 0xA8, 0x5E), Color.FromRgb(0x2F, 0x7B, 0xEA) };
    static readonly Pen[] axisPen = new Pen[3], axisPenHi = new Pen[3], axisPenBack = new Pen[3];
    static readonly Pen ringHalo = Frz(new Pen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), 4.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    static readonly Pen ringHaloHi = Frz(new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 6.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    static readonly Pen rollPen = Frz(new Pen(new SolidColorBrush(Color.FromArgb(200, 120, 126, 138)), 1.6));
    static readonly Pen rollPenHi = Frz(new Pen(new SolidColorBrush(Color.FromArgb(235, 70, 76, 88)), 2.8));
    static readonly Pen sphPen = Frz(new Pen(new SolidColorBrush(Color.FromArgb(90, 120, 126, 138)), 1));

    static void AxisPens()
    {
        if (axisPen[0] != null) return;
        for (int i = 0; i < 3; i++)
        {
            var b = new SolidColorBrush(AxisCol[i]); b.Freeze();
            axisPen[i] = Frz(new Pen(b, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
            axisPenHi[i] = Frz(new Pen(b, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
            var bb = new SolidColorBrush(Color.FromArgb(95, AxisCol[i].R, AxisCol[i].G, AxisCol[i].B)); bb.Freeze();
            axisPenBack[i] = Frz(new Pen(bb, 1.2) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) });
        }
    }

    static StreamGeometry Poly(Point[] pts, bool[] fr, bool front)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            bool open = false;
            for (int i = 0; i < pts.Length; i++)
            {
                if (fr[i] != front) { open = false; continue; }
                if (!open) { ctx.BeginFigure(pts[i], false, false); open = true; }
                else ctx.LineTo(pts[i], true, true);
            }
        }
        g.Freeze();
        return g;
    }

    /// <summary>Gizmo of the selected object: X/Y/Z rings (rotate with the object), outer roll ring, thin sphere outline.</summary>
    void Gizmo(DrawingContext dc, Layer L, bool active)
    {
        AxisPens();
        var c = CenterDip(L);
        double r = RadiusDip(L);
        if (r < 10) return;
        var g = active ? (mode == Mode.Rotate && (rollMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ? GizmoPart.Roll : gizDrag) : gizHover;
        bool dragging = active && moved;
        var corners = Corners(L);
        if (dragging && mode is Mode.Move or Mode.Scale)
        {
            // moving/resizing: only the outline and the handles
            dc.DrawEllipse(null, sphPen, c, r, r);
            CornerHandles(dc, corners, mode == Mode.Scale ? scaleCorner : -1);
            if (mode == Mode.Scale)
                OverlayView.Pill(dc, V, $"{(int)MathF.Round(Math.Max(L.Bmp.Width, L.Bmp.Height) * L.Scale)} px", new Point(c.X, c.Y + RollR(L) + 22));
            return;
        }

        // sphere outline (free rotation area)
        dc.DrawEllipse(g == GizmoPart.Free ? new SolidColorBrush(Color.FromArgb(18, 120, 140, 170)) : null, sphPen, c, r, r);
        // outer ring: roll (with two-way curved arrow marks on it)
        double rr = RollR(L);
        dc.DrawEllipse(null, Halo, c, rr, rr);
        dc.DrawEllipse(null, g == GizmoPart.Roll ? rollPenHi : rollPen, c, rr, rr);
        foreach (var am in new[] { -50.0, 130.0 }) TurnMark(dc, c, rr, am, g == GizmoPart.Roll);

        // axis rings: back halves faded, front halves solid; semi-transparent until hovered (so they don't cover the object/paint)
        if (Rings(L))
        {
            var rings = new[] { GizmoPart.X, GizmoPart.Y, GizmoPart.Z }.Select(a => (a, Ring(L, a))).ToArray();
            dc.PushOpacity(0.45);
            foreach (var (a, (pts, fr)) in rings)
                if (a != g) dc.DrawGeometry(null, axisPenBack[(int)a - (int)GizmoPart.X], Poly(pts, fr, false));
            dc.Pop();
            foreach (var (a, (pts, fr)) in rings.OrderBy(x => x.a == g ? 1 : 0))
            {
                bool hi = a == g;
                if (dragging && (g is GizmoPart.X or GizmoPart.Y or GizmoPart.Z) && !hi) continue; // while rotating on one axis, hide the others
                var geo = Poly(pts, fr, true);
                if (!hi) dc.PushOpacity(0.45);
                else dc.DrawGeometry(null, axisPenBack[(int)a - (int)GizmoPart.X], Poly(pts, fr, false));
                dc.DrawGeometry(null, hi ? ringHaloHi : ringHalo, geo);
                dc.DrawGeometry(null, hi ? axisPenHi[(int)a - (int)GizmoPart.X] : axisPen[(int)a - (int)GizmoPart.X], geo);
                if (!hi) dc.Pop();
            }
        }

        CornerHandles(dc, corners, g == GizmoPart.Scale ? scaleCorner : -1);

        var pill = new Point(c.X, Math.Max(c.Y + rr, corners.Max(q => q.Y)) + 22);
        if (dragging)
        {
            var o = L.Obj3D;
            OverlayView.Pill(dc, V, $"↔ {o.Yaw:0}°   ↕ {o.Pitch:0}°   ⟲ {o.Roll:0}°", pill);
        }
        else if (!active && g != GizmoPart.None)
            OverlayView.Pill(dc, V, g switch
            {
                GizmoPart.Free => Loc.T("otool.hint_free"),
                GizmoPart.Roll => Loc.T("otool.hint_roll"),
                GizmoPart.Body => Loc.T("otool.hint_move"),
                GizmoPart.Scale => Loc.T("otool.hint_scale"),
                _ => Loc.T("otool.hint_axis"),
            }, pill);
        else if (!active && IsPending(L))
            OverlayView.Pill(dc, V, Loc.T("otool.hint_enter"), pill);
        else if (!active && hintCount <= 3 && r > 30)
            OverlayView.Pill(dc, V, Loc.T("otool.hint_gizmo"), pill);
    }

    static readonly Pen handlePen = Frz(new Pen(new SolidColorBrush(Color.FromArgb(235, 70, 76, 88)), 1.3));
    static readonly Brush handleFill = Frz(new SolidColorBrush(Colors.White));

    /// <summary>Square resize handles on the corners (hi: the hovered/grabbed one, filled with the accent color).</summary>
    static void CornerHandles(DrawingContext dc, Point[] pts, int hi)
    {
        for (int i = 0; i < pts.Length; i++)
        {
            double h = i == hi ? 6 : 5;
            var rc = new Rect(pts[i].X - h, pts[i].Y - h, 2 * h, 2 * h);
            dc.DrawRectangle(null, HaloThin, rc);
            dc.DrawRectangle(i == hi ? OverlayView.Accent : handleFill, handlePen, rc);
        }
    }

    static readonly Pen markHalo = Frz(new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 5.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen markPen = Frz(new Pen(new SolidColorBrush(Color.FromArgb(230, 70, 76, 88)), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Brush markFill = Frz(new SolidColorBrush(Color.FromArgb(235, 70, 76, 88)));
    static Brush Frz(Brush b) { b.Freeze(); return b; }

    /// <summary>Short double-headed arc on the outer ring: "turn this ring to roll".</summary>
    static void TurnMark(DrawingContext dc, Point c, double r, double midDeg, bool hi)
    {
        const double span = 16;
        double a0 = (midDeg - span) * Math.PI / 180, a1 = (midDeg + span) * Math.PI / 180;
        Point P(double a, double rad) => new(c.X + Math.Cos(a) * rad, c.Y + Math.Sin(a) * rad);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(a0, r), false, false);
            ctx.ArcTo(P(a1, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, markHalo, g);
        dc.DrawGeometry(null, hi ? rollPenHi : markPen, g);
        // arrowheads (along the arc tangent)
        foreach (var (a, dir) in new[] { (a1, 1.0), (a0, -1.0) })
        {
            var tip = P(a + dir * 5.5 / r, r);
            var t = new Vector(-Math.Sin(a) * dir, Math.Cos(a) * dir); var n = new Vector(Math.Cos(a), Math.Sin(a));
            var head = new StreamGeometry();
            using (var ctx = head.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(tip - t * 7 + n * 4.5, true, true);
                ctx.LineTo(tip - t * 7 - n * 4.5, true, true);
            }
            head.Freeze();
            dc.DrawGeometry(markFill, new Pen(Brushes.White, 1.2), head);
        }
    }

    /// <summary>Unselected 3D object under the mouse: a thin ring (selected on click).</summary>
    void HotRing(DrawingContext dc, Layer L)
    {
        var c = CenterDip(L);
        double r = RadiusDip(L) + 3;
        if (r < 10) return;
        dc.PushOpacity(0.85);
        dc.DrawEllipse(null, Halo, c, r, r);
        dc.DrawEllipse(null, ringPen, c, r, r);
        dc.Pop();
    }

    // ---------------- color / material ----------------

    static long lastStyleId; static readonly WeakReference<Layer> lastStyleL = new(null); static readonly WeakReference<Doc> lastStyleD = new(null);
    static DateTime lastStyleT;

    /// <summary>Changes the active 3D object's color/material (undoable). Consecutive changes while dragging the color
    /// merge into a single step.</summary>
    public static void Restyle(Doc d, Layer L, SKColor color, bool gloss, bool merge = true)
    {
        if (L?.Obj3D == null) return;
        color = color.WithAlpha(255);
        if (L.Obj3D.Color == color && L.Obj3D.Gloss == gloss) return;
        if (merge && lastStyleL.TryGetTarget(out var pl) && pl == L && lastStyleD.TryGetTarget(out var pd) && pd == d
            && d.Undo.CurrentId == lastStyleId && lastStyleId != 0 && (DateTime.Now - lastStyleT).TotalSeconds < 1.5)
            d.Undo.Undo(); // undo the previous intermediate step, merge into one step
        var before = d.Capture();
        bool wasGloss = L.Obj3D.Gloss;
        var info = L.Obj3D with { Color = color, Gloss = gloss };
        var (painted, xf) = Adopt(L, ref info);
        if (xf is SKMatrix m) L.Xf = m;
        if (painted) Painter.MainWindow.Current?.Toast(PaintedMsg);
        L.Bmp = Mine(Obj3DRender.Render(info));
        L.Obj3D = info;
        L.TouchAll();
        DocOps.Commit(d, gloss != wasGloss ? Loc.T("otool.surface") : Loc.T("otool.color"), before);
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

    /// <summary>Low-quality intermediate images rendered while dragging the light (not in the undo history; disposed when a new one arrives).</summary>
    static readonly HashSet<SKBitmap> lightLive = new();

    /// <summary>Changes the light direction of all 3D objects in the scene. If before is given, renders at full quality and (if anything
    /// changed) records a single undo step; while dragging, before=null: fast, low-quality intermediate rendering. Objects that were
    /// painted/erased on are not re-rendered (so the edits aren't lost). Returns the number of objects whose light changed.</summary>
    public static int Relight(Doc d, float lx, float ly, DocState before)
    {
        bool final = before != null;
        int n = 0, skipped = 0;
        foreach (var L in d.Layers)
        {
            if (L.Obj3D == null) continue;
            var (tx, ty) = LocalLight(L, lx, ly);
            bool isLive = lightLive.Contains(L.Bmp);
            if (L.Obj3D.LX == tx && L.Obj3D.LY == ty && !(final && isLive)) continue;
            var info = L.Obj3D with { LX = tx, LY = ty };
            var (painted, xf) = Adopt(L, ref info);
            if (painted) { skipped++; continue; }
            if (xf is SKMatrix m) L.Xf = m;
            var old = L.Bmp;
            var nb = final ? Obj3DRender.Render(info) : Obj3DRender.Render(info, Obj3DRender.Quality(info.Size, true));
            L.Bmp = Mine(nb);
            if (!final) lightLive.Add(nb);
            if (isLive) { lightLive.Remove(old); old.Dispose(); }
            L.Obj3D = info;
            L.TouchAll();
            n++;
        }
        if (final)
        {
            if (n > 0) DocOps.Commit(d, Loc.T("otool.light_dir"), before);
            if (skipped > 0) Painter.MainWindow.Current?.Toast(skipped == 1
                ? Loc.T("otool.light_skipped_one")
                : Loc.F("otool.light_skipped", skipped));
        }
        return n;
    }

    /// <summary>Hit test for the middle button: returns the topmost visible layer at the point if it's a 3D object; null if another
    /// layer (photo, text…) covers it (so the middle button pans the canvas).</summary>
    Layer HitObjVisible(SKPoint doc)
    {
        float tol = (float)(4 / Math.Max(1e-4, V.DipPerDoc));
        for (int i = D.Layers.Count - 1; i >= 0; i--)
        {
            var L = D.Layers[i];
            if (!L.Visible || L.EditHidden || L.Opacity <= 0.02f || L.Bmp == null) continue;
            if (L.Obj3D != null) { if (Inside(L, doc, tol)) return L; }
            else if (Inside(L, doc, 0)) return null;
        }
        return null;
    }

    /// <summary>With the middle button (Blender habit) starts freely rotating the 3D object under the mouse, whatever tool is selected.</summary>
    public bool MiddleDown(ToolInput p)
    {
        if (D == null) return false;
        var L = HitObjVisible(p.Doc);
        if (L == null) return false;
        if (V.Tool == this) CommitPending(L);
        if (!D.Layers.Contains(L)) return false;
        downDip = lastDip = p.Dip; moved = false;
        dismissed = null; wasSel = true;
        if (D.Active != L) DocOps.SetActive(D, L);
        liveSum = liveMax = 0; liveN = 0; renderQueued = false;
        mode = Mode.Rotate; rl = L; before = D.Capture(); cur = L.Obj3D; live = null; rollMode = p.Shift;
        gizDrag = GizmoPart.Free; gizHover = GizmoPart.Free;
        (pendPainted, pendXf) = Adopt(L, ref cur);
        baseXf = pendXf ?? L.Xf;
        rot = M3.Euler(cur.Yaw, cur.Pitch, cur.Roll);
        lastAng = Angle(p.Dip);
        var xf = pendXf ?? L.Xf;
        double sc = Math.Sqrt(Math.Abs(xf.ScaleX * xf.ScaleY - xf.SkewX * xf.SkewY));
        degPerDip = 180.0 / Math.Max(80, 2 * SilR * cur.Size * sc * V.DipPerDoc);
        hot = L;
        return true;
    }

    // ---------------- cursor ----------------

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

/// <summary>Painting on a 3D object's surface with the Draw brushes: the brush mark is projected from the screen onto the surface and,
/// when the stroke ends, baked into the object-space texture (the paint stays on the surface when the object rotates). While dragging
/// only the area under new dabs is re-rendered at full quality; a single undo step. With a selection, only its inside is painted.</summary>
public sealed unsafe class Obj3DPaint
{
    readonly Doc D; readonly Layer L; readonly MainWindow W;
    readonly DocState before;
    readonly SKMatrix origXf;
    readonly Obj3DInfo info;
    readonly int size;
    readonly SKColor color; readonly float opacity, hard, sizeDoc; readonly bool erase;
    readonly List<Dab3D> dabs = new();
    readonly byte[] mask;
    readonly SKMatrix toLocal;
    readonly float c0, K;
    readonly int[] sat;      // summed-area table of the object's silhouette ((size+1)², count of filled pixels)
    SKPoint? last;
    SKBitmap live;           // painted copy of the layer (updated in place)
    bool shown, scheduled, adopted, pendPainted, ended;
    readonly bool quiet;
    SKRectI dirty = SKRectI.Empty, all = SKRectI.Empty;
    readonly System.Diagnostics.Stopwatch since = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Live rendering timings of the last stroke (for measurement).</summary>
    public static double LastAvgMs, LastMaxMs, LastFinalMs, LastBeginMs; public static int LastRenders, LastDabs;
    double sumMs, maxMs; int renders;

    public SKPoint Last => last ?? default;
    public bool Missed => dabs.Count == 0;

    public static float Hardness(BrushKind k) => k switch
    {
        BrushKind.Spray => 0f, BrushKind.Watercolor => 0.35f, BrushKind.Pastel => 0.6f, BrushKind.Brush => 0.8f, BrushKind.Oil => 0.85f,
        BrushKind.Eraser => 0.8f, _ => 0.95f
    };

    /// <summary>L: the 3D object layer to paint (null: the active layer). quiet: no warning if the object isn't touched (when the stroke also runs on the canvas).</summary>
    public static Obj3DPaint Begin(Doc d, Layer L, MainWindow w, BrushKind k, SKColor col, float size, float opacity, bool quiet = false) => new(d, L ?? d.Active, w, k, col, size, opacity, quiet);

    Obj3DPaint(Doc d, Layer l, MainWindow w, BrushKind k, SKColor col, float sz, float op, bool quiet)
    {
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        D = d; W = w; L = l; this.quiet = quiet;
        before = d.Capture();
        origXf = L.Xf;
        erase = k == BrushKind.Eraser;
        color = col.WithAlpha(255);
        opacity = Math.Clamp(op, 0.01f, 1f) * (erase ? 1 : col.Alpha / 255f);
        hard = Hardness(k);
        sizeDoc = Math.Max(1, sz);
        var inf = L.Obj3D;
        var (painted, xf) = Obj3DTool.Adopt(L, ref inf);
        info = inf; size = Math.Clamp(info.Size, 4, 4096);
        if (xf is SKMatrix m) { L.Xf = m; adopted = true; pendPainted = painted; }
        L.Xf.TryInvert(out toLocal);
        (c0, K) = Obj3DRender.Screen(size);
        // image of this pose: a copy of the layer's if it's our rendering, otherwise re-rendered
        live = !adopted && L.Bmp.Width == size && L.Bmp.Height == size ? L.Bmp.Copy() : Obj3DRender.Render(info);
        sat = Silhouette(live);
        if (d.Sel != null) mask = Mask(d.Sel, toLocal, size);
        d.Undo.BeginGroup(erase ? Loc.T("otool.erase") : Loc.T("otool.paint")); // undo is disabled while the stroke is in progress
        LastBeginMs = t0.Elapsed.TotalMilliseconds;
    }

    static int[] Silhouette(SKBitmap b)
    {
        int w = b.Width, h = b.Height, W1 = w + 1;
        var s = new int[W1 * (h + 1)];
        byte* p = (byte*)b.GetPixels(); int rb = b.RowBytes;
        for (int y = 0; y < h; y++)
        {
            int run = 0; byte* row = p + y * (long)rb;
            for (int x = 0; x < w; x++)
            {
                if (row[x * 4 + 3] >= 16) run++;
                s[(y + 1) * W1 + x + 1] = s[y * W1 + x + 1] + run;
            }
        }
        return s;
    }

    static byte[] Mask(SKPath sel, SKMatrix toLocal, int size)
    {
        using var bm = new SKBitmap(new SKImageInfo(size, size, SKColorType.Alpha8, SKAlphaType.Premul));
        bm.Erase(SKColors.Transparent);
        using (var c = new SKCanvas(bm))
        using (var pt = new SKPaint { IsAntialias = true, Color = SKColors.White })
        {
            c.SetMatrix(toLocal);
            c.DrawPath(sel, pt);
        }
        var res = new byte[size * size];
        byte* src = (byte*)bm.GetPixels();
        for (int y = 0; y < size; y++) System.Runtime.InteropServices.Marshal.Copy((IntPtr)(src + y * (long)bm.RowBytes), res, y * size, size);
        return res;
    }

    /// <summary>Number of filled pixels in [x0,x1)×[y0,y1).</summary>
    int Sum(int x0, int y0, int x1, int y1)
    {
        x0 = Math.Clamp(x0, 0, size); x1 = Math.Clamp(x1, 0, size); y0 = Math.Clamp(y0, 0, size); y1 = Math.Clamp(y1, 0, size);
        if (x0 >= x1 || y0 >= y1) return 0;
        int W1 = size + 1;
        return sat[y1 * W1 + x1] - sat[y0 * W1 + x1] - sat[y1 * W1 + x0] + sat[y0 * W1 + x0];
    }

    /// <summary>Does the dab circle touch the object's silhouette (row by row, using the summed-area table)?</summary>
    bool Touches(float x, float y, float r)
    {
        int y0 = (int)MathF.Floor(y - r), y1 = (int)MathF.Ceiling(y + r);
        if (Sum((int)MathF.Floor(x - r), y0, (int)MathF.Ceiling(x + r), y1) == 0) return false;
        for (int iy = Math.Max(0, y0); iy < Math.Min(size, y1); iy++)
        {
            float dy = MathF.Max(0, MathF.Abs(iy + 0.5f - y) - 0.5f);
            if (dy > r) continue;
            float hw = MathF.Sqrt(r * r - dy * dy) + 0.5f;
            if (Sum((int)MathF.Floor(x - hw), iy, (int)MathF.Ceiling(x + hw), iy + 1) > 0) return true;
        }
        return false;
    }

    /// <summary>Stamps dabs along the brush path up to the document point at ~0.3 radius spacing.</summary>
    public void Add(SKPoint doc)
    {
        if (last is not SKPoint a) { Dab(doc); last = doc; Kick(); return; }
        float step = Math.Max(0.75f, sizeDoc * 0.5f * 0.3f);
        float dist = SKPoint.Distance(a, doc);
        if (dist < step) return;
        int n = (int)(dist / step);
        for (int i = 1; i <= n; i++) Dab(a + new SKPoint((doc.X - a.X) * i * step / dist, (doc.Y - a.Y) * i * step / dist));
        last = a + new SKPoint((doc.X - a.X) * n * step / dist, (doc.Y - a.Y) * n * step / dist);
        Kick();
    }

    /// <summary>Shift+click: straight line from the end of the previous stroke.</summary>
    public void Line(SKPoint a, SKPoint b) { last = null; Add(a); Add(b); }

    void Dab(SKPoint doc)
    {
        var lp = toLocal.MapPoint(doc);
        float sc = MathF.Sqrt(MathF.Abs(L.Xf.ScaleX * L.Xf.ScaleY - L.Xf.SkewX * L.Xf.SkewY));
        float rLocal = Math.Max(0.5f, sizeDoc / 2 / Math.Max(1e-4f, sc));
        if (!Touches(lp.X, lp.Y, rLocal)) return;
        dabs.Add(new Dab3D((lp.X - c0) / K, -(lp.Y - c0) / K, rLocal / K));
        var r = new SKRectI((int)MathF.Floor(lp.X - rLocal) - 2, (int)MathF.Floor(lp.Y - rLocal) - 2, (int)MathF.Ceiling(lp.X + rLocal) + 2, (int)MathF.Ceiling(lp.Y + rLocal) + 2);
        r = SKRectI.Intersect(r, new SKRectI(0, 0, size, size));
        if (!r.IsEmpty) dirty = dirty.IsEmpty ? r : SKRectI.Union(dirty, r);
    }

    /// <summary>Live rendering: at low priority so consecutive mouse events coalesce; still renders if events keep pouring in for a long time.</summary>
    void Kick()
    {
        if (dirty.IsEmpty) return;
        if (since.ElapsedMilliseconds > 24) { Flush(); return; }
        if (scheduled) return;
        scheduled = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { scheduled = false; if (!ended) Flush(); }));
    }

    Paint3D Stroke() => new(color, opacity, erase, hard, info.Yaw, info.Pitch, info.Roll, dabs.ToArray()) { Mask = mask };

    /// <summary>Puts the painted copy on the layer (at the first dab).</summary>
    void Show()
    {
        if (shown) return;
        shown = true;
        if (pendPainted) { W?.Toast(Obj3DTool.PaintedMsg); pendPainted = false; }
        L.Bmp = Obj3DTool.Mine(live); L.Obj3D = info;
        L.TouchAll();
        D.NotifyPixels(L.DocBounds);
    }

    internal void Flush()
    {
        if (dirty.IsEmpty || ended || L.Obj3D == null) return;
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        Show();
        var r = dirty; dirty = SKRectI.Empty;
        Obj3DRender.Render(info, 0, Stroke(), live, r);
        all = all.IsEmpty ? r : SKRectI.Union(all, r);
        D.NotifyLayerPixels(L, r);
        double ms = t0.Elapsed.TotalMilliseconds; sumMs += ms; maxMs = Math.Max(maxMs, ms); renders++;
        since.Restart();
    }

    public void End()
    {
        if (ended) return;
        ended = true; scheduled = false;
        D.Undo.EndGroup();
        if (dabs.Count == 0)
        {
            if (adopted) { L.Xf = origXf; L.TouchAll(); D.NotifyPixels(L.DocBounds); }
            if (!shown) live.Dispose();
            if (!quiet) W?.Toast(Loc.T("otool.brush_missed"));
            LastDabs = 0;
            return;
        }
        var t0 = System.Diagnostics.Stopwatch.StartNew();
        Show();
        if (!dirty.IsEmpty) { all = all.IsEmpty ? dirty : SKRectI.Union(all, dirty); dirty = SKRectI.Empty; }
        var tex = Obj3DRender.Bake(info.Kind, info.Paint, Stroke(), size);
        var fin = info with { Paint = tex };
        // re-render the area under the stroke from the texture (so it looks exactly like later renderings)
        Obj3DRender.Render(fin, 0, null, live, all);
        L.Obj3D = fin;
        D.NotifyLayerPixels(L, all);
        LastFinalMs = t0.Elapsed.TotalMilliseconds;
        LastAvgMs = renders > 0 ? sumMs / renders : 0; LastMaxMs = maxMs; LastRenders = renders; LastDabs = dabs.Count;
        DocOps.Commit(D, erase ? Loc.T("otool.erase") : Loc.T("otool.paint"), before);
    }

    // ---------------- target layer ----------------

    static bool Plain(Layer L) => L.Obj3D == null && L.Text == null && L.Vec == null;
    static bool Shown(Layer L) => L.Visible && L.Opacity > 0.02f && !L.EditHidden;

    /// <summary>Where the brush/bucket goes: (obj) the topmost visible 3D object under the point — if the active layer is flat, only those
    /// above it (like Paint 3D, you paint whichever object you touch) — or the active 3D object if the brush circle touches its edge (tolR);
    /// otherwise (plain) a flat drawing layer: the active layer if it isn't 3D, else the topmost flat pixel layer (drawn on the canvas).</summary>
    public static (Layer obj, Layer plain) Targets(Doc d, SKPoint doc, float tolR)
    {
        var A = d.Active;
        for (int i = d.Layers.Count - 1; i >= 0; i--)
        {
            var L = d.Layers[i];
            if (L == A && A.Obj3D == null) break;         // the active flat layer is above the objects below it
            if (!Shown(L)) continue;
            if (L.Obj3D != null)
            {
                if (Hits(L, doc)) return (L, null);
                continue;
            }
            if (AlphaAt(L, doc) >= 128) break;           // an opaque layer covers the ones below
        }
        if (A?.Obj3D != null && Shown(A) && tolR > 0 && NearSilhouette(A, doc, tolR)) return (A, null);
        if (A != null && A.Obj3D == null) return (null, A);
        for (int i = d.Layers.Count - 1; i >= 0; i--)
            if (Plain(d.Layers[i]) && d.Layers[i].Visible) return (null, d.Layers[i]);
        return (null, null);
    }

    /// <summary>Did a stroke started on the canvas reach a 3D object? (The topmost visible object above the `above` layer.)</summary>
    public static Layer ObjAt(Doc d, SKPoint doc, Layer above)
    {
        for (int i = d.Layers.Count - 1; i >= 0; i--)
        {
            var L = d.Layers[i];
            if (L == above) return null;
            if (!Shown(L)) continue;
            int a = AlphaAt(L, doc);
            if (L.Obj3D != null) { if (a >= 24 && Hits(L, doc)) return L; continue; }
            if (a >= 128) return null;
        }
        return null;
    }

    static int AlphaAt(Layer L, SKPoint doc)
    {
        if (!L.Xf.TryInvert(out var inv)) return 0;
        var lp = inv.MapPoint(doc);
        int x = (int)MathF.Floor(lp.X), y = (int)MathF.Floor(lp.Y);
        if (x < 0 || y < 0 || x >= L.Bmp.Width || y >= L.Bmp.Height) return L.IsBackground ? 255 : 0;
        return L.Bmp.GetPixel(x, y).Alpha;
    }

    /// <summary>Does the brush circle (document) touch the layer's visible pixels?</summary>
    static bool NearSilhouette(Layer L, SKPoint doc, float r)
    {
        if (!L.Xf.TryInvert(out var inv)) return false;
        var bm = L.Bmp;
        float rl = r / Math.Max(1e-4f, L.Scale);
        var lp = inv.MapPoint(doc);
        bool Hit(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            return ix >= 0 && iy >= 0 && ix < bm.Width && iy < bm.Height && bm.GetPixel(ix, iy).Alpha >= 24;
        }
        if (Hit(lp.X, lp.Y)) return true;
        for (float f = 0.33f; f <= 1.001f; f += 0.33f)
        {
            int n = Math.Max(8, (int)(rl * f * 0.8f));
            for (int i = 0; i < n; i++)
            {
                float a = i * MathF.PI * 2 / n;
                if (Hit(lp.X + MathF.Cos(a) * rl * f, lp.Y + MathF.Sin(a) * rl * f)) return true;
            }
        }
        return false;
    }

    /// <summary>Does the document point land on the 3D object's surface? (If the layer image was reprocessed by another operation —
    /// e.g. "Resize image" — the object's square is found from the content.)</summary>
    public static bool Hits(Layer L, SKPoint doc)
    {
        if (L?.Obj3D == null) return false;
        var info = L.Obj3D;
        var (_, xf) = Obj3DTool.Adopt(L, ref info);
        if (!(xf ?? L.Xf).TryInvert(out var inv)) return false;
        var lp = inv.MapPoint(doc);
        return Obj3DRender.Pick(info, lp.X, lp.Y) != null;
    }
}
