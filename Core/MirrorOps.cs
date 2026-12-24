using SkiaSharp;

namespace Painter;

/// <summary>Flipping the selected area in place and placing a mirrored copy next to it.</summary>
public static class MirrorOps
{
    /// <summary>Flips the selected area (on the active layer) horizontally/vertically around the selection's center.</summary>
    public static bool FlipSelection(Doc d, bool horizontal)
    {
        if (d.Sel == null) return false;
        if (d.Active?.Obj3D != null) { if (Doc.PlainTarget(d) is not Layer q) return false; d.Active = q; } // (the picture is flipped, not an object)
        var bmp = DocOps.CopySelection(d, out var o);
        if (bmp == null) return false;
        var sel = new SKPath(d.Sel);
        var b = sel.Bounds;
        var m = horizontal ? SKMatrix.CreateScale(-1, 1, b.MidX, b.MidY) : SKMatrix.CreateScale(1, -1, b.MidX, b.MidY);
        var mirrored = new SKPath(sel); mirrored.Transform(m);
        var area = SKRect.Union(b, mirrored.Bounds);
        var L = d.Active;
        bool ok = DocOps.PixelEdit(d, L, area, horizontal ? Loc.T("undo.flip_selection_h") : Loc.T("undo.flip_selection_v"), c =>
        {
            using (var clear = L.IsBackground ? new SKPaint { Color = L.BgColor, IsAntialias = true, BlendMode = SKBlendMode.Src }
                                              : new SKPaint { Color = SKColors.Black, IsAntialias = true, BlendMode = SKBlendMode.DstOut })
                c.DrawPath(sel, clear);
            c.Save();
            c.Concat(ref m);
            using var p = new SKPaint { FilterQuality = SKFilterQuality.Low };
            c.DrawBitmap(bmp, o.X, o.Y, p);
            c.Restore();
        });
        bmp.Dispose();
        return ok;
    }

    /// <summary>Places a mirrored copy of the selected area as a new layer right next to it (to the right or below).</summary>
    public static Layer MirrorCopy(Doc d, bool horizontal)
    {
        var bmp = DocOps.CopySelection(d, out var o);
        if (bmp == null) return null;
        float w = bmp.Width, h = bmp.Height;
        // mirror and place it just to the right of / below the selection
        var xf = horizontal
            ? new SKMatrix(-1, 0, o.X + 2 * w, 0, 1, o.Y, 0, 0, 1)
            : new SKMatrix(1, 0, o.X, 0, -1, o.Y + 2 * h, 0, 0, 1);
        return DocOps.AddLayer(d, Loc.T("doc.mirror_layer"), bmp, xf, Loc.T("undo.mirror_copy"));
    }
}
