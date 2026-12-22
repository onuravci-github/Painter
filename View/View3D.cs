using System.Diagnostics;
using SkiaSharp;

namespace Painter;

/// <summary>
/// 3D view that shows the layers as separate panes of glass in space. For each layer plane a
/// camera-to-screen perspective (homography) matrix is computed and drawn with Skia;
/// at t=0 the image is identical to the normal 2D canvas, so the transition flows seamlessly.
/// </summary>
public sealed class View3D
{
    readonly CanvasView V;
    public bool Visible, Animating;
    float t, target;
    readonly Stopwatch sw = new();
    public float Yaw = -34, Pitch = 24, ZoomMul = 1f;
    public float Gap = 1f;
    SKPoint downPt; float yaw0, pitch0; bool moved, down;
    int downClicks;
    public event Action Exited, Picked;

    readonly SKPaint lp = new();

    public View3D(CanvasView v) { V = v; }

    public bool On => Visible && target > 0.5f;

    public void Enter()
    {
        if (V.Doc == null) return;
        Visible = true; target = 1; Animating = true; sw.Restart();
        V.UpdateCursor(); V.Overlay?.InvalidateVisual();
        V.Queue();
    }

    public void Exit()
    {
        if (!Visible) return;
        target = 0; Animating = true; sw.Restart();
        V.Queue();
    }

    public void Tick()
    {
        float dt = (float)sw.Elapsed.TotalSeconds; sw.Restart();
        float step = dt / 0.42f;
        t = target > t ? Math.Min(target, t + step) : Math.Max(target, t - step);
        if (t == target)
        {
            Animating = false;
            if (t == 0) { Visible = false; V.UpdateCursor(); V.InvalidateAll(); V.Overlay?.InvalidateVisual(); Exited?.Invoke(); }
        }
    }

    static float Ease(float x) => x < 0.5f ? 4 * x * x * x : 1 - MathF.Pow(-2 * x + 2, 3) / 2;
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    struct Plane { public Layer L; public SKMatrix H; public float Depth; public SKPoint[] Q; }

    List<Plane> Planes(int pw, int ph)
    {
        var d = V.Doc;
        int n = d.Layers.Count;
        float e = Ease(t);
        float S = Math.Max(d.W, d.H);
        float yaw = Yaw * e * MathF.PI / 180, pitch = Pitch * e * MathF.PI / 180;
        float gap = S * 0.2f * Gap * e * (n > 6 ? 6f / n : 1f);
        float cx2 = V.Ox + d.W * V.Z / 2, cy2 = V.Oy + d.H * V.Z / 2;
        float fit = Math.Min(pw / (float)d.W, ph / (float)d.H) * 0.56f * ZoomMul;
        float cx = Lerp(cx2, pw / 2f + PanX, e), cy = Lerp(cy2, ph / 2f + PanY, e), zz = Lerp(V.Z, fit, e);
        float D = S * 2.6f, f = zz * D;
        float cyw = MathF.Cos(yaw), syw = MathF.Sin(yaw), cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);
        // R = Rx(pitch) * Ry(yaw)
        float r00 = cyw, r01 = 0, r02 = syw;
        float r10 = sp * syw, r11 = cp, r12 = -sp * cyw;
        float r20 = -cp * syw, r21 = sp, r22 = cp * cyw;
        var list = new List<Plane>(n);
        for (int i = 0; i < n; i++)
        {
            float z = -(i - (n - 1) / 2f) * gap;
            float hw = d.W / 2f, hh = d.H / 2f;
            float a0 = r00, a1 = r01, a2 = r02 * z - r00 * hw - r01 * hh;
            float b0 = r10, b1 = r11, b2 = r12 * z - r10 * hw - r11 * hh;
            float c0 = r20, c1 = r21, c2 = r22 * z - r20 * hw - r21 * hh + D;
            var H = new SKMatrix(
                (f * a0 + cx * c0) / c2, (f * a1 + cx * c1) / c2, (f * a2 + cx * c2) / c2,
                (f * b0 + cy * c0) / c2, (f * b1 + cy * c1) / c2, (f * b2 + cy * c2) / c2,
                c0 / c2, c1 / c2, 1);
            var q = new[] { H.MapPoint(0, 0), H.MapPoint(d.W, 0), H.MapPoint(d.W, d.H), H.MapPoint(0, d.H) };
            list.Add(new Plane { L = d.Layers[i], H = H, Depth = r22 * z + D, Q = q });
        }
        return list;
    }

    public void Render(SKCanvas c, int pw, int ph)
    {
        var d = V.Doc;
        float e = Ease(t);
        using (var bg = new SKPaint())
        {
            bg.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, ph),
                new[] { Mix(Theme.Current.Sk("Area"), Mix(Theme.Current.Sk("Area"), Theme.Current.Sk("Panel"), 0.45f), e), Theme.Current.Sk("Area") }, SKShaderTileMode.Clamp);
            c.DrawRect(0, 0, pw, ph, bg);
        }
        if (d == null) return;
        var planes = Planes(pw, ph).OrderByDescending(p => p.Depth).ToList();
        float dpi = (float)V.Dpi;
        foreach (var pl in planes)
        {
            using var quad = new SKPath();
            quad.MoveTo(pl.Q[0]); quad.LineTo(pl.Q[1]); quad.LineTo(pl.Q[2]); quad.LineTo(pl.Q[3]); quad.Close();
            // shadow
            using (var sh = new SKPaint { Color = new SKColor(15, 22, 40, (byte)(16 + 26 * e)), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (4 + 10 * e) * dpi), IsAntialias = true })
            {
                c.Save(); c.Translate(0, (2 + 8 * e) * dpi); c.DrawPath(quad, sh); c.Restore();
            }
            // glass
            using (var gl = new SKPaint { Color = new SKColor(255, 255, 255, (byte)(pl.L.IsBackground ? 255 : 255 - 205 * e)), IsAntialias = true })
                c.DrawPath(quad, gl);
            if (!pl.L.IsBackground && e > 0.01f)
            {
                using var ck = new SKPaint { Color = new SKColor(0xE8, 0xEC, 0xF4, (byte)(34 * e)), IsAntialias = true };
                c.DrawPath(quad, ck);
            }
            // content
            c.Save();
            c.ClipPath(quad, SKClipOperation.Intersect, true);
            int k = global::Painter.Render.PickLevel(pl.L, Math.Max(0.05f, V.Z), 1400);
            if (e < 0.01f) k = global::Painter.Render.PickLevel(pl.L, V.Z);
            var bmp = global::Painter.Render.Level(pl.L, k);
            var m = SKMatrix.Concat(pl.H, pl.L.Xf);
            if (k > 0) m = SKMatrix.Concat(m, SKMatrix.CreateScale(pl.L.Bmp.Width / (float)bmp.Width, pl.L.Bmp.Height / (float)bmp.Height));
            if (pl.L.Visible)
            {
                lp.Color = new SKColor(255, 255, 255, (byte)(pl.L.Opacity * 255));
                lp.FilterQuality = SKFilterQuality.Low;
                lp.IsAntialias = true;
                c.SetMatrix(m);
                c.DrawBitmap(bmp, 0, 0, lp);
            }
            c.Restore();
            // edge
            bool act = pl.L == d.Active;
            using (var ol = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round })
            {
                ol.StrokeWidth = (act ? 2.5f : 1f) * dpi;
                ol.Color = act ? Theme.Current.Sk("Accent").WithAlpha((byte)(255 * e)) : new SKColor(60, 70, 92, (byte)(90 * e));
                c.DrawPath(quad, ol);
            }
            // name label
            if (e > 0.55f)
            {
                float a = (e - 0.55f) / 0.45f;
                using var tp = new SKPaint { IsAntialias = true, TextSize = 12.5f * dpi, Typeface = SKTypeface.FromFamilyName(TextRender.Local("Segoe UI"), SKFontStyle.Bold), Color = act ? SKColors.White : new SKColor(30, 34, 42, (byte)(255 * a)) };
                string name = pl.L.Name + (pl.L.Visible ? "" : "  " + Loc.T("view.hidden_suffix"));
                float tw = tp.MeasureText(name);
                var at = pl.Q[0];
                var r = SKRect.Create(at.X, at.Y - 26 * dpi, tw + 18 * dpi, 21 * dpi);
                using var bp = new SKPaint { IsAntialias = true, Color = act ? Theme.Current.Sk("Accent").WithAlpha((byte)(255 * a)) : new SKColor(255, 255, 255, (byte)(235 * a)) };
                c.DrawRoundRect(r, 10.5f * dpi, 10.5f * dpi, bp);
                c.DrawText(name, r.Left + 9 * dpi, r.Top + 15 * dpi, tp);
            }
        }
    }

    static SKColor Mix(SKColor a, SKColor b, float t) =>
        new((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t));

    Layer Hit(SKPoint dev)
    {
        foreach (var pl in Planes(V.PixelWidth, V.PixelHeight).OrderBy(p => p.Depth))
        {
            if (!pl.H.TryInvert(out var inv)) continue;
            var q = inv.MapPoint(dev);
            if (q.X >= 0 && q.Y >= 0 && q.X <= V.Doc.W && q.Y <= V.Doc.H) return pl.L;
        }
        return null;
    }

    // ---- Blender style: middle button rotates, Shift+middle pans, left button moves a layer within its plane ----
    int mode; // 0 none, 1 rotate, 2 pan, 3 move layer (candidate), 4 layer being moved
    float pan0x, pan0y;
    Layer moving; SKMatrix xf0; DocState before;
    public float PanX, PanY;

    SKMatrix? PlaneOf(Layer L)
    {
        foreach (var pl in Planes(V.PixelWidth, V.PixelHeight)) if (pl.L == L) return pl.H;
        return null;
    }

    public void MouseDown(SKPoint dev, int clicks, System.Windows.Input.MouseButton btn, bool shift)
    {
        down = true; moved = false; downPt = dev; yaw0 = Yaw; pitch0 = Pitch; downClicks = clicks;
        pan0x = PanX; pan0y = PanY;
        if (btn == System.Windows.Input.MouseButton.Middle) { mode = shift ? 2 : 1; return; }
        if (btn != System.Windows.Input.MouseButton.Left) { mode = 0; return; }
        var L = On ? Hit(dev) : null;
        if (L != null && !L.IsBackground) { mode = 3; moving = L; xf0 = L.Xf; }
        else mode = shift ? 2 : 1;
    }

    public void MouseMove(SKPoint dev, bool pressed)
    {
        if (!down || !pressed || !On) return;
        float dx = (dev.X - downPt.X) / (float)V.Dpi, dy = (dev.Y - downPt.Y) / (float)V.Dpi;
        if (!moved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        if (!moved && mode == 3) { mode = 4; before = V.Doc.Capture(); DocOps.SetActive(V.Doc, moving); Picked?.Invoke(); }
        moved = true;
        switch (mode)
        {
            case 1:
                Yaw = Math.Clamp(yaw0 + dx * 0.4f, -89, 89);
                Pitch = Math.Clamp(pitch0 - dy * 0.4f, -85, 85);
                break;
            case 2:
                PanX = pan0x + (dev.X - downPt.X); PanY = pan0y + (dev.Y - downPt.Y);
                break;
            case 4:
                var H = PlaneOf(moving);
                if (H is SKMatrix h && h.TryInvert(out var inv))
                {
                    var a = inv.MapPoint(downPt); var b = inv.MapPoint(dev);
                    moving.Xf = DocOps.Mul(DocOps.T(b.X - a.X, b.Y - a.Y), xf0);
                }
                break;
        }
        V.InvalidateAll();
    }

    public void MouseUp(SKPoint dev, System.Windows.Input.MouseButton btn)
    {
        if (!down) return;
        down = false;
        if (mode == 4 && moved && before != null) { V.Doc.Undo.Push(new StateStep(Loc.T("view.move_3d"), before, V.Doc.Capture())); V.Doc.NotifyStructure(); }
        int m = mode; mode = 0; before = null;
        if (moved || btn != System.Windows.Input.MouseButton.Left || !On) return;
        var L = Hit(dev);
        if (L != null) { DocOps.SetActive(V.Doc, L); Picked?.Invoke(); }
        if (downClicks >= 2 && L != null) Exit();
    }

    public void Wheel(int delta)
    {
        ZoomMul = Math.Clamp(ZoomMul * MathF.Pow(1.0015f, delta), 0.3f, 4f);
        V.InvalidateAll();
    }
}
