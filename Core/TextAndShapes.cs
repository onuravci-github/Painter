using SkiaSharp;

namespace Painter;

/// <summary>Editable data of a text layer (immutable; every change is a new copy).</summary>
public sealed record TextInfo(string Text, string Font, float Size, SKColor Color, bool Bold, bool Italic, int Align);

public static class TextRender
{
#if MAC
    public static readonly string[] Fonts = { "Helvetica Neue", "Georgia", "Arial Black", "Menlo", "Comic Sans MS", "Bradley Hand", "Times New Roman", "Impact" };
#else
    public static readonly string[] Fonts = { "Segoe UI", "Georgia", "Arial Black", "Consolas", "Comic Sans MS", "Segoe Script", "Times New Roman", "Impact" };
#endif

    // fonts only one system has, and their counterpart on the other: a text made on a Mac can be edited on Windows and the other way round.
    // The project keeps the original name.
    static readonly (string win, string mac)[] Twins = { ("Segoe UI", "Helvetica Neue"), ("Consolas", "Menlo"), ("Segoe Script", "Bradley Hand") };
    /// <summary>The font to draw with on this computer.</summary>
    public static string Local(string font)
    {
        foreach (var (win, mac) in Twins)
#if MAC
            if (font == win) return mac;
#else
            if (font == mac) return win;
#endif
        return font;
    }

    public static SKTypeface Face(TextInfo t) => SKTypeface.FromFamilyName(Local(t.Font),
        t.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
        t.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright) ?? SKTypeface.Default;

    public static float Pad(TextInfo t) => MathF.Round(t.Size * 0.2f + 4);

    public static SKBitmap Render(TextInfo t)
    {
        using var face = Face(t);
        using var p = new SKPaint { IsAntialias = true, SubpixelText = true, TextSize = t.Size, Typeface = face, Color = t.Color };
        var lines = (t.Text ?? "").Replace("\r", "").Split('\n');
        var fm = p.FontMetrics;
        float lineH = p.FontSpacing;
        float maxW = Math.Max(1, lines.Max(l => p.MeasureText(l)));
        float pad = Pad(t);
        int w = (int)MathF.Ceiling(maxW + 2 * pad), h = (int)MathF.Ceiling(lineH * lines.Length + 2 * pad);
        var bmp = Pix.New(w, h);
        using var c = new SKCanvas(bmp);
        for (int i = 0; i < lines.Length; i++)
        {
            float lw = p.MeasureText(lines[i]);
            float x = t.Align == 1 ? pad + (maxW - lw) / 2 : t.Align == 2 ? pad + maxW - lw : pad;
            c.DrawText(lines[i], x, pad - fm.Ascent + i * lineH, p);
        }
        return bmp;
    }
}

public enum ShapeKind { Rectangle, Ellipse, Triangle, Star, Line, Arrow }

public static class Shapes
{
    public static SKPath Outline(ShapeKind k, SKPoint a, SKPoint b)
    {
        var r = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        var p = new SKPath();
        switch (k)
        {
            case ShapeKind.Rectangle: p.AddRect(r); break;
            case ShapeKind.Ellipse: p = DocOps.Ellipse(r); break;
            case ShapeKind.Triangle: p.MoveTo(r.MidX, r.Top); p.LineTo(r.Right, r.Bottom); p.LineTo(r.Left, r.Bottom); p.Close(); break;
            case ShapeKind.Star:
                for (int i = 0; i < 10; i++)
                {
                    double ang = -Math.PI / 2 + i * Math.PI / 5;
                    float rr = i % 2 == 0 ? 1f : 0.42f;
                    var q = new SKPoint(r.MidX + (float)Math.Cos(ang) * rr * r.Width / 2, r.MidY + (float)Math.Sin(ang) * rr * r.Height / 2 + r.Height * 0.06f);
                    if (i == 0) p.MoveTo(q); else p.LineTo(q);
                }
                p.Close();
                break;
            default: p.MoveTo(a); p.LineTo(b); break;
        }
        return p;
    }

    /// <summary>Arrow head (filled triangle).</summary>
    public static SKPath ArrowHead(SKPoint a, SKPoint b, float width, out SKPoint shaftEnd)
    {
        float len = Math.Max(14, width * 4.2f);
        var d = b - a; float L = MathF.Max(0.001f, d.Length);
        var u = new SKPoint(d.X / L, d.Y / L); var n = new SKPoint(-u.Y, u.X);
        len = Math.Min(len, L * 0.6f);
        float half = len * 0.55f;
        var baseC = b - new SKPoint(u.X * len, u.Y * len);
        shaftEnd = b - new SKPoint(u.X * len * 0.6f, u.Y * len * 0.6f);
        var p = new SKPath();
        p.MoveTo(b);
        p.LineTo(baseC + new SKPoint(n.X * half, n.Y * half));
        p.LineTo(baseC - new SKPoint(n.X * half, n.Y * half));
        p.Close();
        return p;
    }

    /// <summary>Draws the shape onto its own layer; outputs the layer's document position.</summary>
    public static SKBitmap Render(ShapeKind k, SKPoint a, SKPoint b, SKColor color, bool fill, float width, out SKPointI origin)
    {
        bool line = k is ShapeKind.Line or ShapeKind.Arrow;
        using var path = Outline(k, a, b);
        var bounds = path.Bounds;
        float pad = (line || !fill ? width : 0) + Math.Max(14, width * 4.5f) * (k == ShapeKind.Arrow ? 1 : 0) + 4;
        var r = Pix.Out(SKRect.Inflate(bounds, pad, pad));
        origin = new SKPointI(r.Left, r.Top);
        var bmp = Pix.New(r.Width, r.Height);
        using var c = new SKCanvas(bmp);
        c.Translate(-r.Left, -r.Top);
        using var p = new SKPaint { IsAntialias = true, Color = color, StrokeWidth = width, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        if (k == ShapeKind.Arrow)
        {
            using var head = ArrowHead(a, b, width, out var se);
            p.Style = SKPaintStyle.Stroke; c.DrawLine(a, se, p);
            p.Style = SKPaintStyle.StrokeAndFill; p.StrokeWidth = Math.Max(1, width * 0.5f); c.DrawPath(head, p);
        }
        else if (line) { p.Style = SKPaintStyle.Stroke; c.DrawPath(path, p); }
        else { p.Style = fill ? SKPaintStyle.Fill : SKPaintStyle.Stroke; c.DrawPath(path, p); }
        return bmp;
    }
}
