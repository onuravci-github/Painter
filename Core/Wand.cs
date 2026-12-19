using SkiaSharp;

namespace Painter;

/// <summary>Magic wand: turns the contiguous area similar to the clicked color into a selection path.</summary>
public static unsafe class Wand
{
    public static SKPath Select(Doc d, SKPoint pt, float tolerance, bool sampleAll)
    {
        int sx = (int)MathF.Floor(pt.X), sy = (int)MathF.Floor(pt.Y);
        if (sx < 0 || sy < 0 || sx >= d.W || sy >= d.H) return null;
        using var src = sampleAll ? Render.Flatten(d) : Render.Flatten(d, null, d.Active);
        using var mask = DocOps.FloodMask(src, sx, sy, (int)(Math.Clamp(tolerance, 0, 1) * 255), out var bounds);
        if (bounds.IsEmpty) return null;
        return MaskToPath(mask, bounds, 128);
    }

    /// <summary>Turns the pixel edges of a binary mask into closed polygons (even-odd fill, holes are kept).</summary>
    public static SKPath MaskToPath(SKBitmap mask, SKRectI b, byte threshold, bool smooth = false)
    {
        int w = mask.Width, h = mask.Height, rs = mask.RowBytes;
        byte* mp = (byte*)mask.GetPixels();
        bool In(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && mp[y * (long)rs + x] >= threshold;

        // directed edges: start corner → end corner (the inside stays on the right)
        var sx = new List<int>(); var sy = new List<int>(); var ex = new List<int>(); var ey = new List<int>();
        var start = new Dictionary<long, int>();
        var nextSame = new List<int>();
        void Add(int x0, int y0, int x1, int y1)
        {
            int i = sx.Count;
            sx.Add(x0); sy.Add(y0); ex.Add(x1); ey.Add(y1);
            long k = ((long)x0 << 32) | (uint)y0;
            nextSame.Add(start.TryGetValue(k, out var prev) ? prev : -1);
            start[k] = i;
        }
        for (int y = Math.Max(0, b.Top); y < Math.Min(h, b.Bottom); y++)
            for (int x = Math.Max(0, b.Left); x < Math.Min(w, b.Right); x++)
            {
                if (!In(x, y)) continue;
                if (!In(x, y - 1)) Add(x, y, x + 1, y);
                if (!In(x + 1, y)) Add(x + 1, y, x + 1, y + 1);
                if (!In(x, y + 1)) Add(x + 1, y + 1, x, y + 1);
                if (!In(x - 1, y)) Add(x, y + 1, x, y);
            }
        int n = sx.Count;
        if (n == 0) return null;
        var used = new bool[n];
        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        var pts = new List<SKPoint>();
        for (int i0 = 0; i0 < n; i0++)
        {
            if (used[i0]) continue;
            pts.Clear();
            int i = i0;
            while (i >= 0 && !used[i])
            {
                used[i] = true;
                pts.Add(new SKPoint(sx[i], sy[i]));
                long k = ((long)ex[i] << 32) | (uint)ey[i];
                int j = start.TryGetValue(k, out var f) ? f : -1;
                while (j >= 0 && used[j]) j = nextSame[j];
                i = j;
            }
            if (pts.Count < 3) continue;
            // drop intermediate collinear points
            var s = new List<SKPoint>(pts.Count);
            for (int k = 0; k < pts.Count; k++)
            {
                var a = pts[(k - 1 + pts.Count) % pts.Count]; var c = pts[k]; var nx = pts[(k + 1) % pts.Count];
                if ((c.X - a.X) * (nx.Y - c.Y) - (c.Y - a.Y) * (nx.X - c.X) != 0) s.Add(c);
            }
            if (s.Count < 3) continue;
            if (smooth && s.Count >= 4)
            {
                // corner cutting (Chaikin): turns pixel steps into a smooth edge
                for (int pass = 0; pass < 2; pass++)
                {
                    var q = new List<SKPoint>(s.Count * 2);
                    for (int k = 0; k < s.Count; k++)
                    {
                        var a = s[k]; var c = s[(k + 1) % s.Count];
                        q.Add(new SKPoint(a.X * 0.75f + c.X * 0.25f, a.Y * 0.75f + c.Y * 0.25f));
                        q.Add(new SKPoint(a.X * 0.25f + c.X * 0.75f, a.Y * 0.25f + c.Y * 0.75f));
                    }
                    s = q;
                }
            }
            path.AddPoly(s.ToArray(), true);
        }
        return path;
    }
}
