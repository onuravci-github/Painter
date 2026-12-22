using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

// =====================================================================
/// <summary>Draws a shape by dragging; it goes onto the selected layer, or on its own layer if Settings.ObjectsOnNewLayer is on.</summary>
public sealed class ShapeTool : Tool
{
    public override string Id => "shape";
    public ShapeKind Kind = ShapeKind.Rectangle;
    bool drag; SKPoint a, b; Point downDip;
    public override Cursor Cursor => Cursors.Cross;

    public override void Down(ToolInput p) { drag = true; a = b = p.Doc; downDip = p.Dip; }

    public override void Move(ToolInput p)
    {
        if (!drag) return;
        b = Constrain(a, p.Doc, p.Shift);
        V.Overlay.InvalidateVisual();
    }

    SKPoint Constrain(SKPoint a, SKPoint q, bool shift)
    {
        if (!shift) return q;
        var d = q - a;
        if (Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            double ang = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
            float len = d.Length;
            return a + new SKPoint((float)Math.Cos(ang) * len, (float)Math.Sin(ang) * len);
        }
        float s = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        return a + new SKPoint(Math.Sign(d.X) * s, Math.Sign(d.Y) * s);
    }

    public override void Up(ToolInput p)
    {
        if (!drag) return;
        drag = false;
        V.Overlay.InvalidateVisual();
        if (Dist(downDip, p.Dip) < 4) return;
        b = Constrain(a, p.Doc, p.Shift);
        var bmp = Shapes.Render(Kind, a, b, W.Color, W.Settings.ShapeFill, W.Settings.ShapeWidth, out var o);
        if (W.Settings.ObjectsOnNewLayer) { DocOps.AddLayer(D, Loc.T("tool.shape"), bmp, DocOps.T(o.X, o.Y), Loc.T("tool.shape")); return; }
        // onto the selected layer (a single undo step)
        var pm = new PendingObject();
        pm.Begin(D, D.Active, D.Capture());
        pm.L = DocOps.AddLayer(D, Loc.T("tool.shape"), bmp, DocOps.T(o.X, o.Y), Loc.T("tool.shape"));
        pm.Track();
        var msg = pm.Finish(Loc.T("tool.shape"));
        if (msg != null) W.Toast(msg);
    }

    public override void Overlay(DrawingContext dc)
    {
        if (!drag) return;
        var c = W.Color;
        var brush = new SolidColorBrush(Color.FromArgb(200, c.Red, c.Green, c.Blue));
        double wd = Math.Max(1, W.Settings.ShapeWidth * V.DipPerDoc);
        var pen = new Pen(brush, wd) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        using var path = Shapes.Outline(Kind, a, b);
        var g = OverlayView.ToGeometry(path, V.DocToDip);
        bool line = Kind is ShapeKind.Line or ShapeKind.Arrow;
        if (line)
        {
            var pa = V.DocToDip(a);
            if (Kind == ShapeKind.Arrow)
            {
                using var head = Shapes.ArrowHead(a, b, W.Settings.ShapeWidth, out var se);
                dc.DrawLine(pen, pa, V.DocToDip(se));
                dc.DrawGeometry(brush, null, OverlayView.ToGeometry(head, V.DocToDip));
            }
            else dc.DrawLine(pen, pa, V.DocToDip(b));
        }
        else if (W.Settings.ShapeFill) dc.DrawGeometry(brush, null, g);
        else dc.DrawGeometry(null, pen, g);
        var r = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        var bottom = V.DocToDip(new SKPoint(r.MidX, r.Bottom));
        OverlayView.Pill(dc, V, line ? $"{Math.Round(SKPoint.Distance(a, b))} px" : $"{Math.Round(r.Width)} × {Math.Round(r.Height)}", new Point(bottom.X, bottom.Y + 22));
    }
}

// =====================================================================
/// <summary>
/// Click and type. Clicking a text layer again edits it. With Settings.ObjectsOnNewLayer off, a new text stays an editable text
/// layer while this tool is used on it; when finished (click elsewhere, tool change) it is drawn into the layer that was selected.
/// </summary>
public sealed class TextTool : Tool
{
    public override string Id => "text";
    public override Cursor Cursor => Cursors.IBeam;

    readonly PendingObject pend = new();   // new text waiting to be drawn into the selected layer
    readonly HashSet<Layer> known = null;  // unused while text stays its own layer (kept for the merge path)

    static readonly string[] TextSteps = { "extra.text", "extra.undo_edit_text", "extra.undo_text_style" };
    static bool OwnStep(string name) => TextSteps.Any(k => Loc.T(k) == name);

    /// <summary>Finds the text layer the started edit created (once it was committed).</summary>
    void Adopt()
    {
        if (!pend.Waiting || pend.L != null) return;
        if (pend.D != D) { pend.Reset(); return; }
        var nl = D.Layers.FirstOrDefault(l => l.Text != null && known != null && !known.Contains(l));
        if (nl != null) pend.L = nl;
        else if (!W.TextEditing) pend.Reset();   // nothing was typed
    }

    /// <summary>Draws a finished new text into its layer. Returns true if something was merged.</summary>
    public bool FinishPending()
    {
        if (!pend.Waiting || W.TextEditing) return false;
        Adopt();
        if (pend.L == null) return false;
        if (pend.D != D || !D.Layers.Contains(pend.L) || pend.L.Text == null) { pend.Reset(); return false; }
        var msg = pend.Finish(Loc.T("extra.text"), OwnStep);
        if (msg != null) W.Toast(msg);
        V.InvalidateAll();
        return true;
    }

    public static Layer TextLayerAt(Doc d, SKPoint pt)
    {
        for (int i = d.Layers.Count - 1; i >= 0; i--)
        {
            var L = d.Layers[i];
            if (L.Text == null || !L.Visible) continue;
            if (L.Xf.TryInvert(out var inv) && L.LocalRect.Contains(inv.MapPoint(pt))) return L;
        }
        return null;
    }

    public override void Down(ToolInput p)
    {
        if (W.TextEditing) { W.CommitText(); Adopt(); return; }
        Adopt();
        var hit = TextLayerAt(D, p.Doc);
        // clicked elsewhere: a new text waiting for its layer is finished first
        if (pend.Waiting && !(hit != null && pend.Is(hit)) && FinishPending()) hit = TextLayerAt(D, p.Doc);
        // text always stays an editable layer of its own (only shapes, lines and 3D objects go onto the selected layer)
        W.BeginTextEdit(hit, p.Doc);
    }

    public override void Deactivate() { W.CommitText(); FinishPending(); }
}

// =====================================================================
/// <summary>Collage: click an empty cell → photo; drag a filled one → pan, wheel → zoom, Shift+wheel → rotate.
/// The selected cell shows two handles: rotate (top) and zoom (bottom-right corner).</summary>
public sealed class CollageTool : Tool
{
    public override string Id => "collage";
    public int Hover = -1, Sel = -1;
    enum Mode { None, Pan, Rotate, Zoom }
    Mode mode; SKPoint p0, pan0; float rot0, zoom0, ang0, dist0; DocState before;
    DocState wheelBefore; string wheelName; readonly DispatcherTimer wheelCommit = new() { Interval = TimeSpan.FromMilliseconds(500) };
    public override bool HoverOverlay => true;
    /// <summary>Handle size and inset from the cell's edge (DIP).</summary>
    const double HandleR = 11, HandleInset = 22;

    public CollageTool()
    {
        wheelCommit.Tick += (s, e) =>
        {
            wheelCommit.Stop();
            if (wheelBefore != null && D != null) { D.Undo.Push(new StateStep(wheelName ?? Loc.T("tool.collage_zoom"), wheelBefore, D.Capture())); wheelBefore = null; W.BuildOptions(); }
        };
    }

    public override Cursor Cursor => Cursors.Hand;

    int CellAt(SKPoint pt)
    {
        var col = D.Collage;
        if (col == null) return -1;
        for (int i = 0; i < col.Cells.Count; i++) if (col.CellRect(D.W, D.H, col.Cells[i]).Contains(pt)) return i;
        return -1;
    }

    /// <summary>The selected cell, if it has a photo.</summary>
    public CollageCell SelCell => D?.Collage != null && Sel >= 0 && Sel < D.Collage.Cells.Count && D.Collage.Cells[Sel].Src != null ? D.Collage.Cells[Sel] : null;

    Rect CellDip(CollageCell c)
    {
        var r = D.Collage.CellRect(D.W, D.H, c);
        return new Rect(V.DocToDip(new SKPoint(r.Left, r.Top)), V.DocToDip(new SKPoint(r.Right, r.Bottom)));
    }

    /// <summary>Handle centers (DIP): rotate at the top middle, zoom at the bottom-right corner, both inside the cell.</summary>
    internal (Point rot, Point zoom) Handles(CollageCell c)
    {
        var r = CellDip(c);
        double inset = Math.Min(HandleInset, Math.Min(r.Width, r.Height) / 4);
        return (new Point(r.X + r.Width / 2, r.Y + inset), new Point(r.Right - inset, r.Bottom - inset));
    }

    SKPoint CellCenter(CollageCell c) { var r = D.Collage.CellRect(D.W, D.H, c); return new SKPoint(r.MidX, r.MidY); }
    static float Angle(SKPoint ctr, SKPoint p) => MathF.Atan2(p.Y - ctr.Y, p.X - ctr.X) * 180 / MathF.PI;

    public override void Down(ToolInput p)
    {
        if (D.Collage == null) { V.StartPan(p.Dip); return; }
        // the selected cell's handles come first (they may stick out over a neighbour)
        if (SelCell is CollageCell sc)
        {
            var (hr, hz) = Handles(sc);
            Mode m = Dist(p.Dip, hr) <= HandleR + 3 ? Mode.Rotate : Dist(p.Dip, hz) <= HandleR + 3 ? Mode.Zoom : Mode.None;
            if (m != Mode.None) { Begin(sc, p, m); return; }
        }
        int i = CellAt(p.Doc);
        if (i < 0) { V.StartPan(p.Dip); return; }
        bool changed = Sel != i;
        Sel = i;
        var c = D.Collage.Cells[i];
        if (c.Src == null || p.Clicks >= 2) { if (changed) W.BuildOptions(); W.PickCollagePhotos(i); return; }
        DocOps.SetActive(D, c.L);
        Begin(c, p, Mode.Pan);
        if (changed) W.BuildOptions();
    }

    void Begin(CollageCell c, ToolInput p, Mode m)
    {
        mode = m; p0 = p.Doc; pan0 = c.Pan; rot0 = c.Rot; zoom0 = c.Zoom; before = D.Capture();
        var ctr = CellCenter(c);
        ang0 = Angle(ctr, p.Doc); dist0 = Math.Max(4, SKPoint.Distance(ctr, p.Doc));
        V.Overlay.InvalidateVisual();
    }

    public override void Move(ToolInput p)
    {
        if (mode == Mode.None)
        {
            int h = CellAt(p.Doc);
            if (h != Hover) { Hover = h; V.Overlay.InvalidateVisual(); }
            return;
        }
        if (!p.Left) return;
        var c = SelCell;
        if (c == null) return;
        var ctr = CellCenter(c);
        switch (mode)
        {
            case Mode.Pan: c.Pan = pan0 + (p.Doc - p0); break;
            case Mode.Rotate:
            {
                float a = rot0 + (Angle(ctr, p.Doc) - ang0);
                if (p.Shift) a = MathF.Round(a / 15) * 15;
                c.Rot = NormDeg(a);
                break;
            }
            case Mode.Zoom: c.Zoom = Math.Clamp(zoom0 * SKPoint.Distance(ctr, p.Doc) / dist0, 1f, 6f); break;
        }
        Refresh(c);
    }

    public static float NormDeg(float a) { a %= 360; if (a > 180) a -= 360; if (a <= -180) a += 360; return MathF.Abs(a) < 0.01f ? 0 : a; }

    void Refresh(CollageCell c)
    {
        CollageOps.Bake(D, c);
        D.NotifyLayerPixels(c.L, new SKRectI(0, 0, c.L.Bmp.Width, c.L.Bmp.Height));
        V.Overlay.InvalidateVisual();
    }

    public override void Up(ToolInput p)
    {
        if (mode == Mode.None) return;
        var m = mode;
        mode = Mode.None;
        var c = SelCell;
        bool moved = c != null && (c.Pan != pan0 || c.Rot != rot0 || c.Zoom != zoom0);
        if (moved)
        {
            D.Undo.Push(new StateStep(Loc.T(m == Mode.Rotate ? "tool.collage_rotate" : m == Mode.Zoom ? "tool.collage_zoom" : "tool.collage_pan"), before, D.Capture()));
            D.NotifyStructure();
            if (m != Mode.Pan) W.BuildOptions();
        }
        before = null;
        V.Overlay.InvalidateVisual();
    }

    public override bool Wheel(ToolInput p, int delta)
    {
        if (D.Collage == null) return false;
        int i = CellAt(p.Doc);
        if (i < 0 || D.Collage.Cells[i].Src == null) return false;
        var c = D.Collage.Cells[i];
        wheelBefore ??= D.Capture();
        wheelName = Loc.T(p.Shift ? "tool.collage_rotate" : "tool.collage_zoom");
        if (p.Shift) c.Rot = NormDeg(c.Rot +
#if MAC
            delta / 24f); // a wheel step is 5°, a trackpad sends many small ones
#else
            Math.Sign(delta) * 5);
#endif
        else c.Zoom = Math.Clamp(c.Zoom * MathF.Pow(1.0016f, delta), 1f, 6f);
        Refresh(c);
        wheelCommit.Stop(); wheelCommit.Start();
        return true;
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if ((k == System.Windows.Input.Key.Delete || k == System.Windows.Input.Key.Back) && SelCell is CollageCell c)
        {
            CollageOps.Change(D, Loc.T("tool.collage_remove_photo"), () => { c.Src = null; c.Zoom = 1; c.Pan = default; c.Rot = 0; }, c);
            W.BuildOptions();
            return true;
        }
        return false;
    }

    /// <summary>Sets the selected cell's photo zoom / rotation (from the panel); one undo step per call.</summary>
    public void SetPhoto(string undo, Action<CollageCell> change)
    {
        if (SelCell is not CollageCell c) return;
        CollageOps.Change(D, undo, () => change(c), c);
        V.Overlay.InvalidateVisual();
    }

    public override void Overlay(DrawingContext dc)
    {
        var col = D.Collage;
        if (col == null) return;
        var dash = new Pen(OverlayView.Accent, 1.5) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
        for (int i = 0; i < col.Cells.Count; i++)
        {
            var c = col.Cells[i];
            var rect = CellDip(c);
            double rad = Math.Min(col.Radius * V.DipPerDoc, Math.Min(rect.Width, rect.Height) / 2);
            if (c.Src == null)
            {
                var ac = (U.Accent as SolidColorBrush)?.Color ?? Colors.SteelBlue;
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(i == Hover ? 46 : 22), ac.R, ac.G, ac.B)), dash, rect, rad, rad);
                var ctr = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                double s = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.12, 10, 28);
                var pp = new Pen(OverlayView.Accent, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawEllipse(Brushes.White, null, ctr, s * 1.25, s * 1.25);
                dc.DrawLine(pp, new Point(ctr.X - s * 0.55, ctr.Y), new Point(ctr.X + s * 0.55, ctr.Y));
                dc.DrawLine(pp, new Point(ctr.X, ctr.Y - s * 0.55), new Point(ctr.X, ctr.Y + s * 0.55));
            }
            else if (i == Sel || i == Hover)
                dc.DrawRoundedRectangle(null, new Pen(OverlayView.Accent, i == Sel ? 2.5 : 1.5), rect, rad, rad);
        }
        if (SelCell is CollageCell sc)
        {
            var (hr, hz) = Handles(sc);
            var ring = new Pen(OverlayView.Accent, 2);
            var ink = new Pen(OverlayView.Accent, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            // rotate handle: a circle with a curved arrow
            dc.DrawEllipse(Brushes.White, ring, hr, HandleR, HandleR);
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                double r = HandleR * 0.5;
                g.BeginFigure(new Point(hr.X + r, hr.Y), false, false);
                g.ArcTo(new Point(hr.X, hr.Y - r), new Size(r, r), 0, true, SweepDirection.Clockwise, true, true);
                g.BeginFigure(new Point(hr.X - 2.6, hr.Y - r - 2.6), false, false);
                g.LineTo(new Point(hr.X, hr.Y - r), true, true);
                g.LineTo(new Point(hr.X - 2.6, hr.Y - r + 2.6), true, true);
            }
            dc.DrawGeometry(null, ink, arc);
            // zoom handle: a circle with a diagonal double arrow
            dc.DrawEllipse(Brushes.White, ring, hz, HandleR, HandleR);
            double d = HandleR * 0.42;
            dc.DrawLine(ink, new Point(hz.X - d, hz.Y - d), new Point(hz.X + d, hz.Y + d));
            dc.DrawLine(ink, new Point(hz.X + d, hz.Y + d), new Point(hz.X + d - 3.2, hz.Y + d));
            dc.DrawLine(ink, new Point(hz.X + d, hz.Y + d), new Point(hz.X + d, hz.Y + d - 3.2));
            dc.DrawLine(ink, new Point(hz.X - d, hz.Y - d), new Point(hz.X - d + 3.2, hz.Y - d));
            dc.DrawLine(ink, new Point(hz.X - d, hz.Y - d), new Point(hz.X - d, hz.Y - d + 3.2));
            if (mode is Mode.Rotate or Mode.Zoom)
            {
                var r = CellDip(sc);
                OverlayView.Pill(dc, V, mode == Mode.Rotate ? $"{Math.Round(sc.Rot)}°" : Loc.F("main.percent", Math.Round(sc.Zoom * 100)), new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
            }
        }
    }
}
