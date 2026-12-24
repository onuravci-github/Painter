using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Painter;

public struct ToolInput
{
    public SKPoint Doc; public Point Dip;
    public bool Shift, Ctrl, Alt, Left;
    public int Clicks;
}

/// <summary>
/// The element that draws the canvas. Pixels are written directly into a WriteableBitmap with SkiaSharp;
/// only the changed region is recomposited. Tool graphics (handles, selection) live in the OverlayView on top.
/// </summary>
public sealed partial class CanvasView : DrawnElement
{
    public Doc Doc { get; private set; }
    /// <summary>Device pixels per document pixel; Ox/Oy are the offset in device pixels.</summary>
    public float Z = 1, Ox, Oy;
    public double Dpi = 1;
    public Tool Tool { get; private set; }
    public OverlayView Overlay;
    public MainWindow Win;
    public event Action ViewChanged;
    public bool SpaceDown;
    public readonly View3D V3;
    public SKPoint HoverDoc; public bool HoverIn;
    /// <summary>Space left for the floating layer list on the right when fitting (DIP).</summary>
    public double FitInsetRight = 250;
    /// <summary>Space left at the top for the selection bar at the top left (DIP).</summary>
    public double FitInsetTop = 44;

    WriteableBitmap wb; int pw, ph;
    bool full = true, queued, hooked, fitPending = true;
    SKRectI dirty;
    readonly SKPaint lp = new();
    SKShader checker; double checkerDpi;
    bool panning, toolDown; Point panStart; float panOx, panOy;
    MouseButton downButton = MouseButton.Left;
    public bool IsToolDown => toolDown;
    bool midRotate;
    /// <summary>When a drag with a tool starts / ends.</summary>
    public event Action ToolDownChanged;

    static readonly SKColor AreaBg = new(0xE7, 0xE8, 0xEC);

    public CanvasView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        V3 = new View3D(this);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    // ---------------- document ----------------

    public void SetDoc(Doc d)
    {
        if (Doc != null) { Doc.PixelsChanged -= OnPixels; Doc.StructureChanged -= OnStructure; Doc.SelectionChanged -= OnSel; }
        Doc = d;
        d.PixelsChanged += OnPixels; d.StructureChanged += OnStructure; d.SelectionChanged += OnSel;
        fitPending = true;
        InvalidateAll();
    }

    void OnPixels(SKRect r) { if (V3.Visible) V3.Pixels(r); else InvalidateDocRect(r); }
    void OnStructure() { V3.Structure(); InvalidateAll(); Overlay?.InvalidateVisual(); }
    void OnSel() => Overlay?.InvalidateVisual();

    public void SetTool(Tool t)
    {
        Tool?.Deactivate();
        Tool = t;
        t?.Activate();
        UpdateCursor();
        InvalidateAll();
        Overlay?.InvalidateVisual();
    }

    public void UpdateCursor()
    {
        if (V3.Visible) Cursor = V3.Cursor;
        else if (SpaceDown || panning) Cursor = Cursors.SizeAll;
        else Cursor = Tool?.Cursor ?? Cursors.Arrow;
    }

    // ---------------- transforms ----------------

    public SKMatrix DocToDev => new(Z, 0, Ox, 0, Z, Oy, 0, 0, 1);
    public SKPoint DevToDoc(SKPoint p) => new((p.X - Ox) / Z, (p.Y - Oy) / Z);
    public Point DocToDip(SKPoint p) => new((p.X * Z + Ox) / Dpi, (p.Y * Z + Oy) / Dpi);
    public SKPoint DipToDoc(Point p) => DevToDoc(new SKPoint((float)(p.X * Dpi), (float)(p.Y * Dpi)));
    public double DipPerDoc => Z / Dpi;
    /// <summary>Zoom shown to the user (1 = 100%).</summary>
    public float ZoomPercent => Z;

    // ---------------- invalidation / render loop ----------------

    public void InvalidateAll() { full = true; Queue(); }

    public void InvalidateDocRect(SKRect r)
    {
        if (r.IsEmpty) return;
        var dr = SKRectI.Inflate(Pix.Out(DocToDev.MapRect(SKRect.Intersect(r, new SKRect(-1e6f, -1e6f, 1e6f, 1e6f)))), 2, 2);
        dr = Pix.Clip(dr, Math.Max(1, pw), Math.Max(1, ph));
        if (dr.IsEmpty) return;
        dirty = Pix.Union(dirty, dr);
        Queue();
    }

    public void Queue()
    {
        queued = true;
        if (!hooked) { CompositionTarget.Rendering += OnFrame; hooked = true; }
    }

    void OnFrame(object s, EventArgs e)
    {
        if (V3.Animating) { V3.Tick(); full = true; queued = true; }
        if (queued) { queued = false; Paint(); }
        if (!queued && !V3.Animating) { CompositionTarget.Rendering -= OnFrame; hooked = false; }
    }

    /// <summary>Performs the pending render immediately (for tests).</summary>
    public void PaintNow() { queued = false; Paint(); }

    void Paint()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (Math.Abs(dpi - Dpi) > 0.001) { Dpi = dpi; full = true; }
        int w = (int)Math.Ceiling(ActualWidth * Dpi), h = (int)Math.Ceiling(ActualHeight * Dpi);
        if (w <= 0 || h <= 0) return;
        if (wb == null || w != pw || h != ph)
        {
            if (wb != null && !fitPending) { Ox += (w - pw) / 2f; Oy += (h - ph) / 2f; Ox = MathF.Round(Ox); Oy = MathF.Round(Oy); }
#if MAC
            wb?.Dispose(); // a Retina-sized picture: do not wait for the garbage collector
#endif
            wb = new WriteableBitmap(w, h, 96 * Dpi, 96 * Dpi, PixelFormats.Pbgra32, null);
            pw = w; ph = h; full = true;
            InvalidateVisual();
            ViewChanged?.Invoke();
            Overlay?.InvalidateVisual(); // the canvas shifted: move the crop frame/handles to their new place too
        }
        if (fitPending && Doc != null) { FitCore(); fitPending = false; ViewChanged?.Invoke(); Overlay?.InvalidateVisual(); }
        var r = full ? new SKRectI(0, 0, pw, ph) : Pix.Clip(dirty, pw, ph);
        full = false; dirty = SKRectI.Empty;
        if (r.IsEmpty) return;
        wb.Lock();
        try
        {
            using var surf = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul), wb.BackBuffer, wb.BackBufferStride);
            var c = surf.Canvas;
            c.ClipRect(Pix.F(r));
            if (V3.Visible) V3.Draw(c, pw, ph); else DrawScene(c);
            c.Flush();
            wb.AddDirtyRect(new Int32Rect(r.Left, r.Top, r.Width, r.Height));
        }
        finally { wb.Unlock(); }
#if MAC
        InvalidateVisual();
#endif
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (wb != null) dc.DrawImage(wb, new Rect(0, 0, pw / Dpi, ph / Dpi));
    }

#if MAC
    protected override void OnResized() => InvalidateAll();
#else
    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); InvalidateAll(); }
#endif

    SKShader Checker()
    {
        if (checker != null && checkerDpi == Dpi) return checker;
        int s = Math.Max(4, (int)Math.Round(8 * Dpi));
        using var b = Pix.New(s * 2, s * 2, SKColors.White);
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { Color = new SKColor(0xE4, 0xE6, 0xEA) })
        {
            c.DrawRect(0, 0, s, s, p); c.DrawRect(s, s, s, s, p);
        }
        checker?.Dispose();
        checker = SKShader.CreateBitmap(b, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        checkerDpi = Dpi;
        return checker;
    }

    public SKRect CanvasDevRect()
    {
        var cr = DocToDev.MapRect(Doc.CanvasRect);
        return new SKRect(MathF.Round(cr.Left), MathF.Round(cr.Top), MathF.Round(cr.Right), MathF.Round(cr.Bottom));
    }

    internal void DrawScene(SKCanvas c)
    {
        c.Clear(Painter.Theme.Current.Sk("Area"));
        if (Doc == null) return;
        var m = DocToDev;
        var cr = CanvasDevRect();
        using (var sp = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(Painter.Theme.Current.Dark ? 120 : 40)), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(6 * Dpi)), IsAntialias = true })
            c.DrawRect(SKRect.Create(cr.Left, cr.Top + (float)(2 * Dpi), cr.Width, cr.Height), sp);
        c.Save();
        c.ClipRect(cr);
        if (Doc.Transparent) using (var cp = new SKPaint { Shader = Checker() }) c.DrawRect(cr, cp);
        else using (var pp = new SKPaint { Color = Doc.Paper }) c.DrawRect(cr, pp);
        bool pix = Z >= 2f;
        // drawings end at the canvas edge, 3D objects may stick out of it
        c.Restore(); Painter.Render.DrawLayers(c, Doc, m, Z, pix, lp, cr, new SKRectI(0, 0, pw, ph)); c.Save(); c.ClipRect(cr);
        if (Win != null && Win.Settings.Grid && Win.Settings.GridSize > 1)
        {
            float step = Win.Settings.GridSize * Z;
            int every = 1; while (step * every < 7) every *= 2;
            using var gp = new SKPaint { Color = new SKColor(30, 40, 60, 34), StrokeWidth = 1 };
            using var gp5 = new SKPaint { Color = new SKColor(30, 40, 60, 70), StrokeWidth = 1 };
            int n = 0;
            for (float gx = 0; gx <= Doc.W; gx += Win.Settings.GridSize * every, n++) { float x = MathF.Round(Ox + gx * Z) + 0.5f; c.DrawLine(x, cr.Top, x, cr.Bottom, n % 5 == 0 ? gp5 : gp); }
            n = 0;
            for (float gy = 0; gy <= Doc.H; gy += Win.Settings.GridSize * every, n++) { float y = MathF.Round(Oy + gy * Z) + 0.5f; c.DrawLine(cr.Left, y, cr.Right, y, n % 5 == 0 ? gp5 : gp); }
        }
        c.Restore();
        if (Tool is MoveTool && Doc.Active.Visible && !Doc.Active.IsBackground && Doc.Active.Obj3D == null)
        {
            c.Save();
            c.ClipRect(cr, SKClipOperation.Difference);
            Painter.Render.DrawLayer(c, Doc.Active, m, Z, pix, lp, Doc.Active.Opacity * 0.32f);
            c.Restore();
        }
    }

    // ---------------- view ----------------

    public void Fit() { if (pw == 0) { fitPending = true; Queue(); return; } FitCore(); AfterView(); }

    void FitCore()
    {
        if (Doc == null || pw == 0) return;
        float m = (float)(28 * Dpi), inset = (float)(FitInsetRight * Dpi);
        float top = (float)(FitInsetTop * Dpi);
        // leave equal margins on both sides/top and bottom so the layer list and selection bar don't overlap it; keep the canvas centered
        float z = Math.Min((pw - 2 * m - inset) / Doc.W, (ph - 2 * m - top) / Doc.H);
        z = Math.Clamp(z, 0.01f, 1f);
        Z = z;
        Ox = MathF.Round((pw - Doc.W * Z) / 2); Oy = MathF.Round((ph - Doc.H * Z) / 2);
        full = true;
    }

    public void ZoomAt(SKPoint dev, float nz)
    {
        nz = Math.Clamp(nz, 0.02f, 32f);
        if (Math.Abs(nz - 1) < 0.02f) nz = 1;
        Ox = dev.X - (dev.X - Ox) * nz / Z;
        Oy = dev.Y - (dev.Y - Oy) * nz / Z;
        Z = nz;
        if (Z == 1 || Z >= 2) { Ox = MathF.Round(Ox); Oy = MathF.Round(Oy); }
        AfterView();
    }

    static readonly float[] Steps = { 0.05f, 0.1f, 0.125f, 0.17f, 0.25f, 0.33f, 0.5f, 0.67f, 0.75f, 1f, 1.5f, 2f, 3f, 4f, 6f, 8f, 12f, 16f, 24f, 32f };
    public void ZoomStep(int dir)
    {
        float nz = dir > 0 ? Steps.FirstOrDefault(s => s > Z * 1.01f, 32f) : Steps.LastOrDefault(s => s < Z * 0.99f, 0.02f);
        if (nz == 0) nz = dir > 0 ? 32 : 0.02f;
        ZoomAt(new SKPoint(pw / 2f, ph / 2f), nz);
    }

    /// <summary>Keeps the content in place on screen after cropping.</summary>
    public void ShiftView(float docDx, float docDy) { Ox += docDx * Z; Oy += docDy * Z; Ox = MathF.Round(Ox); Oy = MathF.Round(Oy); AfterView(); }

    public void AfterView()
    {
        full = true; Queue();
        Overlay?.InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public int PixelWidth => pw;
    public int PixelHeight => ph;

    // ---------------- input ----------------

    SKPoint Dev(Point dip) => new((float)(dip.X * Dpi), (float)(dip.Y * Dpi));

    ToolInput Input(MouseEventArgs e, Point dip, int clicks = 0) => new()
    {
        Doc = DipToDoc(dip), Dip = dip,
        Shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
        Ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
        Alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt),
        Left = e.LeftButton == MouseButtonState.Pressed || (toolDown && downButton == MouseButton.Right && e.RightButton == MouseButtonState.Pressed),
        Clicks = clicks
    };

    public void StartPan(Point dip)
    {
        panning = true; toolDown = false;
        panStart = dip; panOx = Ox; panOy = Oy;
        CaptureMouse();
        UpdateCursor();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Doc == null) return;
        var dip = e.GetPosition(this);
        e.Handled = true;
        if (V3.Visible) { V3.MouseDown(Dev(dip), e.ClickCount, e.ChangedButton, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); CaptureMouse(); return; }
        // a second button pressed during a drag is ignored (so a stroke isn't left half-done with undo locked)
        if (toolDown || midRotate) return;
        if (e.ChangedButton == MouseButton.Middle && Win != null && !SpaceDown)
        {
            // the middle button rotates a 3D object if over one (like Blender); on an empty spot it pans the canvas
            var mi = Input(e, dip, 1); mi.Left = true;
            if (Win.TObj.MiddleDown(mi)) { midRotate = true; CaptureMouse(); Cursor = Cursors.SizeAll; return; }
        }
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && SpaceDown)) { StartPan(dip); return; }
        if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return;
        // right button: draw with the secondary color (drawing tools only)
        if (e.ChangedButton == MouseButton.Right)
        {
            if (Tool is not (BrushTool or FillTool)) return;
            if (Win != null) Win.UseSecondary = true;
        }
        toolDown = true; downButton = e.ChangedButton;
        CaptureMouse();
        Tool?.Down(Input(e, dip, e.ClickCount));
        ToolDownChanged?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var dip = e.GetPosition(this);
        HoverDoc = DipToDoc(dip); HoverIn = true;
        if (V3.Visible) { V3.MouseMove(Dev(dip), e.LeftButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed); return; }
        if (midRotate) { var mi = Input(e, dip); mi.Left = true; Win.TObj.Move(mi); return; }
        if (panning)
        {
            Ox = MathF.Round(panOx + (float)((dip.X - panStart.X) * Dpi));
            Oy = MathF.Round(panOy + (float)((dip.Y - panStart.Y) * Dpi));
            AfterView();
            return;
        }
        Tool?.Move(Input(e, dip));
        Win?.OnHover();
        if (Tool != null && Tool.HoverOverlay) Overlay?.InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var dip = e.GetPosition(this);
        if (V3.Visible) { V3.MouseUp(Dev(dip), e.ChangedButton); ReleaseMouseCapture(); return; }
        if (midRotate && e.ChangedButton == MouseButton.Middle)
        {
            midRotate = false; ReleaseMouseCapture();
            Win.TObj.Up(Input(e, dip));
            UpdateCursor(); InvalidateAll(); Overlay?.InvalidateVisual();
            return;
        }
        if (panning && (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left))
        {
            panning = false; ReleaseMouseCapture(); UpdateCursor(); return;
        }
        if (toolDown && e.ChangedButton == downButton)
        {
            toolDown = false;
            ReleaseMouseCapture();
            Tool?.Up(Input(e, dip));
            if (Win != null) Win.UseSecondary = false;
            ToolDownChanged?.Invoke();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (V3.Visible) V3.Cancel();
        if (toolDown) { toolDown = false; Tool?.Up(Input(e, e.GetPosition(this))); if (Win != null) Win.UseSecondary = false; ToolDownChanged?.Invoke(); }
        if (panning) { panning = false; UpdateCursor(); }
        if (midRotate)
        {
            // middle-button rotation was interrupted (Alt+Tab etc.): finish and record it
            midRotate = false;
            Win?.TObj.Up(Input(e, e.GetPosition(this)));
            UpdateCursor(); InvalidateAll(); Overlay?.InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e) { HoverIn = false; Overlay?.InvalidateVisual(); Win?.OnHover(); if (V3.Visible) InvalidateAll(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Doc == null) return;
        e.Handled = true;
        var dev = Dev(e.GetPosition(this));
        if (V3.Visible)
        {
#if MAC
            // two fingers on a trackpad turn the scene (⌘ or ⌥: zoom, like pinching)
            if (e.Smooth && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) { V3.Turn((float)e.Raw.X * 12, (float)e.Raw.Y * 12); return; }
#endif
            V3.Wheel(e.Delta); return;
        }
        if (Tool != null && Tool.Wheel(Input(e, e.GetPosition(this)), e.Delta)) return;
#if MAC
        // two fingers on a trackpad move the canvas (⌘ or ⌥: zoom, like pinching); a mouse wheel zooms as on Windows
        if (e.Smooth && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) { Ox += (float)(e.Raw.X * 50 * Dpi); Oy += (float)(e.Raw.Y * 50 * Dpi); AfterView(); return; }
#endif
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { Ox += (float)(e.Delta * Dpi * 0.6); AfterView(); return; }
        ZoomAt(dev, Z * MathF.Pow(1.0017f, e.Delta));
    }
}
