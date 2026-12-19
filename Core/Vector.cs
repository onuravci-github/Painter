using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Vector line/curve/2D shape drawing. All geometry is built in document coordinates,
/// then drawn into a small bitmap that covers only the shape (and the stroke width).
/// </summary>
public static partial class VecRender
{
    /// <summary>Order of the 2D shapes in the panel (same as the icon names).</summary>
    public static readonly string[] Shapes = { "ellipse", "rectangle", "rounded_rect", "triangle", "pentagon", "hexagon", "diamond", "arrow", "star", "heart", "speech_bubble", "lightning", "crescent", "check", "cross" };

    public static string Name(string kind) => kind switch
    {
        "line" => Loc.T("shape.line"), "curve" => Loc.T("shape.curve"), "ellipse" => Loc.T("shape.ellipse"), "rectangle" => Loc.T("shape.rectangle"), "rounded_rect" => Loc.T("shape.rounded_rect"), "triangle" => Loc.T("shape.triangle"),
        "pentagon" => Loc.T("shape.pentagon"), "hexagon" => Loc.T("shape.hexagon"), "diamond" => Loc.T("shape.diamond"), "arrow" => Loc.T("shape.arrow"), "star" => Loc.T("shape.star"), "heart" => Loc.T("shape.heart"),
        "speech_bubble" => Loc.T("shape.speech_bubble"), "lightning" => Loc.T("shape.lightning"), "crescent" => Loc.T("shape.crescent"), "check" => Loc.T("shape.check"), "cross" => Loc.T("shape.cross"), _ => kind
    };

    /// <summary>Is it a line or a curve (its points are edited one by one)?</summary>
    public static bool IsLine(string kind) => kind is "line" or "curve";

    /// <summary>The shape's box (Pts[0], Pts[1] are opposite corners; normalized).</summary>
    public static SKRect Box(VecInfo v) => Box(v.Pts[0], v.Pts[^1]);
    public static SKRect Box(SKPoint a, SKPoint b) => new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));

    /// <summary>Rotation of a shape around its box center (identity for lines/curves and unrotated shapes).</summary>
    public static SKMatrix RotMatrix(VecInfo v)
    {
        if (v.Rot == 0 || IsLine(v.Kind)) return SKMatrix.Identity;
        var b = Box(v);
        return SKMatrix.CreateRotationDegrees(v.Rot, b.MidX, b.MidY);
    }

    /// <summary>Check/cross: drawn with a thick, round-capped center line (filled: thick line; stroked: outer color + fill inside;
    /// stroke only: a single, thinner line — no hollow tube or seam).</summary>
    static bool IsTick(string k) => k is "check" or "cross";

    /// <summary>Drawn stroke width. For check/cross relative to the box: filled 21–22%, stroke only at least 12%.</summary>
    static float StrokeW(VecInfo v)
    {
        float w = MathF.Max(0.5f, v.Width);
        if (!IsTick(v.Kind)) return w;
        var r = Box(v); float m = MathF.Max(1, MathF.Min(r.Width, r.Height));
        return v.HasFill || !v.HasStroke ? m * (v.Kind == "check" ? 0.21f : 0.22f) : MathF.Max(w, m * 0.12f);
    }

    /// <summary>Drawing path (document coordinates). The center line for lines/curves, the outline for shapes.
    /// Stroked shapes are inset by half the stroke width, so the visible shape fits the handle box exactly.</summary>
    public static SKPath Geometry(VecInfo v)
    {
        if (v.Kind == "line")
        {
            var p = new SKPath();
            p.MoveTo(v.Pts[0]); p.LineTo(v.Pts[^1]);
            return p;
        }
        if (v.Kind == "curve") return Curve(v.Pts);
        var sp = IsTick(v.Kind) ? TickPath(v.Kind, v.Pts[0], v.Pts[^1], StrokeW(v))
            : ShapePath(v.Kind, v.Pts[0], v.Pts[^1], v.HasStroke ? MathF.Max(0.5f, v.Width) / 2 : 0);
        if (v.Rot != 0) sp.Transform(RotMatrix(v));
        return sp;
    }

    static bool Stroked(VecInfo v) => IsLine(v.Kind) || IsTick(v.Kind) || v.HasStroke;

    static SKRectI BoundsOf(VecInfo v, SKPath g)
    {
        var b = g.TightBounds;
        if (b.IsEmpty && b.Width == 0 && b.Height == 0) b = new SKRect(v.Pts[0].X, v.Pts[0].Y, v.Pts[0].X, v.Pts[0].Y);
        float pad = (Stroked(v) ? MathF.Max(1, StrokeW(v)) / 2f : 0) + 3;
        b.Inflate(pad, pad);
        // floating-point noise (e.g. 573.00001) must not change the size while moving
        return new SKRectI((int)MathF.Floor(b.Left + 0.01f), (int)MathF.Floor(b.Top + 0.01f), (int)MathF.Ceiling(b.Right - 0.01f), (int)MathF.Ceiling(b.Bottom - 0.01f));
    }

    // Records are immutable: bounds are computed once per object (no geometry building while hovering the mouse).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VecInfo, StrongBox<SKRectI>> boundsCache = new();

    /// <summary>Document rectangle of the bitmap Render would produce (without drawing; cached).</summary>
    public static SKRectI Bounds(VecInfo v)
    {
        if (boundsCache.TryGetValue(v, out var box)) return box.Value;
        SKRectI r;
        using (var g = Geometry(v)) r = BoundsOf(v, g);
        boundsCache.AddOrUpdate(v, new StrongBox<SKRectI>(r));
        return r;
    }

    /// <summary>Draws the vector onto its own layer; origin = the bitmap's document position (top-left).</summary>
    public static SKBitmap Render(VecInfo v, out SKPointI origin)
    {
        using var g = Geometry(v);
        var r = BoundsOf(v, g);
        origin = new SKPointI(r.Left, r.Top);
        var bmp = Pix.New(Math.Max(1, r.Width), Math.Max(1, r.Height));
        using var c = new SKCanvas(bmp);
        c.Translate(-r.Left, -r.Top);
        Draw(c, v, g);
        return bmp;
    }

    static void Draw(SKCanvas c, VecInfo v, SKPath g)
    {
        float w = StrokeW(v);
        using var sp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        if (IsLine(v.Kind)) { sp.Color = v.Stroke; c.DrawPath(g, sp); return; }
        if (IsTick(v.Kind))
        {
            sp.Color = v.HasStroke || !v.HasFill ? v.Stroke : v.Fill;
            c.DrawPath(g, sp);
            float inner = w - 2 * MathF.Max(0.5f, v.Width);
            if (v.HasFill && v.HasStroke && inner > 0.5f) { sp.Color = v.Fill; sp.StrokeWidth = inner; c.DrawPath(g, sp); }
            return;
        }
        bool fill = v.HasFill || !v.HasStroke;
        if (fill) using (var fp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = v.HasFill ? v.Fill : v.Stroke }) c.DrawPath(g, fp);
        if (v.HasStroke) { sp.Color = v.Stroke; c.DrawPath(g, sp); }
    }

    // ===================== curve =====================

    /// <summary>Smooth curve through all points (centripetal Catmull-Rom → cubic Bézier).</summary>
    static SKPath Curve(SKPoint[] P)
    {
        var path = new SKPath();
        int n = P.Length;
        path.MoveTo(P[0]);
        if (n == 1) return path;
        if (n == 2) { path.LineTo(P[1]); return path; }
        // phantom points at the ends: quadratic extrapolation, so the curvature continues naturally to the ends
        SKPoint first = new(3 * P[0].X - 3 * P[1].X + P[2].X, 3 * P[0].Y - 3 * P[1].Y + P[2].Y);
        SKPoint last = new(3 * P[n - 1].X - 3 * P[n - 2].X + P[n - 3].X, 3 * P[n - 1].Y - 3 * P[n - 2].Y + P[n - 3].Y);
        for (int i = 0; i < n - 1; i++)
        {
            var p0 = i == 0 ? first : P[i - 1];
            var p1 = P[i];
            var p2 = P[i + 1];
            var p3 = i + 2 < n ? P[i + 2] : last;
            float d1 = MathF.Sqrt(SKPoint.Distance(p0, p1)), d2 = MathF.Sqrt(SKPoint.Distance(p1, p2)), d3 = MathF.Sqrt(SKPoint.Distance(p2, p3));
            if (d2 < 1e-3f) { path.LineTo(p2); continue; }
            SKPoint b1 = d1 < 1e-3f ? p1 : Comb(p2, d1 * d1, p0, -d2 * d2, p1, 2 * d1 * d1 + 3 * d1 * d2 + d2 * d2, 3 * d1 * (d1 + d2));
            SKPoint b2 = d3 < 1e-3f ? p2 : Comb(p1, d3 * d3, p3, -d2 * d2, p2, 2 * d3 * d3 + 3 * d3 * d2 + d2 * d2, 3 * d3 * (d3 + d2));
            path.CubicTo(b1, b2, p2);
        }
        return path;
    }

    static SKPoint Comb(SKPoint a, float ka, SKPoint b, float kb, SKPoint c, float kc, float div) =>
        new((a.X * ka + b.X * kb + c.X * kc) / div, (a.Y * ka + b.Y * kb + c.Y * kc) / div);

    // ===================== shapes =====================

    /// <summary>Shape path; mirrored horizontally if a→b was dragged right to left (the arrow points left).
    /// The speech bubble is mirrored vertically if dragged bottom to top (tail on top). inset: the box shrinks by this much on every side.</summary>
    static SKPath ShapePath(string k, SKPoint a, SKPoint b, float inset = 0)
    {
        var r = Box(a, b);
        if (inset > 0) r = SKRect.Inflate(r, -MathF.Min(inset, MathF.Max(0, (r.Width - 1) / 2)), -MathF.Min(inset, MathF.Max(0, (r.Height - 1) / 2)));
        if (r.Width < 1) r.Right = r.Left + 1;
        if (r.Height < 1) r.Bottom = r.Top + 1;
        float m = MathF.Min(r.Width, r.Height);
        float rr = m * 0.045f;       // slight rounding of polygon corners
        SKPath p;
        switch (k)
        {
            case "ellipse": p = new SKPath(); p.AddOval(r); break;
            case "rectangle": p = new SKPath(); p.AddRect(r); break;
            case "rounded_rect": p = new SKPath(); p.AddRoundRect(r, m * 0.18f, m * 0.18f); break;
            case "triangle": p = FitPath(Poly(Fit(new SKPoint[] { new(0.5f, 0), new(1, 1), new(0, 1) }, r), rr * 1.2f), r); break;
            case "pentagon": p = FitPath(Poly(Fit(Regular(5, 0), r), rr), r); break;
            case "hexagon": p = FitPath(Poly(Fit(Regular(6, 30), r), rr), r); break;
            case "diamond": p = FitPath(Poly(Fit(new SKPoint[] { new(0.5f, 0), new(1, 0.5f), new(0.5f, 1), new(0, 0.5f) }, r), rr), r); break;
            case "star": p = FitPath(Poly(Fit(Regular(5, 0, 0.42f), r), rr * 0.9f, rr * 0.5f), r); break;
            case "arrow": p = FitPath(Arrow(r), r); break;
            case "heart": p = FitPath(Heart(), r); break;
            case "speech_bubble": p = Bubble(r); break;
            case "lightning":
                p = FitPath(Poly(Fit(new SKPoint[] { new(0.42f, 0), new(0.86f, 0), new(0.62f, 0.37f), new(0.94f, 0.37f), new(0.30f, 1), new(0.45f, 0.57f), new(0.08f, 0.57f) }, r), rr * 0.8f), r);
                break;
            case "crescent": p = FitPath(Crescent(), r); break;
            default: p = new SKPath(); p.AddRect(r); break;
        }
        if (a.X > b.X) p.Transform(SKMatrix.CreateScale(-1, 1, r.MidX, 0));
        if (k == "speech_bubble" && a.Y > b.Y) p.Transform(SKMatrix.CreateScale(1, -1, 0, r.MidY));
        return p;
    }

    static readonly SKPoint[] TickPts = { new(0, 0.56f), new(0.36f, 0.92f), new(1, 0.1f) };
    static readonly SKPoint[] CrossA = { new(0, 0), new(1, 1) }, CrossB = { new(1, 0), new(0, 1) };

    /// <summary>Center line of the check/cross: fits the box exactly when drawn with width t.</summary>
    static SKPath TickPath(string k, SKPoint a, SKPoint b, float t)
    {
        var r = Box(a, b);
        var p = k == "check" ? Center(TickPts, r, t) : Center(CrossA, r, t, CrossB);
        if (a.X > b.X) p.Transform(SKMatrix.CreateScale(-1, 1, r.MidX, 0));
        return p;
    }

    /// <summary>Corners of a regular polygon (or a star if inner &gt; 0); apex on top.</summary>
    static SKPoint[] Regular(int n, float startDeg, float inner = 0)
    {
        int cnt = inner > 0 ? n * 2 : n;
        var pts = new SKPoint[cnt];
        for (int i = 0; i < cnt; i++)
        {
            double ang = (startDeg - 90 + 360.0 * i / cnt) * Math.PI / 180;
            float rad = inner > 0 && i % 2 == 1 ? inner : 1;
            pts[i] = new SKPoint((float)Math.Cos(ang) * rad, (float)Math.Sin(ang) * rad);
        }
        return pts;
    }

    /// <summary>Fits the points' bounding box to the target rectangle.</summary>
    static SKPoint[] Fit(SKPoint[] pts, SKRect r)
    {
        float x0 = pts.Min(q => q.X), x1 = pts.Max(q => q.X), y0 = pts.Min(q => q.Y), y1 = pts.Max(q => q.Y);
        return pts.Select(q => new SKPoint(r.Left + (q.X - x0) / (x1 - x0) * r.Width, r.Top + (q.Y - y0) / (y1 - y0) * r.Height)).ToArray();
    }

    static SKPath FitPath(SKPath p, SKRect r)
    {
        var tb = p.TightBounds;
        p.Transform(SKMatrix.Concat(SKMatrix.CreateTranslation(r.Left, r.Top),
            SKMatrix.Concat(SKMatrix.CreateScale(r.Width / tb.Width, r.Height / tb.Height), SKMatrix.CreateTranslation(-tb.Left, -tb.Top))));
        return p;
    }

    /// <summary>Closed polygon with rounded corners. If radiusAlt is given it applies to the odd-indexed corners (the star's inner corners).</summary>
    static SKPath Poly(SKPoint[] v, float radius, float radiusAlt = -1)
    {
        int n = v.Length;
        var p = new SKPath();
        for (int i = 0; i < n; i++)
        {
            var prev = v[(i + n - 1) % n]; var cur = v[i]; var next = v[(i + 1) % n];
            float rad = radiusAlt >= 0 && i % 2 == 1 ? radiusAlt : radius;
            var e1 = prev - cur; var e2 = next - cur;
            float l1 = e1.Length, l2 = e2.Length;
            if (l1 < 1e-3f || l2 < 1e-3f) { if (i == 0) p.MoveTo(cur); else p.LineTo(cur); continue; }
            double cos = (e1.X * e2.X + e1.Y * e2.Y) / (l1 * l2);
            double theta = Math.Acos(Math.Clamp(cos, -1, 1));                 // interior angle
            float tan = (float)Math.Tan(theta / 2);
            float maxR = MathF.Min(l1, l2) * 0.45f * tan;                     // the tangent point must not pass the middle of the edge
            rad = MathF.Min(rad, maxR);
            if (rad < 0.05f)
            {
                if (i == 0) p.MoveTo(cur); else p.LineTo(cur);
                continue;
            }
            float t = rad / tan;                                              // distance from the corner to the tangent point
            var a = cur + new SKPoint(e1.X / l1 * t, e1.Y / l1 * t);
            if (i == 0) p.MoveTo(a); else p.LineTo(a);
            p.ArcTo(cur, next, rad);
        }
        p.Close();
        return p;
    }

    /// <summary>Thick arrow pointing right. The head size depends on the height; long arrows grow in the shaft.</summary>
    static SKPath Arrow(SKRect r)
    {
        float w = r.Width, h = r.Height;
        float head = MathF.Min(w * 0.55f, h * 0.78f);
        float sh = h * 0.24f;                                                   // half the shaft thickness
        float cy = r.MidY, hx = r.Right - head;
        var pts = new SKPoint[]
        {
            new(r.Left, cy - sh), new(hx, cy - sh), new(hx, r.Top), new(r.Right, cy),
            new(hx, r.Bottom), new(hx, cy + sh), new(r.Left, cy + sh)
        };
        return Poly(pts, MathF.Min(w, h) * 0.04f);
    }

    static SKPath Heart()
    {
        var p = new SKPath();
        p.MoveTo(0.5f, 0.24f);
        p.CubicTo(0.42f, 0.07f, 0.27f, 0.0f, 0.15f, 0.04f);
        p.CubicTo(0.02f, 0.09f, -0.03f, 0.27f, 0.03f, 0.43f);
        p.CubicTo(0.10f, 0.64f, 0.38f, 0.82f, 0.5f, 1.0f);
        p.CubicTo(0.62f, 0.82f, 0.90f, 0.64f, 0.97f, 0.43f);
        p.CubicTo(1.03f, 0.27f, 0.98f, 0.09f, 0.85f, 0.04f);
        p.CubicTo(0.73f, 0.0f, 0.58f, 0.07f, 0.5f, 0.24f);
        p.Close();
        return p;
    }

    static SKPath Crescent()
    {
        using var outer = new SKPath(); outer.AddCircle(0.5f, 0.5f, 0.5f);
        using var inner = new SKPath(); inner.AddCircle(0.76f, 0.36f, 0.43f);
        return outer.Op(inner, SKPathOp.Difference) ?? new SKPath(outer);
    }

    /// <summary>Rounded speech bubble; tail at the bottom left.</summary>
    static SKPath Bubble(SKRect r)
    {
        float w = r.Width, h = r.Height;
        float bodyB = r.Top + h * 0.77f;
        var body = new SKRect(r.Left, r.Top, r.Right, bodyB);
        float rad = MathF.Min(w, body.Height) * 0.24f;
        using var bp = new SKPath(); bp.AddRoundRect(body, rad, rad);
        float tw = MathF.Min(w * 0.24f, h * 0.40f);                           // width of the tail's base
        float x0 = r.Left + MathF.Max(rad * 0.85f, w * 0.15f), x1 = x0 + tw;
        float th = r.Bottom - bodyB;
        var tip = new SKPoint(x0 - tw * 0.06f, r.Bottom);
        float overlap = MathF.Min(rad * 0.6f, body.Height * 0.3f);
        using var tail = new SKPath();
        tail.MoveTo(x0, bodyB - overlap);
        tail.LineTo(x0, bodyB);
        tail.LineTo(tip);
        tail.QuadTo(x0 + tw * 0.40f, bodyB + th * 0.50f, x1, bodyB);
        tail.LineTo(x1, bodyB - overlap);
        tail.Close();
        return bp.Op(tail, SKPathOp.Union) ?? new SKPath(bp);
    }

    /// <summary>Places the line(s) from the unit square so they fit in r when drawn with width t.</summary>
    static SKPath Center(SKPoint[] line, SKRect r, float t, SKPoint[] line2 = null)
    {
        var inner = SKRect.Inflate(r, -t / 2, -t / 2);
        if (inner.Width < 0.5f) inner = new SKRect(r.MidX - 0.25f, inner.Top, r.MidX + 0.25f, inner.Bottom);
        if (inner.Height < 0.5f) inner = new SKRect(inner.Left, r.MidY - 0.25f, inner.Right, r.MidY + 0.25f);
        SKPoint M(SKPoint q) => new(inner.Left + q.X * inner.Width, inner.Top + q.Y * inner.Height);
        var center = new SKPath();
        center.MoveTo(M(line[0]));
        for (int i = 1; i < line.Length; i++) center.LineTo(M(line[i]));
        if (line2 != null) { center.MoveTo(M(line2[0])); for (int i = 1; i < line2.Length; i++) center.LineTo(M(line2[i])); }
        return center;
    }

    // ===================== color =====================

    /// <summary>
    /// A 35% darker shade for the stroke color. Lightness is lowered in OKLCH (perceptual), chroma is kept; yellows shift slightly
    /// toward orange. Multiplying RGB would turn yellow into olive/mud, and HSL would turn blue into neon.
    /// </summary>
    public static SKColor Darker(SKColor c)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static byte Gam(double x) { x = Math.Clamp(x, 0, 1); x = x <= 0.0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055; return (byte)Math.Round(x * 255); }
        double r = Lin(c.Red), g = Lin(c.Green), b = Lin(c.Blue);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        double L = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        double A = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        double B = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        double C = Math.Sqrt(A * A + B * B), h = Math.Atan2(B, A) * 180 / Math.PI;
        if (C > 0.04 && h > 70 && h < 120) h -= 14 * (1 - Math.Abs(h - 95) / 25);   // yellow → amber
        L *= 0.74;
        double R = 0, G = 0, Bl = 0;
        for (int i = 0; i < 40; i++)                                                   // reduce chroma if it falls outside the color space
        {
            double a2 = C * Math.Cos(h * Math.PI / 180), b2 = C * Math.Sin(h * Math.PI / 180);
            double l2 = L + 0.3963377774 * a2 + 0.2158037573 * b2, m2 = L - 0.1055613458 * a2 - 0.0638541728 * b2, s2 = L - 0.0894841775 * a2 - 1.2914855480 * b2;
            l2 = l2 * l2 * l2; m2 = m2 * m2 * m2; s2 = s2 * s2 * s2;
            R = 4.0767416621 * l2 - 3.3077115913 * m2 + 0.2309699292 * s2;
            G = -1.2684380046 * l2 + 2.6097574011 * m2 - 0.3413193965 * s2;
            Bl = -0.0041960863 * l2 - 0.7034186147 * m2 + 1.7076147010 * s2;
            if (Math.Min(R, Math.Min(G, Bl)) >= -1e-4 && Math.Max(R, Math.Max(G, Bl)) <= 1 + 1e-4) break;
            C *= 0.95;
        }
        return new SKColor(Gam(R), Gam(G), Gam(Bl), c.Alpha);
    }

    // ===================== preview =====================

    static readonly SKColor[] PreviewColors =
    {
        SKColor.Parse("#3B7BFF"), SKColor.Parse("#FF3D6E"), SKColor.Parse("#22C77A"), SKColor.Parse("#FFB31F"), SKColor.Parse("#9B5CFF"),
        SKColor.Parse("#13B5D6"), SKColor.Parse("#FF7A2F"), SKColor.Parse("#3B7BFF"), SKColor.Parse("#FFC21F"), SKColor.Parse("#FF3D6E"),
        SKColor.Parse("#5B8CFF"), SKColor.Parse("#FFB31F"), SKColor.Parse("#7C6BFF"), SKColor.Parse("#22C77A"), SKColor.Parse("#F0384F")
    };

    static void Blit(SKCanvas c, VecInfo v)
    {
        using var b = Render(v, out var o);
        c.DrawBitmap(b, o.X, o.Y);
    }

}
