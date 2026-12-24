using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

static class Handles
{
    // 0 NW, 1 N, 2 NE, 3 E, 4 SE, 5 S, 6 SW, 7 W (clockwise, from the top left)
    public static readonly (float fx, float fy)[] P = { (0, 0), (0.5f, 0), (1, 0), (1, 0.5f), (1, 1), (0.5f, 1), (0, 1), (0, 0.5f) };
    public static SKPoint At(SKRect r, int i) => new(r.Left + r.Width * P[i].fx, r.Top + r.Height * P[i].fy);

    public static Cursor CursorFor(Point center, Point handle)
    {
        double ang = Math.Atan2(handle.Y - center.Y, handle.X - center.X) * 180 / Math.PI;
        ang = ((ang % 180) + 180) % 180;
        if (ang < 22.5 || ang >= 157.5) return Cursors.SizeWE;
        if (ang < 67.5) return Cursors.SizeNWSE;
        if (ang < 112.5) return Cursors.SizeNS;
        return Cursors.SizeNESW;
    }
}

// =====================================================================
/// <summary>
/// Moves the layer, resizes it from the handles, rotates it from the top handle (or by dragging just outside a corner).
/// Raster, text and 3D layers are transformed losslessly through Xf; vector shapes/lines are redrawn from their points
/// (a shape keeps its own rotation), so they stay editable with the shape tool.
/// </summary>
public sealed class MoveTool : Tool
{
    public override string Id => "move";
    int drag = -1; // 0..7 handle, 8 move, 9 rotate
    Layer L; SKMatrix x0; SKPoint p0; DocState before; SKRect box;
    VecInfo v0; SKBitmap vBmp0; bool changed; float rotShown;   // vector layer being transformed: its vector and bitmap at the start
    Cursor cur = Cursors.SizeAll;

    public override Cursor Cursor => cur;

    /// <summary>Frame of a layer for the handles: box (in frame coordinates) and the matrix from the frame to the document.
    /// V: the editable vector of a vector layer (null otherwise).</summary>
    readonly struct Fr
    {
        public readonly SKMatrix M; public readonly SKRect B; public readonly VecInfo V;
        public Fr(SKMatrix m, SKRect b, VecInfo v) { M = m; B = b; V = v; }
        public bool Empty => B.IsEmpty;
    }

    static Fr Frame(Layer l)
    {
        if (l == null || l.Bmp == null || l.Obj3D != null) return new Fr(SKMatrix.Identity, SKRect.Empty, null);
        if (l.FloatOf != null && l.FloatBox is SKRect fb) return new Fr(l.Xf, fb, null);
        var v = VectorTool.Live(l);
        // a shape: its own (rotated) box; a line/curve: the drawn pixels (its points are transformed)
        if (v != null && !VecRender.IsLine(v.Kind)) return new Fr(VecRender.RotMatrix(v), VecRender.Box(v), v);
        var cb = l.ContentBounds();
        return new Fr(l.Xf, cb.IsEmpty ? SKRect.Empty : Pix.F(cb), v);
    }

    Point HDip(Fr f, int i) => V.DocToDip(f.M.MapPoint(Handles.At(f.B, i)));
    Point CDip(Fr f) => V.DocToDip(f.M.MapPoint(new SKPoint(f.B.MidX, f.B.MidY)));

    /// <summary>The frame on the screen with its buttons. A moved piece of a picture: dashed, with a check mark to put it down.</summary>
    HandleFrame Shown(Fr f)
    {
        bool piece = D.Active?.FloatOf != null;
        var h = new HandleFrame(V, HDip(f, 0), HDip(f, 2), HDip(f, 4), HDip(f, 6)) { Dashed = piece }.With(Side.Top, "f_rotate", Loc.T("frame.rotate")).With(Side.Right, "stamp", Loc.T("frame.stamp_tip"));
        if (piece) h.With(Side.Left, "check", Loc.T("top.place_tip")); return h;
    }

    /// <summary>0..7: a handle, 9: rotate, 10: stamp, 11: put down, -1: none.</summary>
    int Hit(Fr f, Point dip)
    {
        if (f.Empty) return -1;
        int h = Shown(f).Hit(dip); if (h >= HandleFrame.Button) return h == HandleFrame.Of(Side.Top) ? 9 : h == HandleFrame.Of(Side.Right) ? 10 : 11;
        if (h >= 0) return h;
        // just outside a corner: rotate (like common editors)
        if (!Inside(f, V.DipToDoc(dip)))
            for (int i = 0; i < 8; i += 2) { double dd = Dist(dip, HDip(f, i)); if (dd >= 10 && dd < 24) return 9; }
        return -1;
    }
    static int Shown(int h) => h < 0 || h == 8 ? -1 : h == 9 ? HandleFrame.Of(Side.Top) : h == 10 ? HandleFrame.Of(Side.Right) : h == 11 ? HandleFrame.Of(Side.Left) : h;
    int hover = -1;

    static bool Inside(Fr f, SKPoint doc) => !f.Empty && f.M.TryInvert(out var inv) && f.B.Contains(inv.MapPoint(doc));

    /// <summary>Tolerance (document px) for picking thin lines.</summary>
    int PickR => (int)Math.Clamp(Math.Ceiling(4 / Math.Max(1e-4, V.DipPerDoc)), 1, 8);

    public override void Down(ToolInput p)
    {
        if (D.Sel != null && D.Sel.Contains(p.Doc.X, p.Doc.Y))
        {
            if (FloatOps.Lift(D) == null) { W?.Toast(FloatOps.Why); return; }
        }
        else if (D.Active?.FloatOf != null)
        {
            // clicking outside the floating piece drops it in place
            var ff = Frame(D.Active);
            // this press only places it; it doesn't go on to drag the layer
            if (Hit(ff, p.Dip) < 0 && !Inside(ff, p.Doc)) { FloatOps.Commit(D); V.InvalidateAll(); V.Overlay.InvalidateVisual(); return; }
        }
        else if (D.Active?.Obj3D != null || Hit(Frame(D.Active), p.Dip) < 0) { if (W.TObj.Grab(p)) { cur = Cursors.SizeAll; V.UpdateCursor(); return; } W.TObj.LetGo(); }
        var l = D.Active; var f = Frame(l);
        int h = l != null && l.Visible ? Hit(f, p.Dip) : -1;
        if (h == 10) { if (l.FloatOf != null) FloatOps.Stamp(D); else DocOps.Duplicate(D); W?.Toast(Loc.T("frame.stamped")); return; }
        if (h == 11) { FloatOps.Commit(D); V.InvalidateAll(); V.Overlay.InvalidateVisual(); return; }
        if (h < 0)
        {
            // click-select across layers: the topmost visible layer drawn under the click (the paper/background doesn't count);
            // a moved piece being placed keeps the press inside its frame
            bool keepFloat = l?.FloatOf != null && Inside(f, p.Doc);
            var pick = keepFloat ? null : DocOps.PickLayer(D, p.Doc, PickR);
            if (pick != null && pick != l) { DocOps.SetActive(D, pick); l = pick; f = Frame(l); V.InvalidateAll(); }
            else if (pick == null && (l == null || f.Empty || !l.Visible || !Inside(f, p.Doc))) { V.StartPan(p.Dip); return; }
            h = 8;
        }
        Begin(l, f, p, h);
    }

    void Begin(Layer l, Fr f, ToolInput p, int h)
    {
        drag = h; L = l; box = f.B; x0 = f.M; p0 = p.Doc; before = D.Capture();
        v0 = f.V; vBmp0 = l.Bmp; changed = false;
    }

    /// <summary>Drag handed over from a handle of the selection tool: start with handle h on the active (floating) layer.</summary>
    public void BeginHandle(ToolInput p, int h)
    {
        var l = D.Active; var f = Frame(l);
        if (f.Empty) return;
        Begin(l, f, p, h);
    }

    /// <summary>For tests: rotate handle and center of the active layer's frame (DIP).</summary>
    internal (Point handle, Point center)? RotHandle()
    {
        var f = Frame(D.Active);
        return f.Empty ? null : (Shown(f).ButtonAt(Side.Top), CDip(f));
    }

    static float Angle(SKMatrix m) => MathF.Atan2(m.SkewY, m.ScaleX) * 180 / MathF.PI;

    public override void Move(ToolInput p)
    {
        if (W.TObj.Holding) { if (p.Left) W.TObj.Drag(p); return; }
        if (drag < 0)
        {
            if (D.Active?.FloatOf == null && W.TObj.Over(p) is Cursor oc && (D.Active?.Obj3D != null || Hit(Frame(D.Active), p.Dip) < 0)) { hover = -1; if (oc != cur) { cur = oc; V.UpdateCursor(); } return; }
            var f = Frame(D.Active);
            int h = D.Active?.Visible == true ? Hit(f, p.Dip) : -1;
            if (h != hover) { hover = h; V.Overlay.InvalidateVisual(); }
            var nc = h >= 9 ? Cursors.Hand : h >= 0 ? Handles.CursorFor(CDip(f), HDip(f, h)) : Cursors.SizeAll;
            if (nc != cur) { cur = nc; V.UpdateCursor(); }
            return;
        }
        if (!p.Left) return;
        var old = L.DocBounds;
        SKMatrix nx;
        if (drag == 8)
        {
            var dx = p.Doc - p0;
            if (p.Shift) { if (Math.Abs(dx.X) > Math.Abs(dx.Y)) dx.Y = 0; else dx.X = 0; }
            if (!p.Alt)
            {
                var moved = x0.MapRect(box); moved.Offset(dx.X, dx.Y);
                var c = Snap.MoveBox(W, D, L, moved, V.DipPerDoc);
                if (p.Shift) { if (dx.X == 0) c.X = 0; else c.Y = 0; }
                dx += c;
            }
            else Snap.Clear();
            nx = DocOps.Mul(DocOps.T(dx.X, dx.Y), x0);
        }
        else if (drag == 9)
        {
            var c = x0.MapPoint(new SKPoint(box.MidX, box.MidY));
            float a0 = MathF.Atan2(p0.Y - c.Y, p0.X - c.X), a1 = MathF.Atan2(p.Doc.Y - c.Y, p.Doc.X - c.X);
            float ang = (a1 - a0) * 180 / MathF.PI;
            float curA = Angle(x0);
            float snap = p.Shift ? 15 : 0;
            float tgt = curA + ang;
            if (snap > 0) tgt = MathF.Round(tgt / snap) * snap;
            else foreach (var s in new[] { -180f, -90f, 0f, 90f, 180f }) if (Math.Abs(tgt - s) < 2.5f) tgt = s;
            nx = DocOps.Mul(SKMatrix.CreateRotationDegrees(tgt - curA, c.X, c.Y), x0);
            rotShown = tgt;
        }
        else
        {
            x0.TryInvert(out var inv);
            var target = p.Alt ? p.Doc : Snap.Point(W, D, L, p.Doc, V.DipPerDoc);
            var q = inv.MapPoint(target);
            int ai = (drag + 4) % 8;
            var A = Handles.At(box, ai); var Hh = Handles.At(box, drag);
            bool fx = Handles.P[drag].fx != 0.5f, fy = Handles.P[drag].fy != 0.5f;
            float sx = 1, sy = 1;
            if (fx && fy && !p.Shift)
            {
                var v = Hh - A; var w = q - A;
                float s = (w.X * v.X + w.Y * v.Y) / Math.Max(1e-3f, v.X * v.X + v.Y * v.Y);
                sx = sy = s;
            }
            else
            {
                if (fx && MathF.Abs(Hh.X - A.X) > 1e-3f) sx = (q.X - A.X) / (Hh.X - A.X);
                if (fy && MathF.Abs(Hh.Y - A.Y) > 1e-3f) sy = (q.Y - A.Y) / (Hh.Y - A.Y);
            }
            float minS = 2f / Math.Max(1, Math.Max(box.Width, box.Height));
            sx = Math.Max(sx, minS); sy = Math.Max(sy, minS);
            nx = DocOps.Mul(x0, DocOps.Mul(DocOps.T(A.X, A.Y), DocOps.Mul(SKMatrix.CreateScale(sx, sy), DocOps.T(-A.X, -A.Y))));
        }
        if (v0 != null)
        {
            // vector: redraw from the transformed points (stays editable); the frame matrix isn't stored in the layer
            x0.TryInvert(out var ix);
            var nv = !VecRender.IsLine(v0.Kind) && drag < 8
                ? VectorTool.ScaleLocal(v0, DocOps.Mul(ix, nx))
                : VectorTool.Transform(v0, DocOps.Mul(nx, ix));
            if (nv == null) return;
            VectorTool.Redraw(D, L, nv, vBmp0);
            changed = true;
        }
        else
        {
            L.Xf = nx;
            changed = !nx.Equals(x0);
        }
        V.InvalidateDocRect(SKRect.Union(old, L.DocBounds));
        V.Overlay.InvalidateVisual();
        W.OnLayerMoved();
    }

    public override void Up(ToolInput p)
    {
        Snap.Clear(); V.Overlay.InvalidateVisual(); if (W.TObj.Holding) { W.TObj.Drop(); return; }
        if (drag < 0) return;
        int d = drag; drag = -1;
        if (changed)
        {
            D.Undo.Push(new StateStep(d == 8 ? Loc.T("xform.move") : d == 9 ? Loc.T("xform.rotate") : Loc.T("xform.resize"), before, D.Capture()));
            D.NotifyStructure();
        }
        changed = false; v0 = null; vBmp0 = null;
    }

    public override void Deactivate()
    {
        if (drag >= 0 || W.TObj.Holding) Up(new ToolInput { Doc = p0 });
    }

    public override void Overlay(DrawingContext dc)
    {
        if (drag < 0 && D.Active?.FloatOf == null) W.TObj.ShowFrame(dc);
        var l = D.Active; var f = Frame(l);
        if (f.Empty || !l.Visible) return;
        string txt = null;
        if (drag >= 0 && drag != 8)
        {
            var m = f.M;
            txt = drag == 9 ? $"{Math.Round(VectorTool.NormDeg(rotShown))}°"
                : $"{Math.Round(f.B.Width * Math.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY))} × {Math.Round(f.B.Height * Math.Sqrt(m.SkewX * m.SkewX + m.ScaleY * m.ScaleY))}";
        }
        Shown(f).Draw(dc, drag >= 0 || !V.HoverIn ? -1 : Shown(hover), drag == 8 ? -1 : Shown(drag), txt);
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if (k == System.Windows.Input.Key.Escape && (W.TObj.CancelDrag() || W.TObj.Chosen != null)) { W.TObj.LetGo(); return true; }
        float s = m.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        float dx = k == System.Windows.Input.Key.Left ? -s : k == System.Windows.Input.Key.Right ? s : 0;
        float dy = k == System.Windows.Input.Key.Up ? -s : k == System.Windows.Input.Key.Down ? s : 0;
        if (dx == 0 && dy == 0) return false;
        var l = D.Active;
        DocOps.SetProp(D, Loc.T("xform.nudge"), () => l.Xf = DocOps.Mul(DocOps.T(dx, dy), l.Xf));
        return true;
    }
}

// =====================================================================
/// <summary>Crops or extends the canvas by dragging its edges.</summary>
public sealed class CanvasTool : Tool
{
    public override string Id => "canvas";
    int drag = -1;            // 0..7 handle, 8: move the proposed crop frame
    SKRect r, r0; SKPoint p0;
    Cursor cur = Cursors.Arrow;
    /// <summary>0 = free, otherwise the width/height ratio.</summary>
    public float Ratio;
    public bool Dragging => drag >= 0;
    public SKRect Proposed => r;
    /// <summary>Crop frame not applied yet (appears when a ratio is chosen; Apply/Enter crops, Esc cancels).</summary>
    public SKRect? Pending { get; private set; }
    public event Action PendingChanged;

    public override Cursor Cursor => cur;

    Point HDip(SKRect rr, int i) => V.DocToDip(Handles.At(rr, i));

    /// <summary>Proposes the largest centered frame with the ratio that fits the canvas (0: the whole canvas).</summary>
    public void Propose(float ratio)
    {
        Ratio = ratio;
        float w = D.W, h = D.H;
        if (ratio > 0) { if (w / ratio > h) w = h * ratio; else h = w / ratio; }
        w = MathF.Round(w); h = MathF.Round(h);
        float x = MathF.Round((D.W - w) / 2), y = MathF.Round((D.H - h) / 2);
        Pending = r = new SKRect(x, y, x + w, y + h);
        pw = D.W; ph = D.H;
        V?.Overlay?.InvalidateVisual();
        W?.OnCanvasDrag((int)w, (int)h);
        PendingChanged?.Invoke();
    }

    public void ApplyPending()
    {
        if (Pending is not SKRect pr) return;
        Pending = null;
        if (pr != D.CanvasRect && pr.Width >= 1 && pr.Height >= 1)
        {
            DocOps.ResizeCanvas(D, (int)pr.Width, (int)pr.Height, -pr.Left, -pr.Top, Loc.T("xform.crop"));
            V.ShiftView(pr.Left, pr.Top);
            W.EnsureCanvasVisible();
        }
        V.Overlay.InvalidateVisual();
        PendingChanged?.Invoke();
    }

    public void CancelPending()
    {
        if (Pending == null) return;
        Pending = null; drag = -1;
        V?.Overlay?.InvalidateVisual();
        W?.OnCanvasDrag(D.W, D.H);
        PendingChanged?.Invoke();
    }

    public override void Deactivate() { CancelPending(); }

    int pw, ph;
    /// <summary>If the canvas size changed (rotate, resize, undo…) the pending frame is no longer valid.</summary>
    public void ValidatePending() { if (Pending != null && (D.W != pw || D.H != ph)) CancelPending(); }

    static float Rnd(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);
    static float Cl(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;

    public override bool Key(Key k, ModifierKeys m)
    {
        if (Pending == null) return false;
        if (k == System.Windows.Input.Key.Enter) { ApplyPending(); return true; }
        if (k == System.Windows.Input.Key.Escape) { CancelPending(); return true; }
        return false;
    }

    int Hit(Point dip)
    {
        var cr = Pending ?? D.CanvasRect;
        for (int i = 0; i < 8; i++) if (Dist(dip, HDip(cr, i)) < 11) return i;
        // can also be grabbed along the edge line
        var a = V.DocToDip(new SKPoint(cr.Left, cr.Top)); var b = V.DocToDip(new SKPoint(cr.Right, cr.Bottom));
        bool inY = dip.Y > a.Y && dip.Y < b.Y, inX = dip.X > a.X && dip.X < b.X;
        if (inY && Math.Abs(dip.X - a.X) < 6) return 7;
        if (inY && Math.Abs(dip.X - b.X) < 6) return 3;
        if (inX && Math.Abs(dip.Y - a.Y) < 6) return 1;
        if (inX && Math.Abs(dip.Y - b.Y) < 6) return 5;
        if (Pending != null && inX && inY) return 8;
        return -1;
    }

    public override void Down(ToolInput p)
    {
        int h = Hit(p.Dip);
        if (h < 0) { V.StartPan(p.Dip); return; }
        drag = h; r = r0 = Pending ?? D.CanvasRect; p0 = p.Doc;
    }

    public override void Move(ToolInput p)
    {
        if (drag < 0)
        {
            int h = Hit(p.Dip);
            var cr = Pending ?? D.CanvasRect;
            var nc = h == 8 ? Cursors.SizeAll : h >= 0 ? Handles.CursorFor(V.DocToDip(new SKPoint(cr.MidX, cr.MidY)), HDip(cr, h)) : Cursors.Arrow;
            if (nc != cur) { cur = nc; V.UpdateCursor(); }
            return;
        }
        if (!p.Left) return;
        var d = p.Doc - p0;
        if (drag == 8)
        {
            // slide the frame within the canvas
            float dx = Math.Clamp(d.X, -r0.Left, D.W - r0.Right), dy = Math.Clamp(d.Y, -r0.Top, D.H - r0.Bottom);
            if (r0.Width > D.W) dx = d.X;
            if (r0.Height > D.H) dy = d.Y;
            r = new SKRect(MathF.Round(r0.Left + dx), MathF.Round(r0.Top + dy), MathF.Round(r0.Left + dx) + r0.Width, MathF.Round(r0.Top + dy) + r0.Height);
            if (Pending != null) Pending = r;
            V.Overlay.InvalidateVisual();
            PendingChanged?.Invoke();
            return;
        }
        float L = r0.Left, T = r0.Top, R = r0.Right, B = r0.Bottom;
        var hp = Handles.P[drag];
        if (hp.fx == 0) L += d.X; else if (hp.fx == 1) R += d.X;
        if (hp.fy == 0) T += d.Y; else if (hp.fy == 1) B += d.Y;
        bool clamp = Pending != null; // keep the crop frame inside the canvas
        if (clamp)
        {
            if (hp.fx == 0) L = Cl(L, 0, R - 1); else if (hp.fx == 1) R = Cl(R, L + 1, D.W);
            if (hp.fy == 0) T = Cl(T, 0, B - 1); else if (hp.fy == 1) B = Cl(B, T + 1, D.H);
        }
        float ratio = Ratio > 0 ? Ratio : p.Shift ? r0.Width / r0.Height : 0;
        if (ratio > 0)
        {
            float w = R - L, h = B - T;
            bool corner = hp.fx != 0.5f && hp.fy != 0.5f;
            if (corner)
            {
                if (w / ratio > h) h = w / ratio; else w = h * ratio;
                float maxW = hp.fx == 0 ? R : D.W - L, maxH = hp.fy == 0 ? B : D.H - T;
                if (clamp && (w > maxW || h > maxH)) { float s = Math.Min(maxW / w, maxH / h); w *= s; h *= s; }
                // round the size to whole pixels first, then build the edges from it, so the ratio doesn't drift by 1 px
                w = Math.Max(1, Rnd(w)); h = Math.Max(1, Rnd(w / ratio));
                if (clamp && h > maxH) { h = MathF.Floor(maxH); w = Math.Max(1, Math.Min(MathF.Floor(maxW), Rnd(h * ratio))); }
                if (hp.fx == 0) L = R - w; else R = L + w;
                if (hp.fy == 0) T = B - h; else B = T + h;
            }
            else if (hp.fx != 0.5f)
            {
                L = Rnd(L); R = Rnd(R); w = Math.Max(1, R - L);
                h = Math.Max(1, Rnd(w / ratio));
                if (clamp && h > D.H) { h = D.H; w = Math.Max(1, Rnd(h * ratio)); if (hp.fx == 0) L = R - w; else R = L + w; }
                T = Rnd((r0.Top + r0.Bottom) / 2 - h / 2);
                if (clamp) T = Cl(T, 0, D.H - h);
                B = T + h;
            }
            else
            {
                T = Rnd(T); B = Rnd(B); h = Math.Max(1, B - T);
                w = Math.Max(1, Rnd(h * ratio));
                if (clamp && w > D.W) { w = D.W; h = Math.Max(1, Rnd(w / ratio)); if (hp.fy == 0) T = B - h; else B = T + h; }
                L = Rnd((r0.Left + r0.Right) / 2 - w / 2);
                if (clamp) L = Cl(L, 0, D.W - w);
                R = L + w;
            }
        }
        L = MathF.Round(L); T = MathF.Round(T); R = MathF.Round(R); B = MathF.Round(B);
        if (R - L < 1) { if (hp.fx == 0) L = R - 1; else R = L + 1; }
        if (B - T < 1) { if (hp.fy == 0) T = B - 1; else B = T + 1; }
        r = new SKRect(L, T, R, B);
        if (Pending != null) Pending = r;
        V.Overlay.InvalidateVisual();
        W.OnCanvasDrag((int)r.Width, (int)r.Height);
        PendingChanged?.Invoke();
    }

    public override void Up(ToolInput p)
    {
        if (drag < 0) return;
        drag = -1;
        if (Pending != null) { V.Overlay.InvalidateVisual(); PendingChanged?.Invoke(); return; } // preview: wait for Apply
        int w = (int)r.Width, h = (int)r.Height;
        if (r == D.CanvasRect) { V.Overlay.InvalidateVisual(); return; }
        bool crop = r.Left >= 0 && r.Top >= 0 && r.Right <= D.W && r.Bottom <= D.H;
        DocOps.ResizeCanvas(D, w, h, -r.Left, -r.Top, crop ? Loc.T("xform.crop") : Loc.T("xform.canvas_size"));
        V.ShiftView(r.Left, r.Top);
        W.EnsureCanvasVisible();
        V.Overlay.InvalidateVisual();
    }

    public override void Overlay(DrawingContext dc)
    {
        var cr = D.CanvasRect;
        if (drag >= 0 || Pending != null)
        {
            var rr = drag >= 0 ? r : Pending.Value;
            var a = V.DocToDip(new SKPoint(rr.Left, rr.Top)); var b = V.DocToDip(new SKPoint(rr.Right, rr.Bottom));
            var nr = new Rect(a, b);
            var all = new RectangleGeometry(new Rect(-5000, -5000, 20000, 20000));
            var dim = new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(nr));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(125, 18, 22, 32)), null, dim);
            var thirds = new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), 1);
            for (int i = 1; i < 3; i++)
            {
                dc.DrawLine(thirds, new Point(nr.X + nr.Width * i / 3, nr.Y), new Point(nr.X + nr.Width * i / 3, nr.Bottom));
                dc.DrawLine(thirds, new Point(nr.X, nr.Y + nr.Height * i / 3), new Point(nr.Right, nr.Y + nr.Height * i / 3));
            }
            dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), nr);
            for (int i = 0; i < 8; i++) OverlayView.Handle(dc, HDip(rr, i), true, 11);
            OverlayView.Pill(dc, V, $"{(int)rr.Width} × {(int)rr.Height}", new Point(nr.X + nr.Width / 2, nr.Y - 18));
            return;
        }
        var ca = V.DocToDip(new SKPoint(0, 0)); var cb = V.DocToDip(new SKPoint(cr.Right, cr.Bottom));
        dc.DrawRectangle(null, new Pen(OverlayView.Accent, 1.5), new Rect(ca, cb));
        for (int i = 0; i < 8; i++) OverlayView.Handle(dc, HDip(cr, i), true, 11);
    }
}
