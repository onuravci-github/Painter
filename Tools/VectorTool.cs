using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>
/// 2D shapes and editable vector lines/curves.
/// Drag on an empty spot (or anywhere with Ctrl): new shape; click an empty spot: drop the selection, or if nothing is selected, place a default-size shape.
/// On the selected vector, drag the handles: edit points/corners; drag inside its box: move.
/// Click an unselected vector: select it (dragging over it draws a new shape, so shapes can be drawn on top of shapes).
/// The selected vector also has a rotate handle above its box (or drag just outside a corner of a shape).
/// With Settings.ObjectsOnNewLayer off, a new vector stays editable on a temporary layer until it is finished
/// (click elsewhere, Enter/Esc, tool change); then it is drawn into the layer that was selected (PendingObject).
/// </summary>
public sealed class VectorTool : Tool
{
    public override string Id => "vector";
    /// <summary>"line", "curve" or a shape from VecRender.Shapes.</summary>
    public string Kind = "line";
    /// <summary>Number of intermediate control points for a curve (1–3).</summary>
    public int CurvePoints = 1;

    static VectorTool current;           // single instance (MainWindow.TVec); Restyle reads the selection from here
    public VectorTool() { current = this; }

    enum Mode { None, Create, Point, Box, Move, Rotate }
    const int RotH = 100;    // hit value of the rotate handle
    Mode mode;
    bool active;
    DocState before;
    Layer L;                 // layer being edited / created
    Layer pick;              // unselected vector under the press: selected on click, a new shape is drawn on drag
    VecInfo start;           // vector at the start of the drag (with live points)
    SKBitmap startBmp;       // bitmap at the start of the drag (kept in the undo record; not disposed)
    VecInfo startRaw;        // the layer's stored vector (shifted together with Xf when moving)
    SKMatrix startXf;
    SKPoint downDoc;
    Point downDip;
    int hit;                 // point index or box handle (0..7)
    bool created, changed, hadSel;
    readonly PendingObject pend = new();   // new vector waiting to be drawn into the selected layer
    Layer dismissed;         // layer whose handles are hidden (deselected); forgotten when the active layer changes
    Cursor cursor = Cursors.Cross;
    float rotShown;

    // nudging with the arrow keys: consecutive presses merge into a single undo step
    Layer nudgeL; long nudgeId, nudgeT; float nudgeDx, nudgeDy;

    const double HitR = 9;

    public override Cursor Cursor => cursor;

    // ===================== helpers =====================

    static bool PureTranslation(SKMatrix m) =>
        MathF.Abs(m.ScaleX - 1) < 1e-4f && MathF.Abs(m.ScaleY - 1) < 1e-4f && MathF.Abs(m.SkewX) < 1e-4f && MathF.Abs(m.SkewY) < 1e-4f &&
        m.Persp0 == 0 && m.Persp1 == 0 && MathF.Abs(m.Persp2 - 1) < 1e-4f;

    sealed class LiveEntry { public VecInfo Src, Result; public SKMatrix Xf; public SKBitmap Bmp; public int W, H; }
    static readonly ConditionalWeakTable<Layer, LiveEntry> liveCache = new();

    /// <summary>
    /// The layer's current vector: if the layer was shifted with another tool (move), the points are shifted by the same amount.
    /// Null if the layer was rotated/scaled (no longer editable). The result is cached per layer
    /// (so the geometry isn't rebuilt on every event while the mouse moves).
    /// </summary>
    public static VecInfo Live(Layer L)
    {
        var v = L?.Vec;
        if (v == null || v.Pts == null || v.Pts.Length < 2 || L.Bmp == null) return null;
        var bmp = L.Bmp;
        if (liveCache.TryGetValue(L, out var e) && ReferenceEquals(e.Src, v) && ReferenceEquals(e.Bmp, bmp) && e.Xf.Equals(L.Xf) && e.W == bmp.Width && e.H == bmp.Height)
            return e.Result;
        var res = Compute(L, v);
        liveCache.AddOrUpdate(L, new LiveEntry { Src = v, Result = res, Xf = L.Xf, Bmp = bmp, W = bmp.Width, H = bmp.Height });
        return res;
    }

    static VecInfo Compute(Layer L, VecInfo v)
    {
        if (!PureTranslation(L.Xf)) return null;
        var r = VecRender.Bounds(v);
        if (Math.Abs(r.Width - L.Bmp.Width) > 2 || Math.Abs(r.Height - L.Bmp.Height) > 2) return null;   // painted on and enlarged with another tool
        float dx = L.Xf.TransX - r.Left, dy = L.Xf.TransY - r.Top;
        if (MathF.Abs(dx) < 1e-3f && MathF.Abs(dy) < 1e-3f) return v;
        return Shift(v, dx, dy);
    }

    static VecInfo Shift(VecInfo v, float dx, float dy) => v with { Pts = v.Pts.Select(q => new SKPoint(q.X + dx, q.Y + dy)).ToArray() };

    /// <summary>Angle in (-180, 180].</summary>
    public static float NormDeg(float a) { a %= 360; if (a > 180) a -= 360; if (a <= -180) a += 360; return a; }

    static SKPoint RotVec(SKPoint d, float deg)
    {
        float r = deg * MathF.PI / 180, c = MathF.Cos(r), s = MathF.Sin(r);
        return new SKPoint(d.X * c - d.Y * s, d.X * s + d.Y * c);
    }

    /// <summary>
    /// The vector after a document-space change m (move/rotate/uniform scale/flip; any affine change for lines and curves).
    /// Null if a shape can't express it (skew or non-uniform scale across its rotated axes).
    /// </summary>
    public static VecInfo Transform(VecInfo v, SKMatrix m)
    {
        if (v == null) return null;
        if (VecRender.IsLine(v.Kind)) return v with { Pts = v.Pts.Select(m.MapPoint).ToArray() };
        float a = m.ScaleX, b = m.SkewX, c = m.SkewY, d = m.ScaleY, det = a * d - b * c;
        float tol = 1e-3f * MathF.Max(1, MathF.Max(MathF.Abs(a), MathF.Abs(c)));
        var box = VecRender.Box(v);
        var c0 = new SKPoint(box.MidX, box.MidY);
        var c1 = m.MapPoint(c0);
        if (det > 0 && MathF.Abs(a - d) < tol && MathF.Abs(b + c) < tol)
        {
            // rotation + uniform scale: the box keeps its shape, the shape's own rotation grows
            float sc = MathF.Sqrt(det), th = MathF.Atan2(c, a) * 180 / MathF.PI;
            return v with { Pts = v.Pts.Select(q => new SKPoint(c1.X + (q.X - c0.X) * sc, c1.Y + (q.Y - c0.Y) * sc)).ToArray(), Rot = NormDeg(v.Rot + th) };
        }
        if (det < 0 && MathF.Abs(a + d) < tol && MathF.Abs(b - c) < tol)
        {
            // mirror: m = s·R(θ)·flipY, and R(θ)·flipY·R(rot) = R(θ − rot)·flipY → the points are mirrored vertically in the box
            float sc = MathF.Sqrt(-det), th = MathF.Atan2(c, a) * 180 / MathF.PI;
            return v with { Pts = v.Pts.Select(q => new SKPoint(c1.X + (q.X - c0.X) * sc, c1.Y - (q.Y - c0.Y) * sc)).ToArray(), Rot = NormDeg(th - v.Rot) };
        }
        return null;
    }

    /// <summary>A shape resized in its own (rotated) frame: s maps the unrotated box to the new one; the opposite side stays in place.</summary>
    public static VecInfo ScaleLocal(VecInfo v, SKMatrix s)
    {
        if (v == null) return null;
        var q = v.Pts.Select(s.MapPoint).ToArray();
        return v with { Pts = KeepAnchor(v, q) };
    }

    /// <summary>New points q of a rotated shape (given in its unrotated frame) are shifted so the shape rotates around the
    /// old center: what stays fixed in the unrotated frame also stays fixed on the canvas.</summary>
    static SKPoint[] KeepAnchor(VecInfo v, SKPoint[] q)
    {
        if (v.Rot == 0 || VecRender.IsLine(v.Kind)) return q;
        var b0 = VecRender.Box(v); var bq = VecRender.Box(q[0], q[^1]);
        var dc = new SKPoint(bq.MidX - b0.MidX, bq.MidY - b0.MidY);
        var t = RotVec(dc, v.Rot) - dc;
        return q.Select(p => p + t).ToArray();
    }

    /// <summary>Box (unrotated, document) of the vector's handles: the shape's box, or the bounds of a line's points.</summary>
    static SKRect HBox(VecInfo v)
    {
        if (!VecRender.IsLine(v.Kind)) return VecRender.Box(v);
        float l = v.Pts.Min(p => p.X), t = v.Pts.Min(p => p.Y), r = v.Pts.Max(p => p.X), b = v.Pts.Max(p => p.Y);
        return new SKRect(l, t, r, b);
    }

    /// <summary>Color rules: fill = the color; stroke = 35% darker if there is a fill, otherwise the color itself. If both are off, fill.</summary>
    static VecInfo Styled(string kind, SKPoint[] pts, SKColor color, float width, bool fill, bool stroke)
    {
        if (VecRender.IsLine(kind)) return new VecInfo(kind, pts, color, color, true, false, width);
        if (!fill && !stroke) fill = true;
        return new VecInfo(kind, pts, stroke ? (fill ? VecRender.Darker(color) : color) : color, color, stroke, fill, width);
    }

    VecInfo NewInfo(SKPoint[] pts) => Styled(Kind, pts, W.Color, W.Settings.ShapeWidth, W.Settings.ShapeFill, W.Settings.ShapeStroke);

    /// <summary>Redraws the layer with the given vector (doesn't record undo). keep: bitmap that must not be disposed (held by undo).</summary>
    public static void Redraw(Doc d, Layer L, VecInfo v, SKBitmap keep) => Apply(d, L, v, keep);

    /// <summary>Redraws the layer with the given vector (doesn't record undo).</summary>
    static void Apply(Doc d, Layer L, VecInfo v, SKBitmap keep)
    {
        var oldBounds = L.DocBounds;
        var bmp = VecRender.Render(v, out var o);
        var old = L.Bmp;
        L.Bmp = bmp;
        L.Xf = DocOps.T(o.X, o.Y);
        L.Vec = v;
        L.TouchAll();
        if (old != null && old != keep && old != bmp) old.Dispose();   // intermediate frames of a drag
        var nb = L.DocBounds;
        nb.Union(oldBounds);
        d.NotifyPixels(nb);
    }

    /// <summary>The vector layer whose handles are shown (selected) and its live vector; otherwise (null, null).</summary>
    (Layer l, VecInfo v) Sel()
    {
        var a = D?.Active;
        if (a == null) return default;
        if (dismissed != null && dismissed != a) dismissed = null;      // another layer became active: the deselection is forgotten
        if (a == dismissed || !a.Visible || a.EditHidden) return default;
        var v = Live(a);
        return v == null ? default : (a, v);
    }

    /// <summary>The vector layer whose handles are shown (null if the tool isn't active).</summary>
    public static Layer Selected => current != null && current.active ? current.Sel().l : null;

    Point Dip(SKPoint p) => V.DocToDip(p);
    static SKPoint BoxCenter(VecInfo v) { var b = VecRender.Box(v); return new SKPoint(b.MidX, b.MidY); }

    static SKPoint[] BoxCorners(SKRect r) => new SKPoint[]
    {
        new(r.Left, r.Top), new(r.MidX, r.Top), new(r.Right, r.Top), new(r.Right, r.MidY),
        new(r.Right, r.Bottom), new(r.MidX, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.MidY)
    };

    static Cursor BoxCursor(int i) => i switch { 0 or 4 => Cursors.SizeNWSE, 2 or 6 => Cursors.SizeNESW, 1 or 5 => Cursors.SizeNS, _ => Cursors.SizeWE };

    /// <summary>Box handles of a shape on the canvas (rotated with the shape).</summary>
    static SKPoint[] Corners(VecInfo v)
    {
        var m = VecRender.RotMatrix(v);
        return BoxCorners(VecRender.Box(v)).Select(m.MapPoint).ToArray();
    }

    /// <summary>Rotate handle: 30 DIP beyond the top edge's middle (away from the center).</summary>
    Point RotDip(VecInfo v)
    {
        var b = HBox(v);
        var m = VecRender.RotMatrix(v);
        var c = Dip(m.MapPoint(new SKPoint(b.MidX, b.MidY))); var top = Dip(m.MapPoint(new SKPoint(b.MidX, b.Top)));
        Vector dir = top - c;
        if (dir.Length < 1) dir = new Vector(0, -1); else dir /= dir.Length;
        return top + dir * 30;
    }

    /// <summary>For tests: rotate handle and center of the selected vector (DIP).</summary>
    internal (Point handle, Point center)? RotHandle()
    {
        var (ed, v) = Sel();
        if (ed == null) return null;
        var b = HBox(v);
        return (RotDip(v), Dip(VecRender.RotMatrix(v).MapPoint(new SKPoint(b.MidX, b.MidY))));
    }

    /// <summary>Handle hit: the point index on a line, 0..7 on a shape, RotH for rotation; otherwise -1.</summary>
    int HitHandle(VecInfo v, Point dip)
    {
        int best = -1; double bd = HitR + 0.5;
        if (VecRender.IsLine(v.Kind))
        {
            for (int i = 0; i < v.Pts.Length; i++) { double dd = Dist(Dip(v.Pts[i]), dip); if (dd < bd) { bd = dd; best = i; } }
            if (best < 0 && Dist(RotDip(v), dip) < 11) return RotH;
            return best;
        }
        var c = Corners(v);
        for (int i = 0; i < 8; i++) { double dd = Dist(Dip(c[i]), dip); if (dd < bd) { bd = dd; best = i; } }
        if (best >= 0) return best;
        if (Dist(RotDip(v), dip) < 11) return RotH;
        // just outside a corner: rotate
        if (!InBox(v, V.DipToDoc(dip), 0))
            for (int i = 0; i < 8; i += 2) { double dd = Dist(Dip(c[i]), dip); if (dd >= HitR && dd < 24) return RotH; }
        return -1;
    }

    /// <summary>Is the document point inside the shape's (rotated) box, grown by pad?</summary>
    static bool InBox(VecInfo v, SKPoint doc, float pad)
    {
        if (!VecRender.RotMatrix(v).TryInvert(out var inv)) return false;
        return SKRect.Inflate(VecRender.Box(v), pad, pad).Contains(inv.MapPoint(doc));
    }

    /// <summary>Is it the selected vector's body (inside the box for a shape, near the line for a line)?</summary>
    bool HitBody(VecInfo v, SKPoint doc)
    {
        if (VecRender.IsLine(v.Kind))
        {
            using var g = VecRender.Geometry(v);
            double tol = Math.Max(HitR, v.Width / 2 * V.DipPerDoc + 3) / V.DipPerDoc;
            return NearPath(g, doc, (float)tol);
        }
        return InBox(v, doc, (float)(4 / V.DipPerDoc));
    }

    static bool NearPath(SKPath g, SKPoint q, float tol)
    {
        // split the path into short line segments and measure the distance
        using var meas = new SKPathMeasure(g, false);
        float len = meas.Length;
        if (len < 1e-3f) return SKPoint.Distance(g.Points.Length > 0 ? g.Points[0] : default, q) <= tol;
        int n = Math.Clamp((int)(len / 3), 8, 2000);
        meas.GetPosition(0, out var prev);
        for (int i = 1; i <= n; i++)
        {
            meas.GetPosition(len * i / n, out var cur);
            if (SegDist(q, prev, cur) <= tol) return true;
            prev = cur;
        }
        return false;
    }

    static float SegDist(SKPoint p, SKPoint a, SKPoint b)
    {
        var ab = b - a; float l2 = ab.X * ab.X + ab.Y * ab.Y;
        float t = l2 < 1e-6f ? 0 : Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / l2, 0, 1);
        return SKPoint.Distance(p, new SKPoint(a.X + ab.X * t, a.Y + ab.Y * t));
    }

    /// <summary>Largest alpha in the layer bitmap around the document point (radius r pixels).</summary>
    static int AlphaAt(Layer l, SKPoint doc, int r)
    {
        var bmp = l.Bmp;
        if (bmp == null || !l.Xf.TryInvert(out var inv)) return 0;
        var q = inv.MapPoint(doc);
        int cx = (int)MathF.Floor(q.X), cy = (int)MathF.Floor(q.Y);
        if (cx < -r || cy < -r || cx >= bmp.Width + r || cy >= bmp.Height + r) return 0;
        int best = 0;
        if (bmp.BytesPerPixel != 4)
        {
            for (int y = cy - r; y <= cy + r; y++) for (int x = cx - r; x <= cx + r; x++)
                    if (x >= 0 && y >= 0 && x < bmp.Width && y < bmp.Height && (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r)
                        best = Math.Max(best, bmp.GetPixel(x, y).Alpha);
            return best;
        }
        var span = bmp.GetPixelSpan();
        int rb = bmp.RowBytes;
        for (int y = Math.Max(0, cy - r); y <= Math.Min(bmp.Height - 1, cy + r); y++)
            for (int x = Math.Max(0, cx - r); x <= Math.Min(bmp.Width - 1, cx + r); x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) > r * r) continue;
                int a = span[y * rb + x * 4 + 3];
                if (a > best) { best = a; if (best == 255) return best; }
            }
        return best;
    }

    /// <summary>
    /// The topmost editable vector layer at the point: checks the shape's actually painted pixels, not its box
    /// (the empty corners of a crescent/checkmark don't count). Null if a non-vector layer (photo etc.) above is opaque at that point.
    /// </summary>
    Layer VectorAt(SKPoint doc)
    {
        int lineR = (int)Math.Clamp(Math.Ceiling(5 / V.DipPerDoc), 1, 8);   // so thin lines can be grabbed too
        for (int i = D.Layers.Count - 1; i >= 0; i--)
        {
            var l = D.Layers[i];
            if (!l.Visible || l.EditHidden || l.Bmp == null || l.Opacity <= 0.02f) continue;
            var b = l.DocBounds; b.Inflate(lineR, lineR);
            if (!b.Contains(doc)) continue;
            var v = Live(l);
            if (v != null)
            {
                if (AlphaAt(l, doc, VecRender.IsLine(v.Kind) ? lineR : 0) >= 24) return l;
                continue;
            }
            if (AlphaAt(l, doc, 0) * l.Opacity >= 128) return null;          // covered
        }
        return null;
    }

    /// <summary>True if the selected vector isn't below the topmost vector at the point and its body is there (drag: move).</summary>
    bool OnSelectedBody(Layer ed, VecInfo v, Layer top, SKPoint doc) =>
        ed != null && (top == null || top == ed || D.Layers.IndexOf(top) < D.Layers.IndexOf(ed)) && HitBody(v, doc);

    static SKPoint Snap45(SKPoint a, SKPoint q)
    {
        var d = q - a;
        double ang = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
        float len = d.Length;
        return a + new SKPoint((float)Math.Cos(ang) * len, (float)Math.Sin(ang) * len);
    }

    static SKPoint Square(SKPoint a, SKPoint q)
    {
        var d = q - a;
        float s = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        return a + new SKPoint((d.X < 0 ? -1 : 1) * s, (d.Y < 0 ? -1 : 1) * s);
    }

    /// <summary>Points of a new line/curve/shape (dragged from a to b).</summary>
    SKPoint[] CreatePoints(SKPoint a, SKPoint b, bool shift)
    {
        if (Kind == "line") return new[] { a, shift ? Snap45(a, b) : b };
        if (Kind == "curve")
        {
            if (shift) b = Snap45(a, b);
            int k = Math.Clamp(CurvePoints, 1, 3);
            var d = b - a; float len = d.Length;
            var nrm = len < 1e-3f ? new SKPoint(0, -1) : new SKPoint(d.Y / len, -d.X / len);
            float amp = len * (k == 1 ? 0.28f : k == 2 ? 0.2f : 0.15f);
            var pts = new SKPoint[k + 2];
            pts[0] = a; pts[^1] = b;
            for (int i = 1; i <= k; i++)
            {
                float t = i / (float)(k + 1);
                float s = (i % 2 == 1 ? 1 : -1) * amp;
                pts[i] = new SKPoint(a.X + d.X * t + nrm.X * s, a.Y + d.Y * t + nrm.Y * s);
            }
            return pts;
        }
        return new[] { a, shift ? Square(a, b) : b };
    }

    static string MoveName(string kind) => kind == "line" ? Loc.T("vtool.move_line") : kind == "curve" ? Loc.T("vtool.move_curve") : Loc.T("vtool.move_shape");

    // ===================== mouse =====================

    public override void Activate() { active = true; }

    public override void Down(ToolInput p)
    {
        if (p.Alt) { W.PickColorAt(p.Doc); return; }
        mode = Mode.None; created = changed = false; pick = null;
        downDoc = p.Doc; downDip = p.Dip;
        hadSel = Sel().l != null;

        if (!p.Ctrl)                       // Ctrl: always a new shape
        {
            var (ed, v) = Sel();
            if (ed != null)
            {
                int h = HitHandle(v, p.Dip);
                if (h == RotH) { Begin(ed, v, Mode.Rotate); hit = h; return; }
                if (h >= 0) { Begin(ed, v, VecRender.IsLine(v.Kind) ? Mode.Point : Mode.Box); hit = h; return; }
            }
            var top = VectorAt(p.Doc);
            if (OnSelectedBody(ed, v, top, p.Doc)) { Begin(ed, v, Mode.Move); return; }
            pick = top;
        }
        // pressed elsewhere: a new vector waiting for its layer is finished first
        if (pick == null || !pend.Is(pick))
        {
            if (FinishPending() && !p.Ctrl) pick = VectorAt(p.Doc);
        }
        before = D.Capture();
        mode = Mode.Create;
        L = null;
    }

    void Begin(Layer l, VecInfo v, Mode m)
    {
        L = l; start = v; startBmp = l.Bmp; startRaw = l.Vec; startXf = l.Xf; mode = m;
        before = D.Capture();
    }

    public override void Move(ToolInput p)
    {
        if (mode == Mode.None || !p.Left)
        {
            if (!p.Left) Hover(p);
            return;
        }
        if (mode == Mode.Create)
        {
            if (!created && Dist(downDip, p.Dip) < 4) return;
            var v = NewInfo(CreatePoints(downDoc, p.Doc, p.Shift));
            if (!created) Insert(v);
            else Apply(D, L, v, null);
            V.Overlay.InvalidateVisual();
            return;
        }
        if (L == null || start == null) return;
        if (!changed && Dist(downDip, p.Dip) < 2) return;
        var delta = p.Doc - downDoc;
        if (mode == Mode.Move)
        {
            // shift by whole pixels: no need to redraw, the points move together with Xf
            float dx = MathF.Round(delta.X), dy = MathF.Round(delta.Y);
            var old = L.DocBounds;
            L.Xf = DocOps.T(startXf.TransX + dx, startXf.TransY + dy);
            L.Vec = Shift(startRaw, dx, dy);
            L.Version++;
            var nb = L.DocBounds; nb.Union(old);
            D.NotifyPixels(nb);
        }
        else if (mode == Mode.Rotate)
        {
            var b = HBox(start);
            var c = VecRender.RotMatrix(start).MapPoint(new SKPoint(b.MidX, b.MidY));
            float a0 = MathF.Atan2(downDoc.Y - c.Y, downDoc.X - c.X), a1 = MathF.Atan2(p.Doc.Y - c.Y, p.Doc.X - c.X);
            float ang = (a1 - a0) * 180 / MathF.PI;
            bool line = VecRender.IsLine(start.Kind);
            float tgt = (line ? 0 : start.Rot) + ang;
            if (p.Shift) tgt = MathF.Round(tgt / 15) * 15;
            else foreach (var s in new[] { -180f, -90f, 0f, 90f, 180f }) if (Math.Abs(tgt - s) < 2.5f) tgt = s;
            rotShown = line ? tgt : NormDeg(tgt);
            var nv = line
                ? start with { Pts = start.Pts.Select(q => c + RotVec(q - c, tgt)).ToArray() }
                : start with { Rot = NormDeg(tgt) };
            Apply(D, L, nv, startBmp);
        }
        else
        {
            var nv = mode == Mode.Point
                ? start with { Pts = MovePoint(start.Pts, hit, start.Pts[hit] + delta, p.Shift) }
                : start with { Pts = KeepAnchor(start, MoveBox(start, hit, RotVec(delta, -start.Rot), p.Shift)) };
            Apply(D, L, nv, startBmp);
        }
        changed = true;
        V.Overlay.InvalidateVisual();
    }

    /// <summary>Inserts the new vector layer above the active layer (undo is recorded in Up).</summary>
    void Insert(VecInfo v)
    {
        var bmp = VecRender.Render(v, out var o);
        L = new Layer { Name = VecRender.Name(v.Kind), Bmp = bmp, Xf = DocOps.T(o.X, o.Y), Vec = v };
        if (!W.Settings.ObjectsOnNewLayer && before != null) { pend.Begin(D, D.Active, before); pend.L = L; }
        int at = D.Active != null ? D.ActiveIndex + 1 : D.Layers.Count;
        D.Layers.Insert(at, L);
        D.Active = L;
        dismissed = null;
        created = true;
        startBmp = null;
        D.NotifyStructure();
        D.NotifyPixels(L.DocBounds);
    }

    static SKPoint[] MovePoint(SKPoint[] pts, int i, SKPoint to, bool shift)
    {
        var r = (SKPoint[])pts.Clone();
        if (shift)
        {
            // lock to 45° steps relative to the nearest neighbor
            var nb = i > 0 ? pts[i - 1] : pts[i + 1];
            to = Snap45(nb, to);
        }
        r[i] = to;
        return r;
    }

    /// <summary>Resize with a box handle. If right/left (or bottom/top) swap, the shape is mirrored.</summary>
    static SKPoint[] MoveBox(VecInfo v, int h, SKPoint delta, bool shift)
    {
        var r = VecRender.Box(v);
        bool flip = v.Pts[0].X > v.Pts[^1].X, vflip = v.Pts[0].Y > v.Pts[^1].Y;
        int sx = h switch { 0 or 6 or 7 => -1, 2 or 3 or 4 => 1, _ => 0 };
        int sy = h switch { 0 or 1 or 2 => -1, 4 or 5 or 6 => 1, _ => 0 };
        float l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
        if (sx < 0) l += delta.X; else if (sx > 0) rt += delta.X;
        if (sy < 0) t += delta.Y; else if (sy > 0) b += delta.Y;
        if (shift && sx != 0 && sy != 0 && r.Width > 0 && r.Height > 0)
        {
            // proportional from a corner: the opposite corner stays fixed
            float ax = sx < 0 ? r.Right : r.Left, ay = sy < 0 ? r.Bottom : r.Top;
            float mx = sx < 0 ? l : rt, my = sy < 0 ? t : b;
            float s = Math.Max(Math.Abs(mx - ax) / r.Width, Math.Abs(my - ay) / r.Height);
            float nx = ax + Math.Sign(mx - ax == 0 ? sx : mx - ax) * r.Width * s;
            float ny = ay + Math.Sign(my - ay == 0 ? sy : my - ay) * r.Height * s;
            if (sx < 0) l = nx; else rt = nx;
            if (sy < 0) t = ny; else b = ny;
        }
        if (rt < l) { (l, rt) = (rt, l); flip = !flip; }
        if (b < t) { (t, b) = (b, t); vflip = !vflip; }
        if (rt - l < 1) rt = l + 1;
        if (b - t < 1) b = t + 1;
        float x0 = flip ? rt : l, x1 = flip ? l : rt, y0 = vflip ? b : t, y1 = vflip ? t : b;
        return new[] { new SKPoint(x0, y0), new SKPoint(x1, y1) };
    }

    public override void Up(ToolInput p)
    {
        var m = mode;
        mode = Mode.None;
        if (m == Mode.Create)
        {
            if (created) { DocOps.Commit(D, VecRender.Name(Kind), before); TrackPending(L); }
            else if (pick != null) { dismissed = null; DocOps.SetActive(D, pick); }   // select the clicked vector
            else if (hadSel) { if (Sel().l != null) dismissed = D.Active; }         // clicked on empty space: drop the selection
            else if (Dist(downDip, p.Dip) < 4) DropDefault();                      // click with no selection: default-size shape
            before = null; L = null; pick = null;
            V.Overlay.InvalidateVisual();
            Hover(p);
            return;
        }
        if (m is Mode.Point or Mode.Box or Mode.Move or Mode.Rotate && changed && L != null)
        {
            string name = m == Mode.Move ? MoveName(start.Kind) : m == Mode.Rotate ? Loc.T("xform.rotate") : VecRender.IsLine(start.Kind) ? (start.Kind == "curve" ? Loc.T("vtool.edit_curve") : Loc.T("vtool.edit_line")) : Loc.T("vtool.resize_shape");
            D.Undo.Push(new StateStep(name, before, D.Capture()));
            TrackPending(L);
            D.NotifyAll();
        }
        before = null; start = null; startBmp = null; startRaw = null;
        V.Overlay.InvalidateVisual();
        Hover(p);
    }

    /// <summary>Places a shape ~150 DIP in size on screen (a horizontal line for lines) at the clicked spot.</summary>
    void DropDefault()
    {
        if (before == null) return;
        float s = (float)(150 / V.DipPerDoc);
        s = Math.Clamp(s, 8, Math.Max(8, Math.Max(D.W, D.H)));
        var c = downDoc;
        bool line = VecRender.IsLine(Kind);
        var a = new SKPoint(c.X - s / 2, line ? c.Y : c.Y - s / 2);
        var b = new SKPoint(c.X + s / 2, line ? c.Y : c.Y + s / 2);
        Insert(NewInfo(CreatePoints(a, b, false)));
        DocOps.Commit(D, VecRender.Name(Kind), before);
        TrackPending(L);
    }

    void TrackPending(Layer l) { if (pend.Is(l)) pend.Track(); }

    /// <summary>
    /// Draws a new vector that is waiting for its layer into the layer that was selected when it was made (one undo step).
    /// Returns true if something was merged.
    /// </summary>
    public bool FinishPending()
    {
        if (!pend.Waiting) return false;
        var l = pend.L;
        if (mode != Mode.None && L == l) return false;                       // being edited right now
        if (pend.D != D || l == null || !D.Layers.Contains(l) || l.Vec == null) { pend.Reset(); return false; }
        var msg = pend.Finish(VecRender.Name(l.Vec.Kind));
        if (dismissed == l) dismissed = null;
        if (msg != null) W.Toast(msg);
        V.InvalidateAll();
        V.Overlay.InvalidateVisual();
        return true;
    }

    void Hover(ToolInput p)
    {
        Cursor c = Cursors.Cross;
        if (!p.Ctrl && D != null)
        {
            var (ed, v) = Sel();
            int h = ed != null ? HitHandle(v, p.Dip) : -1;
            if (h == RotH) c = Cursors.Hand;
            else if (h >= 0) c = VecRender.IsLine(v.Kind) ? Cursors.Hand : v.Rot == 0 ? BoxCursor(h) : Handles.CursorFor(Dip(BoxCenter(v)), Dip(Corners(v)[h]));
            else
            {
                var top = VectorAt(p.Doc);
                if (OnSelectedBody(ed, v, top, p.Doc)) c = Cursors.SizeAll;
                else if (top != null) c = Cursors.Hand;          // click: select
            }
        }
        if (c != cursor) { cursor = c; V.UpdateCursor(); }
    }

    public override void Deactivate()
    {
        if (mode == Mode.Create && !created) { mode = Mode.None; before = null; pick = null; }   // half-finished click: don't place a shape
        else if (mode != Mode.None) Up(new ToolInput { Doc = downDoc, Dip = downDip });
        active = false;
        // switching tools drops the selection, so panel changes aren't applied to the old shape on return
        var a = D?.Active;
        if (a?.Vec != null) dismissed = a;
        nudgeL = null;
        if (D != null) FinishPending();
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        var (ed, v) = Sel();
        if ((k == System.Windows.Input.Key.Enter || k == System.Windows.Input.Key.Return) && mode == Mode.None && pend.Waiting) { if (FinishPending()) return true; }
        if (k == System.Windows.Input.Key.Escape && ed != null)
        {
            dismissed = ed;
            if (mode == Mode.None) FinishPending();
            V.Overlay.InvalidateVisual(); return true;
        }
        if (ed == null || mode != Mode.None) return false;
        float step = m.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        (float dx, float dy) = k switch
        {
            System.Windows.Input.Key.Left => (-step, 0f), System.Windows.Input.Key.Right => (step, 0f),
            System.Windows.Input.Key.Up => (0f, -step), System.Windows.Input.Key.Down => (0f, step), _ => (0f, 0f)
        };
        if (dx == 0 && dy == 0) return false;
        long now = Environment.TickCount64;
        if (nudgeL == ed && nudgeId != 0 && D.Undo.CurrentId == nudgeId && D.Undo.CanUndo && now - nudgeT < 500)
        {
            // undo the previous nudge step and write a single step with the total offset
            D.Undo.Undo();
            dx += nudgeDx; dy += nudgeDy;
        }
        var b = D.Capture();
        var old = ed.DocBounds;
        ed.Vec = Shift(ed.Vec, dx, dy);
        ed.Xf = DocOps.T(ed.Xf.TransX + dx, ed.Xf.TransY + dy);
        ed.Version++;
        var nb = ed.DocBounds; nb.Union(old);
        D.NotifyPixels(nb);
        DocOps.Commit(D, MoveName(v.Kind), b);
        TrackPending(ed);
        nudgeL = ed; nudgeId = D.Undo.CurrentId; nudgeT = now; nudgeDx = dx; nudgeDy = dy;
        V.Overlay.InvalidateVisual();
        return true;
    }

    // ===================== drawing =====================

    static readonly Pen GuideWhite = Frz(new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 3));
    static readonly Pen GuideDash = Frz(new Pen(new SolidColorBrush(Color.FromArgb(160, 30, 34, 44)), 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) });
    static T Frz<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Pen accentDash; static Brush accentDashFor;
    static Pen AccentDash
    {
        get
        {
            var a = OverlayView.Accent;
            if (accentDash == null || !ReferenceEquals(a, accentDashFor))
            {
                accentDashFor = a;
                accentDash = new Pen(a, 1.2) { DashStyle = new DashStyle(new[] { 5.0, 3.0 }, 0) };
                if (accentDash.CanFreeze) accentDash.Freeze();
            }
            return accentDash;
        }
    }

    public override void Overlay(DrawingContext dc)
    {
        var (ed, v) = Sel();
        if (ed == null) return;
        if (VecRender.IsLine(v.Kind))
        {
            if (v.Kind == "curve" && v.Pts.Length > 2)
            {
                var poly = new StreamGeometry();
                using (var ctx = poly.Open())
                {
                    ctx.BeginFigure(Dip(v.Pts[0]), false, false);
                    for (int i = 1; i < v.Pts.Length; i++) ctx.LineTo(Dip(v.Pts[i]), true, false);
                }
                poly.Freeze();
                dc.PushOpacity(0.75);
                dc.DrawGeometry(null, GuideWhite, poly);
                dc.DrawGeometry(null, GuideDash, poly);
                dc.Pop();
            }
            for (int i = 0; i < v.Pts.Length; i++)
            {
                bool end = i == 0 || i == v.Pts.Length - 1;
                OverlayView.Handle(dc, Dip(v.Pts[i]), true, end ? 11 : 13);
                if (!end) dc.DrawEllipse(OverlayView.Accent, null, Dip(v.Pts[i]), 2.6, 2.6);
            }
            if (mode is Mode.Point or Mode.Create && v.Kind == "line")
            {
                var mid = Dip(new SKPoint((v.Pts[0].X + v.Pts[1].X) / 2, (v.Pts[0].Y + v.Pts[1].Y) / 2));
                OverlayView.Pill(dc, V, $"{Math.Round(SKPoint.Distance(v.Pts[0], v.Pts[1]))} px", new Point(mid.X, mid.Y + 26));
            }
            if (mode != Mode.Create) DrawRotHandle(dc, v, Dip(new SKPoint(HBox(v).MidX, HBox(v).Top)));
            if (mode == Mode.Rotate) { var hb = HBox(v); var bm = Dip(new SKPoint(hb.MidX, hb.Bottom)); OverlayView.Pill(dc, V, $"{Math.Round(rotShown)}°", new Point(bm.X, bm.Y + 26)); }
            return;
        }
        var r = VecRender.Box(v);
        var cs = Corners(v);
        var frame = new StreamGeometry();
        using (var ctx = frame.Open())
        {
            ctx.BeginFigure(Dip(cs[0]), false, true);
            ctx.LineTo(Dip(cs[2]), true, false); ctx.LineTo(Dip(cs[4]), true, false); ctx.LineTo(Dip(cs[6]), true, false);
        }
        frame.Freeze();
        dc.DrawGeometry(null, GuideWhite, frame);
        dc.DrawGeometry(null, AccentDash, frame);
        if (mode != Mode.Create) DrawRotHandle(dc, v, Dip(cs[1]));
        for (int i = 0; i < 8; i++) OverlayView.Handle(dc, Dip(cs[i]), false, i % 2 == 0 ? 10 : 8);
        double low = cs.Max(q => Dip(q).Y);
        var mid2 = Dip(BoxCenter(v));
        if (mode is Mode.Box or Mode.Create)
            OverlayView.Pill(dc, V, $"{Math.Round(r.Width)} × {Math.Round(r.Height)}", new Point(mid2.X, low + 26));
        else if (mode == Mode.Rotate)
            OverlayView.Pill(dc, V, $"{Math.Round(rotShown)}°", new Point(mid2.X, low + 26));
    }

    void DrawRotHandle(DrawingContext dc, VecInfo v, Point from)
    {
        var rp = RotDip(v);
        dc.DrawLine(OverlayView.AccentPen, from, rp);
        dc.DrawEllipse(Brushes.White, OverlayView.AccentPen, rp, 6.5, 6.5);
        dc.DrawEllipse(OverlayView.Accent, null, rp, 2.2, 2.2);
    }

    // ===================== style =====================

    /// <summary>Does it look the same? (Width doesn't matter for a shape without stroke, nor fill color for one without fill.)</summary>
    static bool SameLook(VecInfo a, VecInfo b)
    {
        if (a.HasStroke != b.HasStroke || a.HasFill != b.HasFill) return false;
        bool line = VecRender.IsLine(a.Kind);
        if ((line || a.HasStroke) && (a.Stroke != b.Stroke || a.Width != b.Width)) return false;
        if (!line && (a.HasFill || !a.HasStroke) && (a.HasFill ? a.Fill != b.Fill : a.Stroke != b.Stroke)) return false;
        return true;
    }

    /// <summary>
    /// Redraws the selected vector layer (handles visible) with the new color/width/fill (undoable).
    /// Does nothing if L isn't selected (deselected by clicking empty space, or the tool isn't active): picking a
    /// color for the next shape doesn't recolor a deselected shape.
    /// </summary>
    public static void Restyle(Doc d, Layer L, SKColor color, float width, bool fill, bool stroke)
    {
        var t = current;
        if (d == null || L == null || t == null || !t.active || t.V?.Doc != d || t.mode != Mode.None) return;
        var (sel, v) = t.Sel();
        if (sel != L || v == null) return;
        var nv = Styled(v.Kind, v.Pts, color, width, fill, stroke) with { Rot = v.Rot };
        if (SameLook(v, nv)) return;
        var before = d.Capture();
        Apply(d, L, nv, L.Bmp);
        DocOps.Commit(d, Loc.T("vtool.shape_style"), before);
        t.TrackPending(L);
        t.V.Overlay?.InvalidateVisual();
    }
}
