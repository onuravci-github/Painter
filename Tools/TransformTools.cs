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
/// <summary>Moves the layer, resizes it from the corners, rotates it from the top handle. The transform is lossless.</summary>
public sealed class MoveTool : Tool
{
    public override string Id => "move";
    int drag = -1; // 0..7 handle, 8 move, 9 rotate
    Layer L; SKMatrix x0; SKPoint p0; DocState before; SKRect box;
    Cursor cur = Cursors.SizeAll;

    public override Cursor Cursor => cur;

    static SKRect Box(Layer l)
    {
        if (l.FloatOf != null && l.FloatBox is SKRect fb) return fb;
        var cb = l.ContentBounds();
        return cb.IsEmpty ? SKRect.Empty : Pix.F(cb);
    }

    Point HDip(Layer l, SKRect b, int i) => V.DocToDip(l.Xf.MapPoint(Handles.At(b, i)));
    Point CDip(Layer l, SKRect b) => V.DocToDip(l.Xf.MapPoint(new SKPoint(b.MidX, b.MidY)));

    Point RotDip(Layer l, SKRect b)
    {
        var top = HDip(l, b, 1); var c = CDip(l, b);
        var dir = top - c;
        if (dir.Length < 1) dir = new Vector(0, -1); else dir.Normalize();
        return top + dir * 30;
    }

    bool SmallOnScreen(Layer l, SKRect b) => Dist(HDip(l, b, 0), HDip(l, b, 4)) < 44;

    int Hit(Layer l, SKRect b, Point dip)
    {
        if (b.IsEmpty) return -1;
        if (Dist(dip, RotDip(l, b)) < 11) return 9;
        bool small = SmallOnScreen(l, b);
        for (int i = 0; i < 8; i++)
        {
            if (small && i % 2 == 1) continue;
            if (Dist(dip, HDip(l, b, i)) < 9) return i;
        }
        return -1;
    }

    static bool Inside(Layer l, SKRect b, SKPoint doc) => l.Xf.TryInvert(out var inv) && b.Contains(inv.MapPoint(doc));

    public override void Down(ToolInput p)
    {
        if (D.Sel != null && D.Sel.Contains(p.Doc.X, p.Doc.Y))
        {
            if (FloatOps.Lift(D) == null) { W?.Toast(FloatOps.Why); return; }
        }
        else if (D.Active?.FloatOf != null)
        {
            // clicking outside the floating piece drops it in place
            var fl = D.Active; var fb = Box(fl);
            // this press only places it; it doesn't go on to drag the layer
            if (Hit(fl, fb, p.Dip) < 0 && !Inside(fl, fb, p.Doc)) { FloatOps.Commit(D); V.InvalidateAll(); V.Overlay.InvalidateVisual(); return; }
        }
        var l = D.Active; var b = Box(l);
        int h = Hit(l, b, p.Dip);
        if (h < 0)
        {
            if (b.IsEmpty || !l.Visible || !Inside(l, b, p.Doc))
            {
                var pick = DocOps.PickLayer(D, p.Doc);
                if (pick == null) { if (b.IsEmpty || !Inside(l, b, p.Doc)) { V.StartPan(p.Dip); return; } }
                else if (pick != l) { DocOps.SetActive(D, pick); l = pick; b = Box(l); V.InvalidateAll(); }
            }
            h = 8;
        }
        drag = h; L = l; box = b; x0 = l.Xf; p0 = p.Doc; before = D.Capture();
    }

    /// <summary>Drag handed over from a handle of the selection tool: start with handle h on the active (floating) layer.</summary>
    public void BeginHandle(ToolInput p, int h)
    {
        var l = D.Active; var b = Box(l);
        if (b.IsEmpty) return;
        drag = h; L = l; box = b; x0 = l.Xf; p0 = p.Doc; before = D.Capture();
    }

    public override void Move(ToolInput p)
    {
        if (drag < 0)
        {
            var l = D.Active; var b = Box(l);
            int h = Hit(l, b, p.Dip);
            var nc = h == 9 ? Cursors.Hand : h >= 0 ? Handles.CursorFor(CDip(l, b), HDip(l, b, h)) : Cursors.SizeAll;
            if (nc != cur) { cur = nc; V.UpdateCursor(); }
            return;
        }
        if (!p.Left) return;
        var old = L.Xf.MapRect(box);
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
            float curA = MathF.Atan2(x0.SkewY, x0.ScaleX) * 180 / MathF.PI;
            float snap = p.Shift ? 15 : 0;
            float tgt = curA + ang;
            if (snap > 0) tgt = MathF.Round(tgt / snap) * snap;
            else foreach (var s in new[] { -180f, -90f, 0f, 90f, 180f }) if (Math.Abs(tgt - s) < 2.5f) tgt = s;
            nx = DocOps.Mul(SKMatrix.CreateRotationDegrees(tgt - curA, c.X, c.Y), x0);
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
                if (fx) sx = (q.X - A.X) / (Hh.X - A.X);
                if (fy) sy = (q.Y - A.Y) / (Hh.Y - A.Y);
            }
            float minS = 2f / Math.Max(1, Math.Max(box.Width, box.Height));
            sx = Math.Max(sx, minS); sy = Math.Max(sy, minS);
            nx = DocOps.Mul(x0, DocOps.Mul(DocOps.T(A.X, A.Y), DocOps.Mul(SKMatrix.CreateScale(sx, sy), DocOps.T(-A.X, -A.Y))));
        }
        L.Xf = nx;
        V.InvalidateDocRect(SKRect.Union(old, L.Xf.MapRect(box)));
        V.Overlay.InvalidateVisual();
        W.OnLayerMoved();
    }

    public override void Up(ToolInput p)
    {
        Snap.Clear(); V.Overlay.InvalidateVisual();
        if (drag < 0) return;
        int d = drag; drag = -1;
        if (!L.Xf.Equals(x0))
        {
            D.Undo.Push(new StateStep(d == 8 ? Loc.T("xform.move") : d == 9 ? Loc.T("xform.rotate") : Loc.T("xform.resize"), before, D.Capture()));
            D.NotifyStructure();
        }
    }

    public override void Overlay(DrawingContext dc)
    {
        var l = D.Active; var b = Box(l);
        if (b.IsEmpty || !l.Visible) return;
        var c = new[] { HDip(l, b, 0), HDip(l, b, 2), HDip(l, b, 4), HDip(l, b, 6) };
        var g = new StreamGeometry();
        using (var ctx = g.Open()) { ctx.BeginFigure(c[0], false, true); ctx.LineTo(c[1], true, false); ctx.LineTo(c[2], true, false); ctx.LineTo(c[3], true, false); }
        dc.DrawGeometry(null, OverlayView.AccentPen, g);
        var rp = RotDip(l, b);
        dc.DrawLine(OverlayView.AccentPen, HDip(l, b, 1), rp);
        bool small = SmallOnScreen(l, b);
        for (int i = 0; i < 8; i++) { if (small && i % 2 == 1) continue; OverlayView.Handle(dc, HDip(l, b, i)); }
        dc.DrawEllipse(Brushes.White, OverlayView.AccentPen, rp, 6.5, 6.5);
        dc.DrawEllipse(OverlayView.Accent, null, rp, 2.2, 2.2);
        if (drag >= 0 && drag != 8)
        {
            var db = l.Xf.MapRect(b);
            string txt = drag == 9
                ? $"{Math.Round(MathF.Atan2(l.Xf.SkewY, l.Xf.ScaleX) * 180 / MathF.PI)}°"
                : $"{Math.Round(b.Width * Math.Sqrt(l.Xf.ScaleX * l.Xf.ScaleX + l.Xf.SkewY * l.Xf.SkewY))} × {Math.Round(b.Height * Math.Sqrt(l.Xf.SkewX * l.Xf.SkewX + l.Xf.ScaleY * l.Xf.ScaleY))}";
            var bottom = V.DocToDip(new SKPoint(db.MidX, db.Bottom));
            OverlayView.Pill(dc, V, txt, new Point(bottom.X, bottom.Y + 22));
        }
    }

    public override bool Key(Key k, ModifierKeys m)
    {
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
