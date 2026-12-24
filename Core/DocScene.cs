using System.Numerics;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Painter;

/// <summary>
/// The 3D objects of a document. Every object keeps its shape, pose, color, paint and depth for as long as the project exists; it is drawn from
/// those each time and never becomes part of a picture layer (only an exported PNG/JPG is flat). Neighboring objects in the layer list are one
/// scene: at every pixel the nearest one wins, so they cover and cut through each other correctly whatever order they were made in.
/// </summary>
public static unsafe class DocScene
{
    /// <summary>An object's size compared to the side of its square (Obj3DInfo.Size).</summary>
    public const float UnitPx = 0.43f;
    /// <summary>Side of the square all new objects have; how large they are is in the layer's transform.</summary>
    public const int Side = 512;

    public static bool Shown(Layer L) => L.Obj3D != null && L.Visible && L.Opacity > 0.02f && !L.EditHidden;
    /// <summary>Radius of the object's bounding sphere in document pixels.</summary>
    public static float Radius(Layer L) => UnitPx * L.Obj3D.Size * L.Scale;
    public static float Depth(Layer L) => float.IsNaN(L.Obj3D.Z) ? Touch(L) : L.Obj3D.Z;

    // ---------------------------------------------------------------- drawing

    sealed class Kept { public Obj3DInfo Info; public SKMatrix M; public SKRectI Clip; public ObjPicture Pic; }
    static readonly ConditionalWeakTable<Layer, Kept> kept = new();
#if LOCAL_TESTS
    internal static void Forget() => kept.Clear();
#endif

    /// <summary>Draws one scene (objects that lie next to each other in the layer list). view: the whole visible area when this is the canvas on
    /// the screen; objects that don't change are then not worked out again. canvas: there is paper; it hides what is behind it.</summary>
    public static void Draw(SKCanvas c, IEnumerable<Layer> objects, SKMatrix docToTarget, float? opacity = null, bool ignoreVisible = false, SKRectI? view = null, bool canvas = false)
    {
        var total = DocOps.Mul(c.TotalMatrix, docToTarget); var dirty = c.DeviceClipBounds; if (dirty.IsEmpty) return; var area = view ?? dirty; var pics = new List<(ObjPicture, float)>(); var box = SKRectI.Empty;
        var shown = objects.Where(L => L.Obj3D != null && !L.EditHidden && (ignoreVisible || L.Visible) && (opacity ?? L.Opacity) > 0.002f).ToList(); var made = new ObjPicture[shown.Count];
        void Make(int i) => made[i] = Picture(shown[i], DocOps.Mul(total, shown[i].Xf), area, view != null);
        if (made.Length == 1) Make(0); else Parallel.For(0, made.Length, Make);
        for (int i = 0; i < made.Length; i++)
        {
            var pic = made[i]; if (pic == null) continue; float op = opacity ?? shown[i].Opacity; var r = SKRectI.Intersect(new SKRectI(pic.X, pic.Y, pic.X + pic.W, pic.Y + pic.H), dirty); if (r.IsEmpty) continue;
            pics.Add((pic, op)); box = Pix.Union(box, r);
        }
        if (box.IsEmpty) return;
        using var b = Pix.New(box.Width, box.Height); ObjDraw.Merge(pics, box, (uint*)b.GetPixels(), b.RowBytes / 4, canvas); b.NotifyPixelsChanged();
        c.Save(); c.ResetMatrix(); c.DrawBitmap(b, box.Left, box.Top); c.Restore();
    }

    static ObjPicture Picture(Layer L, SKMatrix m, SKRectI area, bool keep)
    {
        var o = L.Obj3D; ObjPicture Make(SKMatrix q, SKRectI clip, ObjPicture old) => ObjDraw.Draw(ObjDraw.Flat(o, q, Depth(L), Radius(L)), clip, o.Color, o.Gloss, o.Paint, o.Kind, Obj3DRender.LightPos(o.LX, o.LY), old);
        if (!keep) return Make(m, area, null);
        // moving the view by whole pixels only shifts the picture
        int ix = (int)MathF.Floor(m.TransX), iy = (int)MathF.Floor(m.TransY); m.TransX -= ix; m.TransY -= iy; area.Offset(-ix, -iy); var k = kept.GetOrCreateValue(L);
        var full = Pix.Out(m.MapRect(new SKRect(0, 0, o.Size, o.Size))); var clip = area.Contains(full) ? full : (long)full.Width * full.Height < 3_000_000 ? full : area;
        if (k.Info != o || !k.M.Equals(m) || k.Clip != clip) { var p = Make(m, clip, k.Pic); k.Info = o; k.M = m; k.Clip = clip; k.Pic = p; }
        if (k.Pic == null) return null; return new ObjPicture { X = k.Pic.X + ix, Y = k.Pic.Y + iy, W = k.Pic.W, H = k.Pic.H, Px = k.Pic.Px, Z = k.Pic.Z, Slope = k.Pic.Slope };
    }

    // ---------------------------------------------------------------- what is under the pointer

    /// <summary>The object seen at a point: the nearest one there. Something drawn on a layer above hides it. tol: also just beside the edge (document pixels).</summary>
    public static Layer Pick(Doc d, SKPoint p, float tol = 0)
    {
        for (int i = d.Layers.Count - 1; i >= 0; i--)
        {
            var L = d.Layers[i];
            if (L.Obj3D == null) { if (L.Visible && !L.EditHidden && L.Opacity > 0.02f && Alpha(L, p) >= 128) return null; continue; }
            Layer best = null; float bz = float.MinValue;
            for (; i >= 0 && d.Layers[i].Obj3D != null; i--) if (Shown(d.Layers[i]) && Hit(d.Layers[i], p) is (float z, _) && z > bz) { bz = z; best = d.Layers[i]; }
            i++; if (best != null) return best;
        }
        if (tol > 0) for (int k = 0; k < 8; k++) { float a = k * MathF.PI / 4; if (Pick(d, new SKPoint(p.X + MathF.Cos(a) * tol, p.Y + MathF.Sin(a) * tol)) is Layer q) return q; }
        return null;
    }

    /// <summary>Where a point of the document meets the object's surface: its depth, and the place on the object.</summary>
    public static (float z, Obj3DRender.Hit3D at)? Hit(Layer L, SKPoint p)
    {
        var o = L.Obj3D; if (o == null || !L.Xf.TryInvert(out var inv)) return null; var q = inv.MapPoint(p); if (q.X < 0 || q.Y < 0 || q.X > o.Size || q.Y > o.Size) return null;
        if (Obj3DRender.Pick(o, q.X, q.Y) is not Obj3DRender.Hit3D h) return null; return (Depth(L) + M3.Euler(o.Yaw, o.Pitch, o.Roll).Apply(h.P).Z * Radius(L), h);
    }

    static int Alpha(Layer L, SKPoint p)
    {
        if (!L.Xf.TryInvert(out var inv)) return 0; var q = inv.MapPoint(p); int x = (int)MathF.Floor(q.X), y = (int)MathF.Floor(q.Y);
        return x < 0 || y < 0 || x >= L.Bmp.Width || y >= L.Bmp.Height ? 0 : (int)(Pix.AlphaAt(L.Bmp, x, y) * L.Opacity);
    }

    /// <summary>What a frame goes around: the drawn object, in its own square.</summary>
    public static SKRect Box(Layer L)
    {
        var o = L.Obj3D; var e = Obj3DRender.Extent(o.Kind, o.St, M3.Euler(o.Yaw, o.Pitch, o.Roll)); return new SKRect(e.Left * o.Size, e.Top * o.Size, e.Right * o.Size, e.Bottom * o.Size);
    }

    // ---------------------------------------------------------------- depth and order

    /// <summary>Free in front of the canvas, so near that it can still be turned any way without reaching into it.</summary>
    public static float Touch(Layer L) => Radius(L);

    /// <summary>Depth for an object that has none yet: on the canvas, or in front of the objects it was drawn over.</summary>
    public static float InFront(Doc d, Layer L)
    {
        float z = Touch(L), touch = z, r = Radius(L); var c = Center(L); int me = d.Layers.IndexOf(L);
        for (int i = 0; i < d.Layers.Count; i++)
        {
            var q = d.Layers[i]; if (q == L || !Shown(q) || (me >= 0 && i > me)) continue; float rq = Radius(q); if (SKPoint.Distance(Center(q), c) < (rq + r) * 0.8f) z = MathF.Max(z, Depth(q) + rq * 0.9f + touch);
        }
        return z;
    }
    public static SKPoint Center(Layer L) => L.Xf.MapPoint(L.Obj3D.Size / 2f, L.Obj3D.Size / 2f);

    /// <summary>Where new things go in the layer list: pictures and drawing layers below the objects that are there, objects to the topmost objects.</summary>
    public static int IndexForFlat(Doc d) { int i = d.ActiveIndex; if (d.Active?.Obj3D == null) return i + 1; while (i > 0 && d.Layers[i - 1].Obj3D != null) i--; return i; }
    public static int IndexForObject(Doc d) => d.Layers.Count;

    // ---------------------------------------------------------------- opening a project

    /// <summary>Makes the objects of a project of any age real again: where the stored picture had another size than the object says, the object is
    /// found from the picture; every object gets a depth. A picture that was painted over or cut in an old version (it no longer looks like its object) stays a picture;
    /// live: written by a version whose objects are always objects.</summary>
    public static void AfterLoad(Doc d, bool live = false)
    {
        foreach (var L in d.Layers)
        {
            if (L.Obj3D == null) continue; var o = L.Obj3D; if (live) { if (L.Bmp.Width != o.Size || L.Bmp.Height != o.Size) Refresh(L); continue; }
            if (L.Bmp.Width != o.Size || L.Bmp.Height != o.Size)
            {
                var cbi = L.ContentBounds(); var e = Obj3DRender.Extent(o); if (cbi.IsEmpty || e.Width < 1e-3f || e.Height < 1e-3f) { L.Obj3D = null; continue; }
                // half-transparent edge pixels grow the picture by about half a pixel on each side
                var cb = SKRect.Inflate(Pix.F(cbi), -0.5f, -0.5f); float fw = cb.Width / e.Width, fh = cb.Height / e.Height; int n = (int)Math.Clamp(MathF.Round(MathF.Max(fw, fh)), 16, 1600);
                L.Xf = DocOps.Mul(L.Xf, DocOps.Mul(DocOps.T(cb.Left - e.Left * fw, cb.Top - e.Top * fh), SKMatrix.CreateScale(fw / n, fh / n))); L.Obj3D = o with { Size = n }; Refresh(L);
            }
            else if (!L.ContentBounds().IsEmpty && Damaged(L)) L.Obj3D = null;
        }
        foreach (var L in d.Layers) if (L.Obj3D != null && float.IsNaN(L.Obj3D.Z)) L.Obj3D = L.Obj3D with { Z = InFront(d, L) };
    }

    /// <summary>Is part of the object missing in the stored picture, or something drawn beside it?</summary>
    static bool Damaged(Layer L)
    {
        using var now = Obj3DRender.Render(L.Obj3D); int w = now.Width, h = now.Height, step = Math.Max(1, w / 128), off = 0, all = 0;
        for (int y = step / 2; y < h; y += step) for (int x = step / 2; x < w; x += step) { int a = Pix.AlphaAt(now, x, y), b = Pix.AlphaAt(L.Bmp, x, y); if (a > 200) all++; if ((a > 200 && b < 40) || (a < 10 && b > 200)) off++; }
        return off > Math.Max(6, all * 0.12f); // (objects made before 0.0.3 were seen from farther away: their outline is a little different)
    }

    /// <summary>The small picture kept with an object (layer list, older versions).</summary>
    public static void Refresh(Layer L) { L.Bmp = Obj3DRender.Render(L.Obj3D); L.TouchAll(); }
}
