using SkiaSharp;

namespace Painter;

/// <summary>
/// Moving the selection like in Paint: the selected area is lifted into a temporary "moved piece" layer,
/// and when done (clicking elsewhere, switching tools, Esc/Enter, saving) it is put back into the layer it came from.
/// </summary>
public static class FloatOps
{
    static bool Plain(Layer l) => l != null && l.Text == null && l.Obj3D == null && l.Vec == null;

    /// <summary>Reason shown to the user when Lift returns null.</summary>
    public static string Why;

    static bool HasPixels(Doc d, Layer l)
    {
        if (l == null || !l.Visible) return false;
        var prev = d.Active; d.Active = l;
        try { using var b = DocOps.CopySelection(d, out _); return b != null; }
        finally { d.Active = prev; }
    }

    /// <summary>Lifts the selected area. If the active layer has nothing under the selection, uses the topmost layer that has drawing there.</summary>
    public static Layer Lift(Doc d)
    {
        Why = Loc.T("doc.nothing_to_move");
        if (d.Sel == null) return null;
        Commit(d);
        var src = d.Active;
        if (!HasPixels(d, src) || src.Obj3D != null)
        {
            src = null;
            for (int i = d.Layers.Count - 1; i >= 0; i--)
                if (d.Layers[i].Obj3D == null && HasPixels(d, d.Layers[i])) { src = d.Layers[i]; break; }
            if (src == null) return null;
        }
        if (!Plain(src))
        {
            Why = Loc.T("doc.cant_move_piece");
            return null;
        }
        d.Active = src;
        var selBox = SKRect.Intersect(d.Sel.Bounds, d.CanvasRect);
        var L = DocOps.SelectionToLayer(d, true, Loc.T("undo.move_selection"), l =>
        {
            // keep the handles on the selection's frame (even if the content is smaller)
            var o = l.Xf.MapPoint(new SKPoint(0, 0));
            var fb = selBox; fb.Offset(-o.X, -o.Y);
            l.FloatBox = fb;
            l.Name = Loc.T("doc.moved_piece");
            l.FloatOf = src;
            l.Opacity = src.Opacity; // a piece taken from a semi-transparent layer should look the same while moving
        });
        return L;
    }

    /// <summary>Stamp: draws the moved piece into its layer and keeps holding it, so it can be put down again somewhere else.</summary>
    public static bool Stamp(Doc d)
    {
        var f = d?.Layers.FirstOrDefault(l => l.FloatOf != null); var t = f?.FloatOf; if (t == null || !d.Layers.Contains(t) || !Plain(t) || !t.Visible || !f.Visible || !t.Xf.TryInvert(out var inv)) return false;
        var before = d.Capture(); var m = DocOps.Mul(inv, f.Xf); var cur = new SKRectI(0, 0, t.Bmp.Width, t.Bmp.Height);
        var nr = t.IsBackground ? cur : SKRectI.Union(cur, Pix.Out(m.MapRect(new SKRect(0, 0, f.Bmp.Width, f.Bmp.Height)))); if (nr.Width > 16384 || nr.Height > 16384) nr = cur;
        var nb = Pix.New(nr.Width, nr.Height); Pix.Copy(t.Bmp, cur, nb, -nr.Left, -nr.Top);
        using (var c = new SKCanvas(nb)) using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium }) { c.SetMatrix(DocOps.Mul(DocOps.T(-nr.Left, -nr.Top), m)); c.DrawBitmap(f.Bmp, 0, 0, p); }
        t.Bmp = nb; t.Xf = DocOps.Mul(t.Xf, DocOps.T(nr.Left, nr.Top)); t.TouchAll(); d.Undo.Push(new StateStep(Loc.T("frame.stamp"), before, d.Capture())); d.NotifyAll(); return true;
    }

    public static bool HasFloat(Doc d)
    {
        if (d == null) return false;
        foreach (var l in d.Layers) if (l.FloatOf != null) return true;
        return false;
    }

    /// <summary>Puts the moved piece back into the pixels of the layer it came from (the layer's opacity and position are kept).</summary>
    public static bool Commit(Doc d)
    {
        if (d == null) return false;
        Layer f = null;
        foreach (var l in d.Layers) if (l.FloatOf != null) { f = l; break; }
        if (f == null) return false;
        var target = f.FloatOf;
        if (!d.Layers.Contains(target) || !Plain(target) || !Plain(f) || target == f)
        {
            // source layer is gone: the piece stays as its own layer
            f.FloatOf = null; f.FloatBox = null;
            d.NotifyStructure();
            return false;
        }
        // don't place while hidden: place it once visible (at the next opportunity)
        if (!target.Visible || !f.Visible) return false;
        if (!target.Xf.TryInvert(out var inv)) return false;
        var m = DocOps.Mul(inv, f.Xf); // piece pixel → target layer pixel
        var cur = new SKRectI(0, 0, target.Bmp.Width, target.Bmp.Height);
        var need = Pix.Out(m.MapRect(new SKRect(0, 0, f.Bmp.Width, f.Bmp.Height)));
        var nr = target.IsBackground ? cur : SKRectI.Union(cur, need);
        if (nr.Width > 16384 || nr.Height > 16384) nr = SKRectI.Intersect(nr, SKRectI.Inflate(cur, 8192 - cur.Width / 2, 8192 - cur.Height / 2));

        var before = d.Capture();
        var nb = Pix.New(nr.Width, nr.Height);
        Pix.Copy(target.Bmp, cur, nb, -nr.Left, -nr.Top);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium })
        {
            var dm = DocOps.Mul(DocOps.T(-nr.Left, -nr.Top), m);
            c.SetMatrix(dm);
            c.DrawBitmap(f.Bmp, 0, 0, p);
        }
        var prev = d.Active;
        target.Bmp = nb;
        target.Xf = DocOps.Mul(target.Xf, DocOps.T(nr.Left, nr.Top));
        target.TouchAll();
        d.Layers.Remove(f);
        f.FloatOf = null; f.FloatBox = null;
        d.Active = prev != f && prev != null && d.Layers.Contains(prev) ? prev : target;
        d.Undo.Push(new StateStep(Loc.T("undo.place_selection"), before, d.Capture()));
        d.NotifyAll();
        return true;
    }
}
