using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

public abstract class Tool
{
    public CanvasView V;
    public MainWindow W;
    public Doc D => V.Doc;
    public abstract string Id { get; }
    public virtual Cursor Cursor => Cursors.Arrow;
    public virtual bool HoverOverlay => false;
    public virtual void Activate() { }
    public virtual void Deactivate() { }
    public virtual void Down(ToolInput p) { }
    public virtual void Move(ToolInput p) { }
    public virtual void Up(ToolInput p) { }
    public virtual void Overlay(DrawingContext dc) { }
    public virtual bool Key(Key k, ModifierKeys m) => false;
    /// <summary>If it returns true, the wheel doesn't zoom.</summary>
    public virtual bool Wheel(ToolInput p, int delta) => false;

    protected static double Dist(Point a, Point b) => (a - b).Length;
}

// =====================================================================
public sealed class BrushTool : Tool
{
    public override string Id => "brush";
    public BrushKind Kind = BrushKind.Brush;
    Stroke st;
    Obj3DPaint p3;   // painting on the surface of a 3D object
    Layer plainT;    // flat layer of a stroke started on the canvas (3D objects it passes over are painted too)
    bool grouped;
    SKPoint lastDoc;
    SKPoint? lastEnd;
    readonly DispatcherTimer spray;

    public BrushTool() { spray = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) }; spray.Tick += (s, e) => st?.Tick(); }

    public float Size => W.Settings.Size(Kind);
    public float Opacity => W.Settings.Opacity(Kind);
    public override Cursor Cursor => Cursors.None;
    public override bool HoverOverlay => true;

    // Ctrl + drag: brush size (grows to the right, shrinks to the left); the circle stays where it was clicked
    bool sizing; Point sizeDip; SKPoint sizeDoc; float size0;
    public bool Sizing => sizing;

    public override void Down(ToolInput p)
    {
        sizing = false;
        if (p.Ctrl && !p.Alt)
        {
            sizing = true; sizeDip = p.Dip; sizeDoc = p.Doc; size0 = Size;
            V.Overlay.InvalidateVisual();
            return;
        }
        if (p.Alt && Kind != BrushKind.Eraser) { W.PickColorAt(p.Doc); return; }
        // a stroke started on a 3D object paints only the object; a stroke started on the canvas draws on the canvas and also paints objects it passes over
        var (obj, plain) = Obj3DPaint.Targets(D, p.Doc, Size / 2 + (float)(16 / Math.Max(1e-3, V.DipPerDoc)));
        var main = obj ?? plain;
        if (main == null) { W.Toast(Loc.T("tool.no_layer_draw")); return; }
        if (!main.Visible) { W.Toast(Loc.T("tool.layer_hidden_eye")); return; }
        bool toCanvas = obj == null && D.Active?.Obj3D != null;
        DocOps.SetActive(D, main);
        if (toCanvas) W.Toast(Loc.F("tool.drawing_on_canvas", main.Name));
        bool er = Kind == BrushKind.Eraser;
        if (obj != null && Kind == BrushKind.Blender) { W.Toast(Loc.T("tool.blender_flat")); return; }
        D.Undo.BeginGroup(obj != null ? (er ? Loc.T("otool.erase") : Loc.T("otool.paint")) : BrushDefs.Name(Kind)); grouped = true;
        bool line = p.Shift && lastEnd != null;
        if (obj != null)
        {
            p3 = Obj3DPaint.Begin(D, obj, W, Kind, W.Color, Size, Opacity);
            if (line) p3.Line(lastEnd.Value, p.Doc); else p3.Add(p.Doc);
        }
        else
        {
            plainT = plain;
            st = Stroke.Begin(D, Kind, W.Color, Size, Opacity);
            if (line) st.Line(lastEnd.Value, p.Doc); else st.Add(p.Doc);
            if (Kind == BrushKind.Airbrush) spray.Start();
            Attach(line ? lastEnd.Value : p.Doc, p.Doc);
        }
        lastDoc = p.Doc;
    }

    /// <summary>If a stroke in progress on the canvas reaches a 3D object, start painting that object too (checked along the a→b path).</summary>
    void Attach(SKPoint a, SKPoint b)
    {
        if (p3 != null || plainT == null || Kind == BrushKind.Blender) return;
        float len = SKPoint.Distance(a, b), step = Math.Max(2f, Size * 0.25f);
        int n = Math.Clamp((int)(len / step), 0, 200);
        for (int i = 0; i <= n; i++)
        {
            var q = n == 0 ? b : a + new SKPoint((b.X - a.X) * i / n, (b.Y - a.Y) * i / n);
            var o = Obj3DPaint.ObjAt(D, q, plainT);
            if (o == null) continue;
            p3 = Obj3DPaint.Begin(D, o, W, Kind, W.Color, Size, Opacity, quiet: true);
            p3.Line(a, b);
            return;
        }
    }

    public override void Move(ToolInput p)
    {
        if (sizing)
        {
            if (!p.Left) return;
            double dx = p.Dip.X - sizeDip.X;
            float ns = (float)Math.Round(Math.Clamp(size0 + 2 * dx / Math.Max(1e-4, V.DipPerDoc), 1, 500));
            if (ns != Size) { W.Settings.Sizes[Kind.ToString()] = ns; V.Overlay.InvalidateVisual(); }
            return;
        }
        if (st == null && p3 == null) { if (p.Alt && p.Left && Kind != BrushKind.Eraser) W.PickColorAt(p.Doc); return; }
        if (!p.Left) return;
        st?.Add(p.Doc);
        if (p3 != null) p3.Add(p.Doc); else Attach(lastDoc, p.Doc);
        lastDoc = p.Doc;
    }

    public override void Up(ToolInput p)
    {
        if (sizing) { sizing = false; W.Settings.Save(); W.BuildOptions(); V.Overlay.InvalidateVisual(); return; }
        spray.Stop();
        if (st == null && p3 == null) return;
        p3?.Add(p.Doc);
        Finish();
    }

    void Finish()
    {
        SKPoint? end = null;
        if (p3 != null) { p3.End(); if (!p3.Missed) end = p3.Last; p3 = null; }
        if (st != null) { st.End(); end = st.Last; st = null; }
        plainT = null;
        if (grouped) { grouped = false; D.Undo.EndGroup(); }
        lastEnd = end;
    }

    public override void Deactivate()
    {
        if (sizing) { sizing = false; W.Settings.Save(); }
        spray.Stop();
        if (st != null || p3 != null || grouped) Finish();
    }

    public override void Overlay(DrawingContext dc)
    {
        if (sizing)
        {
            var sc = V.DocToDip(sizeDoc);
            double sr = Math.Max(1.5, Size / 2 * V.DipPerDoc);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, W.Color.Red, W.Color.Green, W.Color.Blue)), new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 3), sc, sr, sr);
            dc.DrawEllipse(null, OverlayView.DarkPen, sc, sr, sr);
            OverlayView.Pill(dc, V, $"{Size:0} px", new Point(sc.X, sc.Y - sr - 18));
            return;
        }
        if (!V.HoverIn) return;
        var c = V.DocToDip(V.HoverDoc);
        double r = Size / 2 * V.DipPerDoc;
        if (r < 3)
        {
            dc.DrawLine(OverlayView.WhitePen, new Point(c.X - 6, c.Y), new Point(c.X + 6, c.Y));
            dc.DrawLine(OverlayView.WhitePen, new Point(c.X, c.Y - 6), new Point(c.X, c.Y + 6));
            dc.DrawLine(OverlayView.DarkPen, new Point(c.X - 5, c.Y), new Point(c.X + 5, c.Y));
            dc.DrawLine(OverlayView.DarkPen, new Point(c.X, c.Y - 5), new Point(c.X, c.Y + 5));
            return;
        }
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), 3), c, r, r);
        dc.DrawEllipse(null, OverlayView.DarkPen, c, r, r);
    }
}

// =====================================================================
public sealed class FillTool : Tool
{
    public override string Id => "fill";
    public override Cursor Cursor => Cursors.Cross;
    public override void Down(ToolInput p)
    {
        if (p.Alt) { W.PickColorAt(p.Doc); return; }
        var (obj, plain) = Obj3DPaint.Targets(D, p.Doc, 0);
        if (obj != null)
        {
            // 3D object: the bucket changes the object's own color (paint on top of it stays)
            DocOps.SetActive(D, obj);
            Obj3DTool.Restyle(D, obj, W.Color, obj.Obj3D.Gloss, merge: false);
            return;
        }
        if (plain == null) { W.Toast(Loc.T("tool.no_layer_fill")); return; }
        if (!plain.Visible) { W.Toast(Loc.T("tool.layer_hidden")); return; }
        if (D.Active?.Obj3D != null) W.Toast(Loc.F("tool.filling_canvas", plain.Name));
        DocOps.SetActive(D, plain);
        DocOps.Fill(D, p.Doc, W.Color, W.Settings.FillTol, W.Settings.FillAll);
    }
}

// =====================================================================
public sealed class PickTool : Tool
{
    public override string Id => "pick";
    public override Cursor Cursor => Cursors.Cross;
    public override void Down(ToolInput p) => W.PickColorAt(p.Doc);
    public override void Move(ToolInput p) { if (p.Left) W.PickColorAt(p.Doc); }
    public override void Up(ToolInput p) => W.AfterPick();
}

// =====================================================================
public enum SelShape { Rectangle, Ellipse, Freehand, Magic }

public sealed class SelectTool : Tool
{
    public override string Id => "select";
    public SelShape Shape = SelShape.Rectangle;
    /// <summary>0 new, 1 add, 2 subtract</summary>
    public int Op;
    bool drag;
    SKPoint a, b;
    readonly List<SKPoint> lasso = new();
    Point downDip;

    Cursor cur = Cursors.Cross;
    public override Cursor Cursor => cur;

    // resize (0..7) and rotate (9) handles on the selection frame
    bool ShowHandles => D?.Sel != null && !drag && Shape != SelShape.Magic;
    SKRect SelBox => D.Sel.Bounds;
    Point SH(int i) => V.DocToDip(Handles.At(SelBox, i));
    HandleFrame Shown() => new HandleFrame(V, SH(0), SH(2), SH(4), SH(6)) { Dashed = true }.With(Side.Top, "f_rotate", Loc.T("frame.rotate")).With(Side.Right, "stamp", Loc.T("frame.stamp_tip")).With(Side.Left, "check", Loc.T("main.deselect_tip"));
    /// <summary>0..7: a handle, Button + side: a round button, -1: none.</summary>
    int SelHit(Point dip) => !ShowHandles || SelBox.IsEmpty ? -1 : Shown().Hit(dip);
    int hover = -1;

    // pressed inside the selection: if dragged, the selected area is moved; if released without dragging, nothing changes
    bool pendingMove; SKPoint pendDoc; Point pendDip;

    public override void Deactivate() { if (W.TObj.Holding) W.TObj.Drop(); pendingMove = false; drag = false; }

    public override void Down(ToolInput p)
    {
        pendingMove = false;
        // an object under the pointer (or a handle of the chosen one): it is taken, as in Paint 3D
        bool onSel = !p.Shift && !p.Alt && (SelHit(p.Dip) >= 0 || (D.Sel != null && D.Sel.Contains(p.Doc.X, p.Doc.Y)));
        if (!onSel && !p.Shift && !p.Alt && Shape != SelShape.Magic) { if (W.TObj.Grab(p)) { if (D.Sel != null) DocOps.Deselect(D); return; } W.TObj.LetGo(); }
        // handle on the selection frame: lift the selected area, resize / rotate
        int sh = !p.Shift && !p.Alt && W != null ? SelHit(p.Dip) : -1;
        if (sh == HandleFrame.Of(Side.Left)) { DocOps.Deselect(D); V.Overlay.InvalidateVisual(); return; }
        if (sh >= 0)
        {
            if (FloatOps.Lift(D) == null) { W.Toast(FloatOps.Why); return; }
            W.SelectTool(W.TMove);
            if (sh == HandleFrame.Of(Side.Right)) { FloatOps.Stamp(D); W.Toast(Loc.T("frame.stamped")); return; }
            W.TMove.BeginHandle(p, sh >= HandleFrame.Button ? 9 : sh);
            return;
        }
        // grab inside the selection and drag: move the selected area (like in Paint)
        if (D.Sel != null && !p.Shift && !p.Alt && D.Sel.Contains(p.Doc.X, p.Doc.Y) && W != null)
        {
            pendingMove = true; pendDoc = p.Doc; pendDip = p.Dip;
            return;
        }
        if (Shape == SelShape.Magic) { WandAt(p.Doc, p.Shift ? 1 : p.Alt ? 2 : Op); return; }
        drag = true; a = b = Shape == SelShape.Freehand || p.Alt ? p.Doc : Snap.Point(W, D, null, p.Doc, V.DipPerDoc); downDip = p.Dip;
        lasso.Clear(); lasso.Add(p.Doc);
    }

    void WandAt(SKPoint pt, int op)
    {
        V.Cursor = Cursors.Wait;
        try
        {
            var path = Wand.Select(D, pt, W.Settings.WandTol, W.Settings.WandAll);
            if (path == null) { if (op == 0) DocOps.Deselect(D); }
            else DocOps.SetSelection(D, path, op, inside: true);
        }
        finally { V.UpdateCursor(); }
        V.Overlay.InvalidateVisual();
    }

    public override void Move(ToolInput p)
    {
        if (W.TObj.Holding) { if (p.Left) W.TObj.Drag(p); return; }
        if (pendingMove)
        {
            if (!p.Left) { pendingMove = false; return; }
            if (Dist(p.Dip, pendDip) <= 4) return;
            pendingMove = false;
            if (FloatOps.Lift(D) == null) { W.Toast(FloatOps.Why); return; }
            W.SelectTool(W.TMove);
            W.TMove.BeginHandle(new ToolInput { Doc = pendDoc, Dip = pendDip, Left = true, Clicks = 1 }, 8);
            W.TMove.Move(p);
            return;
        }
        if (!drag)
        {
            if (Shape != SelShape.Magic && SelHit(p.Dip) < 0 && W.TObj.Over(p) is Cursor oc) { hover = -1; if (oc != cur) { cur = oc; V.UpdateCursor(); } return; }
            int h = SelHit(p.Dip);
            if (h != hover) { hover = h; V.Overlay.InvalidateVisual(); }
            var nc = h >= HandleFrame.Button ? Cursors.Hand : h >= 0 ? Handles.CursorFor(V.DocToDip(new SKPoint(SelBox.MidX, SelBox.MidY)), SH(h))
                : D.Sel != null && D.Sel.Contains(p.Doc.X, p.Doc.Y) ? Cursors.SizeAll : Cursors.Cross;
            if (nc != cur) { cur = nc; V.UpdateCursor(); }
            return;
        }
        b = Shape == SelShape.Freehand || p.Alt ? p.Doc : Snap.Point(W, D, null, p.Doc, V.DipPerDoc);
        if (p.Ctrl && Shape != SelShape.Freehand)
        {
            float s = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            b = new SKPoint(a.X + Math.Sign(b.X - a.X) * s, a.Y + Math.Sign(b.Y - a.Y) * s);
        }
        if (Shape == SelShape.Freehand && SKPoint.Distance(lasso[^1], p.Doc) * V.DipPerDoc > 1.5) lasso.Add(p.Doc);
        V.Overlay.InvalidateVisual();
    }

    SKRect R => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    public override void Up(ToolInput p)
    {
        if (W.TObj.Holding) { W.TObj.Drop(); return; }
        if (pendingMove)
        {
            // click without dragging: the selection stays as is (with the magic wand the clicked spot is reselected)
            pendingMove = false;
            if (Shape == SelShape.Magic) WandAt(pendDoc, Op);
            return;
        }
        if (!drag) return;
        drag = false;
        Snap.Clear();
        int op = p.Shift ? 1 : p.Alt ? 2 : Op;
        bool tiny = Dist(downDip, p.Dip) < 3;
        if (tiny)
        {
            if (op == 0) DocOps.Deselect(D);
            V.Overlay.InvalidateVisual();
            return;
        }
        SKPath path;
        if (Shape == SelShape.Freehand)
        {
            if (lasso.Count < 3) { V.Overlay.InvalidateVisual(); return; }
            path = new SKPath(); path.AddPoly(lasso.ToArray(), true);
        }
        else if (Shape == SelShape.Ellipse) path = DocOps.Ellipse(R);
        else { path = new SKPath(); path.AddRect(R); }
        DocOps.SetSelection(D, path, op);
        V.Overlay.InvalidateVisual();
    }

    public override void Overlay(DrawingContext dc)
    {
        if (!drag)
        {
            if (Shape != SelShape.Magic) W.TObj.ShowFrame(dc);
            if (!ShowHandles || SelBox.IsEmpty) return;
            Shown().Draw(dc, V.HoverIn ? hover : -1);
            return;
        }
        var pen = new Pen(OverlayView.Accent, 1.5) { DashStyle = new DashStyle(new[] { 3.0, 2.0 }, 0) };
        if (Shape == SelShape.Freehand)
        {
            if (lasso.Count < 2) return;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(V.DocToDip(lasso[0]), true, false);
                for (int i = 1; i < lasso.Count; i++) ctx.LineTo(V.DocToDip(lasso[i]), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(28, 37, 99, 235)), pen, g);
            return;
        }
        var r = new Rect(V.DocToDip(new SKPoint(R.Left, R.Top)), V.DocToDip(new SKPoint(R.Right, R.Bottom)));
        var fill = new SolidColorBrush(Color.FromArgb(28, 37, 99, 235));
        if (Shape == SelShape.Ellipse) dc.DrawEllipse(fill, pen, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
        else dc.DrawRectangle(fill, pen, r);
        OverlayView.Pill(dc, V, $"{Math.Round(R.Width)} × {Math.Round(R.Height)}", new Point(r.X + r.Width / 2, r.Bottom + 18));
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if (k == System.Windows.Input.Key.Escape && D.Sel != null) { DocOps.Deselect(D); return true; }
        if (k == System.Windows.Input.Key.Escape && (W.TObj.CancelDrag() || W.TObj.Chosen != null)) { W.TObj.LetGo(); return true; }
        return D.Sel == null && W.TObj.Nudge(k, m);
    }
}
