using System.Numerics;
using SkiaSharp;
using Vec = System.Numerics.Vector;

namespace Painter;

/// <summary>The airbrush: a soft tip (bell curve) moved along a line. Instead of stamping dabs, the amount of paint each pixel receives
/// from the whole piece of line is computed exactly, so there is no spacing to see at any size or speed.</summary>
public sealed unsafe partial class Stroke
{
    const float AirPeak = 3.2f; // paint in the middle of one pass (covers 1 - e^-3.2 = 96%)
    float Sigma => Math.Max(0.45f, hw / 2.7f);

    /// <summary>The error function (area under the bell curve), vectorized (Abramowitz-Stegun 7.1.25, error below 0.00003).</summary>
    static Vector<float> Erf(Vector<float> x)
    {
        var ax = Vec.Abs(x);
        var t = Vector<float>.One / (Vector<float>.One + ax * 0.47047f);
        var v = Vector<float>.One - t * (new Vector<float>(0.3480242f) + t * (new Vector<float>(-0.0958798f) + t * 0.7478556f)) * Vec.Exp(-ax * ax);
        return Vec.ConditionalSelect(Vec.LessThan(x, Vector<float>.Zero), -v, v);
    }

    /// <summary>A dot at c: amount in the middle.</summary>
    void AirDot(SKPoint c, float amount) => Air(c, c, amount);
    void AirLine(SKPoint a, SKPoint b) => Air(a, b, AirPeak);

    void Air(SKPoint a, SKPoint b, float amount)
    {
        float sg = Sigma, reach = sg * 4 + 1;
        var r = Box(a, b, reach);
        if (r.IsEmpty) return;
        float dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, len = MathF.Sqrt(l2);
        bool dot = len < 1e-3f;
        float mx = dot ? 1 : dx / len, my = dot ? 0 : dy / len, inv = dot ? 0 : 1 / l2;
        float k = 1 / (sg * MathF.Sqrt(2)); // distances in units of the bell curve
        int vn = Vector<float>.Count;
        Span<float> idx = stackalloc float[vn]; for (int j = 0; j < vn; j++) idx[j] = j;
        var step = new Vector<float>(idx);
        // the tiles that take part (made one after the other: they share the selection canvas)
        var list = new List<Tile>();
        for (int ty = r.Top >> TSh; ty <= (r.Bottom - 1) >> TSh; ty++)
            for (int tx = r.Left >> TSh; tx <= (r.Right - 1) >> TSh; tx++)
                if (!Cull(tx, ty, a, dx, dy, inv, reach)) { var T = GetTile(tx, ty); MarkAll(T); list.Add(T); }
        void One(Tile T)
        {
            for (int y = 0; y < TS; y++)
            {
                float qy = T.Y0 + y + 0.5f - a.Y; float* row = T.Dens + (y << TSh);
                for (int x = 0; x < TS; x += vn)
                {
                    var qx = step + new Vector<float>(T.X0 + x + 0.5f - a.X);
                    var along = (qx * mx + new Vector<float>(qy * my)) * k;
                    var across = (qx * -my + new Vector<float>(qy * mx)) * k;
                    Vector<float> v;
                    if (dot) v = Vec.Exp(-(along * along + across * across)) * amount;
                    else v = Vec.Exp(-across * across) * (Erf(along) - Erf(along - new Vector<float>(len * k))) * (amount * 0.5f);
                    v = Vec.Max(v, Vector<float>.Zero);
                    (Vec.Load(row + x) + v).Store(row + x);
                }
            }
        }
        if (list.Count < 12) foreach (var T in list) One(T);
        else Parallel.ForEach(list, One);
    }
}
