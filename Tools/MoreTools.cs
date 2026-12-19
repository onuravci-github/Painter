using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

// =====================================================================
/// <summary>Draws a shape by dragging; each shape goes on its own layer (it can then be adjusted with Move).</summary>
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
        DocOps.AddLayer(D, Loc.T("tool.shape"), bmp, DocOps.T(o.X, o.Y), Loc.T("tool.shape"));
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
/// <summary>Click and type. Clicking a text layer again edits it.</summary>
public sealed class TextTool : Tool
{
    public override string Id => "text";
    public override Cursor Cursor => Cursors.IBeam;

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
        if (W.TextEditing) { W.CommitText(); return; }
        var hit = TextLayerAt(D, p.Doc);
        W.BeginTextEdit(hit, p.Doc);
    }

    public override void Deactivate() => W.CommitText();
}

// =====================================================================
/// <summary>Collage: click an empty cell → photo; drag a filled one → pan, wheel → zoom.</summary>
public sealed class CollageTool : Tool
{
    public override string Id => "collage";
    public int Hover = -1, Sel = -1;
    bool drag; SKPoint p0, pan0; DocState before;
    DocState wheelBefore; readonly DispatcherTimer wheelCommit = new() { Interval = TimeSpan.FromMilliseconds(500) };
    public override bool HoverOverlay => true;

    public CollageTool()
    {
        wheelCommit.Tick += (s, e) =>
        {
            wheelCommit.Stop();
            if (wheelBefore != null && D != null) { D.Undo.Push(new StateStep(Loc.T("tool.collage_zoom"), wheelBefore, D.Capture())); wheelBefore = null; }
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

    public override void Down(ToolInput p)
    {
        if (D.Collage == null) { V.StartPan(p.Dip); return; }
        int i = CellAt(p.Doc);
        if (i < 0) { V.StartPan(p.Dip); return; }
        Sel = i;
        var c = D.Collage.Cells[i];
        if (c.Src == null || p.Clicks >= 2) { W.PickCollagePhotos(i); return; }
        DocOps.SetActive(D, c.L);
        drag = true; p0 = p.Doc; pan0 = c.Pan; before = D.Capture();
        V.Overlay.InvalidateVisual();
    }

    public override void Move(ToolInput p)
    {
        if (!drag)
        {
            int h = CellAt(p.Doc);
            if (h != Hover) { Hover = h; V.Overlay.InvalidateVisual(); }
            return;
        }
        if (!p.Left) return;
        var c = D.Collage.Cells[Sel];
        c.Pan = pan0 + (p.Doc - p0);
        CollageOps.Bake(D, c);
        D.NotifyLayerPixels(c.L, new SKRectI(0, 0, c.L.Bmp.Width, c.L.Bmp.Height));
    }

    public override void Up(ToolInput p)
    {
        if (!drag) return;
        drag = false;
        D.Undo.Push(new StateStep(Loc.T("tool.collage_pan"), before, D.Capture()));
        D.NotifyStructure();
    }

    public override bool Wheel(ToolInput p, int delta)
    {
        if (D.Collage == null) return false;
        int i = CellAt(p.Doc);
        if (i < 0 || D.Collage.Cells[i].Src == null) return false;
        var c = D.Collage.Cells[i];
        wheelBefore ??= D.Capture();
        c.Zoom = Math.Clamp(c.Zoom * MathF.Pow(1.0016f, delta), 1f, 6f);
        CollageOps.Bake(D, c);
        D.NotifyLayerPixels(c.L, new SKRectI(0, 0, c.L.Bmp.Width, c.L.Bmp.Height));
        wheelCommit.Stop(); wheelCommit.Start();
        return true;
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if ((k == System.Windows.Input.Key.Delete || k == System.Windows.Input.Key.Back) && D.Collage != null && Sel >= 0 && Sel < D.Collage.Cells.Count && D.Collage.Cells[Sel].Src != null)
        {
            var c = D.Collage.Cells[Sel];
            CollageOps.Change(D, Loc.T("tool.collage_remove_photo"), () => { c.Src = null; c.Zoom = 1; c.Pan = default; }, c);
            return true;
        }
        return false;
    }

    public override void Overlay(DrawingContext dc)
    {
        var col = D.Collage;
        if (col == null) return;
        var dash = new Pen(OverlayView.Accent, 1.5) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
        for (int i = 0; i < col.Cells.Count; i++)
        {
            var c = col.Cells[i];
            var r = col.CellRect(D.W, D.H, c);
            var rect = new Rect(V.DocToDip(new SKPoint(r.Left, r.Top)), V.DocToDip(new SKPoint(r.Right, r.Bottom)));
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
    }
}
