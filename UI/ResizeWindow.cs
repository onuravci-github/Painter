using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Right click → "Resize with Painter": a small window that quickly resizes one or many images.
/// Percent or pixels; Fit / Fill / Add border (fit to square) / Stretch; format; copy or overwrite.
/// </summary>
public sealed class ResizeWindow : Window
{
    readonly List<string> files = new();
    readonly Settings set;
    readonly StackPanel root = new();
    readonly WrapPanel thumbs = new() { Margin = new Thickness(0, 12, 0, 0) };
    readonly TextBlock sub = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock preview = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock status = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly ProgressBar bar = new() { Height = 4, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0) };
    StackPanel pctPanel, pxPanel, fitPanel, padPanel, qualityRow;
    TextBox wBox, hBox, pctBox;
    Slider pctSlider, qSlider;
    readonly List<ToggleButton> fitTiles = new();
    Button go, openBtn;
    StackPanel bottom;
    readonly StackPanel foot = new();
    TextBlock saveHint;
    bool busy, doneShown, cancelReq;
    readonly Dictionary<string, (int w, int h)?> sizes = new();
    /// <summary>Files already processed in this window: files arriving later are processed on their own.</summary>
    readonly HashSet<string> processed = new(StringComparer.OrdinalIgnoreCase);

    public ResizeWindow(IEnumerable<string> paths)
    {
        AppQuit.Listen(this, () => { cancelReq = true; Close(); });
        set = Settings.Load();
#if LOCAL_TESTS
        if (Environment.GetEnvironmentVariable("PAINTER_RESIZE_TEST") == "square")
        { Settings.NoSave = true; set.RzPercentMode = false; set.RzW = 1080; set.RzH = 1080; set.RzFit = (int)FitMode.Pad; set.RzPad = "#FF000000"; set.RzFormat = "png"; }
#endif
        Title = Loc.T("resize.window_title");
        Width = 470; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = U.Panel;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        try
        {
            var ico = System.IO.Path.Combine(AppContext.BaseDirectory, "painter.ico");
            if (File.Exists(ico)) Icon = BitmapFrame.Create(new Uri(ico));
        }
        catch { }
        // don't overflow small screens: at most the work area; the settings scroll, the preview and buttons always stay visible at the bottom
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        var dock = new DockPanel();
        var footBorder = new Border { Padding = new Thickness(24, 0, 24, 20), Child = foot };
        DockPanel.SetDock(footBorder, Dock.Bottom);
        dock.Children.Add(footBorder);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
            Content = new Border { Padding = new Thickness(24, 20, 24, 0), Child = root } });
        Content = dock;
        Build();
        AddFiles(paths);
        KeyDown += (s, e) => { if (e.Key == Key.Escape && !busy) Close(); else if (e.Key == Key.Enter && !busy && !doneShown && go.IsEnabled && Keyboard.FocusedElement is not TextBox) Run(); };
    }

    // ----------------------------------------------------------- files

    public void AddFiles(IEnumerable<string> paths)
    {
        int before = files.Count;
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string f;
            try { f = System.IO.Path.GetFullPath(p.Trim('"')); } catch { continue; }
            if (!File.Exists(f) || files.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            if (!BatchResize.Exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())) continue;
            files.Add(f);
            sizes[f] = BatchResize.PeekSize(f);
        }
        // a new image arrived after the job finished: show "Resize" again (only the new ones are processed)
        if (files.Count > before && doneShown && !busy) BackToReady();
        RefreshFiles();
    }

    void RefreshFiles()
    {
        thumbs.Children.Clear();
        const int max = 6;
        foreach (var f in files.Take(max)) thumbs.Children.Add(Thumb(f));
        if (files.Count > max)
            thumbs.Children.Add(new Border
            {
                Width = 54, Height = 54, CornerRadius = new CornerRadius(10), Background = U.BtnBg, Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = $"+{files.Count - max}", Foreground = U.Ink, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
        if (files.Count == 0) sub.Text = Loc.T("resize.no_images");
        else if (files.Count == 1)
        {
            var sz = sizes[files[0]];
            sub.Text = System.IO.Path.GetFileName(files[0]) + (sz is var (w, h) ? $"  ·  {w} × {h}" : "");
        }
        else sub.Text = Loc.F("resize.image_count", files.Count);
        if (openBtn != null) openBtn.Visibility = files.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        SaveHint();
        UpdatePreview();
    }

    FrameworkElement Thumb(string f)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        var b = new Border { Width = 54, Height = 54, CornerRadius = new CornerRadius(10), Background = U.BtnBg, Margin = new Thickness(0, 0, 8, 0), ClipToBounds = true, ToolTip = System.IO.Path.GetFileName(f) };
        b.Child = new Border { CornerRadius = new CornerRadius(10), Background = new VisualBrush(img) { Stretch = Stretch.UniformToFill } };
        Task.Run(() =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache; bi.DecodePixelWidth = 108; bi.UriSource = new Uri(f); bi.EndInit(); bi.Freeze();
                // phone photo: apply the EXIF orientation (BitmapImage doesn't)
                BitmapSource src = bi;
                double ang = 0;
                try
                {
                    // the file must be closed right away (otherwise "Overwrite" can't change it)
                    using var fs = File.OpenRead(f);
                    var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                    if ((dec.Frames[0].Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o) ang = o == 6 ? 90 : o == 3 ? 180 : o == 8 ? 270 : 0;
                }
                catch { }
                if (ang != 0) { src = new TransformedBitmap(bi, new RotateTransform(ang)); src.Freeze(); }
                Dispatcher.BeginInvoke(() => img.Source = src);
            }
            catch { }
        });
        return b;
    }

    // ----------------------------------------------------------- UI

    static TextBlock Head(string t, double top = 18) => new() { Text = t, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = U.Sub, Margin = new Thickness(0, top, 0, 8) };

    void Build()
    {
        AllowDrop = true;
        Drop += (s, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] d) AddFiles(d); };

        var title = new TextBlock { Text = Loc.T("resize.title"), FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = U.Accent };
        sub.Foreground = U.Sub;
        root.Children.Add(title);
        root.Children.Add(sub);
        root.Children.Add(thumbs);

        // ---- size
        root.Children.Add(Head(Loc.T("resize.head_size")));
        root.Children.Add(U.Chips(new[] { Loc.T("resize.pixels"), Loc.T("resize.percent") }, set.RzPercentMode ? 1 : 0, i => { set.RzPercentMode = i == 1; SyncMode(); UpdatePreview(); }));

        // percent
        pctPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var pg = new Grid();
        pg.ColumnDefinitions.Add(new ColumnDefinition());
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        pctSlider = new Slider { Minimum = 5, Maximum = 200, Value = set.RzPercent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        pctBox = new TextBox { Text = Loc.F("resize.pct", set.RzPercent), TextAlignment = TextAlignment.Right };
        Grid.SetColumn(pctBox, 1);
        pg.Children.Add(pctSlider); pg.Children.Add(pctBox);
        bool syncing = false;
        pctSlider.ValueChanged += (s, e) => { if (syncing) return; set.RzPercent = (float)Math.Round(pctSlider.Value); syncing = true; pctBox.Text = Loc.F("resize.pct", set.RzPercent); syncing = false; UpdatePreview(); };
        void PctFromBox() { if (float.TryParse(pctBox.Text.Trim().Trim('%').Trim(), out var v) && v >= 1 && v <= 1000) { set.RzPercent = v; syncing = true; pctSlider.Value = Math.Min(200, v); syncing = false; UpdatePreview(); } pctBox.Text = Loc.F("resize.pct", set.RzPercent); }
        pctBox.LostKeyboardFocus += (s, e) => PctFromBox();
        pctBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { PctFromBox(); e.Handled = true; } };
        pctPanel.Children.Add(pg);
        var pchips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var v in new[] { 25, 50, 75 })
        {
            var b = new Button { Style = U.S("FlatBtn"), Content = Loc.F("resize.pct", v), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (s, e) => { set.RzPercent = v; pctSlider.Value = v; pctBox.Text = Loc.F("resize.pct", v); UpdatePreview(); };
            pchips.Children.Add(b);
        }
        pctPanel.Children.Add(pchips);
        root.Children.Add(pctPanel);

        // pixels
        pxPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        StackPanel Field(string label, out TextBox tb, int val)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = U.Sub, Margin = new Thickness(0, 0, 0, 4) });
            tb = new TextBox { Text = val > 0 ? val.ToString() : "", ToolTip = Loc.T("resize.blank_tip") };
            sp.Children.Add(tb);
            return sp;
        }
        var wf = Field(Loc.T("resize.width"), out wBox, set.RzW);
        var hf = Field(Loc.T("resize.height"), out hBox, set.RzH);
        var x = new TextBlock { Text = "×", FontSize = 16, Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 10, 7) };
        Grid.SetColumn(x, 1); Grid.SetColumn(hf, 2);
        g.Children.Add(wf); g.Children.Add(x); g.Children.Add(hf);
        pxPanel.Children.Add(g);
        pxPanel.Children.Add(new TextBlock { Text = Loc.T("resize.ratio_hint"), FontSize = 11.5, Foreground = U.Sub, Margin = new Thickness(0, 6, 0, 0) });
        wBox.TextChanged += (s, e) => { set.RzW = ParseInt(wBox.Text); SyncFit(); UpdatePreview(); };
        hBox.TextChanged += (s, e) => { set.RzH = ParseInt(hBox.Text); SyncFit(); UpdatePreview(); };

        var presets = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (name, w, h, tip) in new[]
        {
            ("HD", 1280, 0, Loc.F("resize.width_tip", 1280)), ("Full HD", 1920, 0, Loc.F("resize.width_tip", 1920)), ("4K", 3840, 0, Loc.F("resize.width_tip", 3840)),
            (Loc.T("resize.preset_square"), 1080, 1080, Loc.T("resize.preset_square_tip")), (Loc.T("resize.preset_portrait"), 1080, 1350, Loc.T("resize.preset_portrait_tip")), (Loc.T("resize.preset_phone"), 1080, 1920, "1080 × 1920 (9:16)"),
        })
        {
            var b = new Button { Style = U.S("FlatBtn"), Content = name, ToolTip = tip, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (s, e) =>
            {
                wBox.Text = w.ToString(); hBox.Text = h > 0 ? h.ToString() : "";
                // for presets with a box, the result should really have that size: if "Fit" is selected, switch to Add border
                if (h > 0 && set.RzFit == (int)FitMode.Fit) SetFit(FitMode.Pad);
                UpdatePreview();
            };
            presets.Children.Add(b);
        }
        pxPanel.Children.Add(presets);

        // placement
        fitPanel = new StackPanel();
        fitPanel.Children.Add(Head(Loc.T("resize.head_fit"), 12));
        var fits = new UniformGrid { Columns = 4 };
        foreach (var (mode, name, tip) in new[]
        {
            (FitMode.Fit, Loc.T("resize.fit_fit"), Loc.T("resize.fit_fit_tip")),
            (FitMode.Fill, Loc.T("resize.fit_fill"), Loc.T("resize.fit_fill_tip")),
            (FitMode.Pad, Loc.T("resize.fit_pad"), Loc.T("resize.fit_pad_tip")),
            (FitMode.Stretch, Loc.T("resize.fit_stretch"), Loc.T("resize.fit_stretch_tip")),
        })
        {
            var m = mode;
            var t = new ToggleButton { Style = U.S("Tile"), ToolTip = tip, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(4, 8, 4, 6), IsChecked = set.RzFit == (int)m };
            var sp = new StackPanel();
            sp.Children.Add(FitIcon(m));
            sp.Children.Add(new TextBlock { Text = name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            t.Content = sp;
            t.Click += (s, e) => SetFit(m);
            fitTiles.Add(t);
            fits.Children.Add(t);
        }
        fitPanel.Children.Add(fits);
        padPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        padPanel.Children.Add(new TextBlock { Text = Loc.T("resize.pad_color"), FontSize = 12.5, Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        var pads = new[] { ("#FFFFFFFF", Loc.T("resize.pad_white")), ("#FF000000", Loc.T("resize.pad_black")), ("#00000000", Loc.T("resize.pad_clear")) };
        var padBtns = new List<ToggleButton>();
        foreach (var (hex, name) in pads)
        {
            var hx = hex;
            var t = new ToggleButton { Style = U.S("Chip"), ToolTip = name, IsChecked = string.Equals(set.RzPad, hex, StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 4, 10, 4) };
            var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderBrush = U.Line, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) };
            if (hx.StartsWith("#00")) swatch.Background = Checker(); else swatch.Background = U.B(hx);
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(swatch); sp.Children.Add(new TextBlock { Text = name.Split(' ')[0], VerticalAlignment = VerticalAlignment.Center });
            t.Content = sp;
            t.Click += (s, e) => { foreach (var o in padBtns) o.IsChecked = o == t; set.RzPad = hx; UpdatePreview(); };
            padBtns.Add(t);
            padPanel.Children.Add(t);
        }
        fitPanel.Children.Add(padPanel);
        pxPanel.Children.Add(fitPanel);
        root.Children.Add(pxPanel);

        var shrink = new CheckBox { Content = Loc.T("resize.only_shrink"), IsChecked = set.RzShrink, Margin = new Thickness(0, 14, 0, 0), Foreground = U.Ink };
        shrink.Click += (s, e) => { set.RzShrink = shrink.IsChecked == true; UpdatePreview(); };
        root.Children.Add(shrink);

        // ---- format
        root.Children.Add(Head(Loc.T("resize.head_format")));
        var fmts = new[] { "same", "jpg", "png", "webp" };
        root.Children.Add(U.Chips(new[] { Loc.T("resize.fmt_same"), "JPG", "PNG", "WebP" }, Math.Max(0, Array.IndexOf(fmts, set.RzFormat)), i => { set.RzFormat = fmts[i]; SyncQuality(); SaveHint(); UpdatePreview(); }));
        qualityRow = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var qg = new Grid();
        qg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        qg.ColumnDefinitions.Add(new ColumnDefinition());
        qg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        var ql = new TextBlock { Text = Loc.T("resize.quality"), Foreground = U.Ink, VerticalAlignment = VerticalAlignment.Center };
        qSlider = new Slider { Minimum = 40, Maximum = 100, Value = set.RzQuality, VerticalAlignment = VerticalAlignment.Center };
        var qv = new TextBlock { Text = set.RzQuality.ToString(), Foreground = U.Sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        qSlider.ValueChanged += (s, e) => { set.RzQuality = (int)Math.Round(qSlider.Value); qv.Text = set.RzQuality.ToString(); };
        Grid.SetColumn(qSlider, 1); Grid.SetColumn(qv, 2);
        qg.Children.Add(ql); qg.Children.Add(qSlider); qg.Children.Add(qv);
        qualityRow.Children.Add(qg);
        root.Children.Add(qualityRow);

        // ---- saving
        root.Children.Add(Head(Loc.T("resize.head_save")));
        saveHint = new TextBlock { FontSize = 11.5, Foreground = U.Sub, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        root.Children.Add(U.Chips(new[] { Loc.T("resize.save_copy"), Loc.T("resize.save_overwrite") }, set.RzOverwrite ? 1 : 0, i => { set.RzOverwrite = i == 1; SaveHint(); }));
        root.Children.Add(saveHint);
        SaveHint();

        // ---- result preview + buttons (pinned at the bottom)
        foot.Children.Add(new Border { Height = 1, Background = U.Line, Margin = new Thickness(0, 18, 0, 14) });
        preview.Foreground = U.Ink;
        foot.Children.Add(preview);
        foot.Children.Add(bar);
        status.Foreground = U.Sub;
        foot.Children.Add(status);

        bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        openBtn = new Button { Style = U.S("FlatBtn"), Content = U.IconText("brush", Loc.T("resize.open_in_painter"), 15), Padding = new Thickness(12, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0), ToolTip = Loc.T("resize.open_tip") };
        openBtn.Click += (s, e) => OpenInEditor();
        go = new Button { Style = U.S("PrimaryBtn"), Content = U.IconText("check", Loc.T("resize.go"), 16), Padding = new Thickness(18, 8, 20, 8) };
        go.Click += (s, e) => Run();
        bottom.Children.Add(openBtn); bottom.Children.Add(go);
        foot.Children.Add(bottom);

        SyncMode(); SyncFit(); SyncQuality();
    }

    void SaveHint()
    {
        if (saveHint == null) return;
        if (!set.RzOverwrite) { saveHint.Text = Loc.T("resize.hint_copy"); return; }
        // when the format changes, the original file is not deleted: the file in the new format is written next to it
        var s = Spec();
        bool changes = files.Count == 0 ? set.RzFormat != "same"
            : files.Any(f => !string.Equals(System.IO.Path.GetExtension(f), BatchResize.OutExt(f, BatchResize.OutFormat(f, s)), StringComparison.OrdinalIgnoreCase));
        saveHint.Text = changes
            ? Loc.T("resize.hint_overwrite_mixed")
            : Loc.T("resize.hint_overwrite");
    }

    static Brush Checker()
    {
        var d = new DrawingGroup();
        d.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        d.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD3)), null, new RectangleGeometry(new Rect(0, 0, 4, 4))));
        d.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD3)), null, new RectangleGeometry(new Rect(4, 4, 4, 4))));
        return new DrawingBrush(d) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
    }

    /// <summary>Placement icon: how the image (blue) sits inside the dashed box.</summary>
    static FrameworkElement FitIcon(FitMode m)
    {
        var c = new Canvas { Width = 44, Height = 34, HorizontalAlignment = HorizontalAlignment.Center };
        var accent = (Brush)U.Accent;
        var fill = new SolidColorBrush(Color.FromArgb(150, 0x3A, 0x86, 0xFF));
        Rect box = new(4, 3, 36, 28);
        void R(Rect r, Brush b, Pen p = null, bool dashed = false)
        {
            var e = new Rectangle { Width = r.Width, Height = r.Height, Fill = b, RadiusX = 2, RadiusY = 2 };
            if (p != null) { e.Stroke = p.Brush; e.StrokeThickness = p.Thickness; if (dashed) e.StrokeDashArray = new DoubleCollection { 2, 2 }; }
            Canvas.SetLeft(e, r.X); Canvas.SetTop(e, r.Y); c.Children.Add(e);
        }
        switch (m)
        {
            case FitMode.Fit: R(new Rect(10, 3, 24, 28), fill); break;                      // narrow image inside the box
            case FitMode.Fill: R(new Rect(0, -2, 44, 38), fill); c.ClipToBounds = true; break; // overflows, gets cropped
            case FitMode.Pad: R(box, new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xF1))); R(new Rect(10, 3, 24, 28), fill); break;
            case FitMode.Stretch: R(box, fill); break;
        }
        R(box, null, new Pen(accent, 1.3), true);
        return c;
    }

    void SetFit(FitMode m)
    {
        set.RzFit = (int)m;
        for (int i = 0; i < fitTiles.Count; i++) fitTiles[i].IsChecked = i == (int)m;
        SyncFit(); UpdatePreview();
    }

    void SyncMode()
    {
        pctPanel.Visibility = set.RzPercentMode ? Visibility.Visible : Visibility.Collapsed;
        pxPanel.Visibility = set.RzPercentMode ? Visibility.Collapsed : Visibility.Visible;
    }

    void SyncFit()
    {
        if (fitPanel == null) return;
        bool both = set.RzW > 0 && set.RzH > 0;
        fitPanel.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        padPanel.Visibility = both && set.RzFit == (int)FitMode.Pad ? Visibility.Visible : Visibility.Collapsed;
    }

    void SyncQuality() => qualityRow.Visibility = set.RzFormat is "png" ? Visibility.Collapsed : Visibility.Visible;

    static int ParseInt(string s) => int.TryParse(s.Trim(), out var v) && v > 0 && v <= 30000 ? v : 0;

    ResizeSpec Spec() => new()
    {
        Percent = set.RzPercentMode ? Math.Clamp(set.RzPercent, 1, 1000) / 100f : null,
        W = set.RzPercentMode ? null : set.RzW > 0 ? set.RzW : null,
        H = set.RzPercentMode ? null : set.RzH > 0 ? set.RzH : null,
        Mode = (FitMode)set.RzFit,
        OnlyShrink = set.RzShrink,
        Format = set.RzFormat,
        Quality = set.RzQuality,
        Overwrite = set.RzOverwrite,
        Pad = SKColor.TryParse(set.RzPad, out var c) ? c : SKColors.White,
    };

    void UpdatePreview()
    {
        if (preview == null || go == null) return;
        var s = Spec();
        bool valid = s.Percent != null || s.W != null || s.H != null;
        go.IsEnabled = valid && files.Count > 0 && !busy;
        if (files.Count == 0) { preview.Text = ""; return; }
        if (!valid) { preview.Text = Loc.T("resize.need_size"); return; }
        var first = files.FirstOrDefault(f => sizes[f] != null);
        if (first == null) { preview.Text = ""; return; }
        var (sw, sh) = sizes[first].Value;
        var (ow, oh, _, unchanged) = BatchResize.Plan(sw, sh, s);
        // is it unchanged because of "Only shrink" (enlarging was requested), or is the size already this
        bool wouldGrow = unchanged && s.OnlyShrink && !BatchResize.Plan(sw, sh, s with { OnlyShrink = false }).unchanged;
        string body = !unchanged ? $"{sw} × {sh}  →  {ow} × {oh}"
            : wouldGrow ? Loc.F("resize.same_would_grow", sw, sh)
            : Loc.F("resize.same_already", sw, sh);
        preview.Text = files.Count == 1 ? body : Loc.F("resize.first", body);
    }

    // ----------------------------------------------------------- run

    async void Run()
    {
        if (busy || files.Count == 0) return;
        var s = Spec();
        if (s.Percent == null && s.W == null && s.H == null) return;
        set.SaveRz();
        busy = true; cancelReq = false; go.IsEnabled = false; openBtn.IsEnabled = false;
        // only images not processed yet; if all were processed ("Again"), redo all of them
        var queue = files.Where(f => !processed.Contains(f)).ToList();
        if (queue.Count == 0) queue = files.ToList();
        bar.Visibility = Visibility.Visible; bar.Minimum = 0; bar.Maximum = queue.Count; bar.Value = 0;
        var done = new List<string>(); var errors = new List<string>(); int same = 0;
        for (int i = 0; i < queue.Count && !cancelReq; i++)
        {
            var f = queue[i];
            status.Text = $"{i + 1} / {queue.Count}  ·  {System.IO.Path.GetFileName(f)}";
            try
            {
                var (r, written) = await Task.Run(() => { var r = BatchResize.Process(f, s, out var w); return (r, w); });
                if (!written) same++;
                else
                {
                    done.Add(r);
                    if (string.Equals(r, f, StringComparison.OrdinalIgnoreCase)) sizes[f] = BatchResize.PeekSize(f); // changed in place
                }
            }
            catch (Exception ex) { errors.Add($"{System.IO.Path.GetFileName(f)}: {Friendly(ex)}"); }
            processed.Add(f);
            // images arriving while the job runs are processed in this round with the same settings
            foreach (var nf in files) if (!processed.Contains(nf) && !queue.Contains(nf, StringComparer.OrdinalIgnoreCase)) queue.Add(nf);
            bar.Maximum = queue.Count; bar.Value = i + 1;
        }
        busy = false;
        bar.Visibility = Visibility.Collapsed;
        if (cancelReq) { Close(); return; }
        RefreshFiles();
        ShowDone(done, errors, same);
    }

    static string Friendly(Exception ex) => ex switch
    {
        UnauthorizedAccessException => Loc.T("resize.err_access"),
        IOException io when io.Message.Contains("being used", StringComparison.OrdinalIgnoreCase) => Loc.T("resize.err_in_use"),
        _ => ex.Message
    };

    void NotifyDone(List<string> done, int failed)
    {
        var first = done[0];
        string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(first)) ?? "";
        var d = new NoticeData
        {
            Title = done.Count == 1 ? Loc.T("notice.resized_one") : Loc.F("notice.resized_many", done.Count),
            Body = done.Count == 1 ? System.IO.Path.GetFileName(first) : Loc.F("notice.in_folder", folder),
            Detail = failed > 0 ? Loc.F("notice.resized_failed", failed) : (BatchResize.PeekSize(first) is { } sz ? Loc.F("notice.size_only", sz.w, sz.h) : null),
            Thumb = PaintNotice.ThumbOf(first),
            Important = failed > 0, DetailIsError = failed > 0,
            Click = () => { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
        };
        if (done.Count == 1) d.Actions.Add((Loc.T("notice.open"), () => PaintNotice.OpenFile(first), true));
        d.Actions.Add((Loc.T("notice.show_folder"), () => PaintNotice.ShowInFolder(first), done.Count != 1));
        PaintNotice.Show(d);
    }

    void ShowDone(List<string> done, List<string> errors, int same)
    {
        status.Foreground = errors.Count > 0 ? U.B("#E0565B") : U.Sub;
        var okText = done.Count == 1 ? Loc.T("resize.done_one") : Loc.F("resize.done_many", done.Count);
        status.Text = done.Count > 0 ? okText : "";
        if (same > 0) status.Text += (status.Text.Length > 0 ? " " : "") + (same == 1 ? Loc.T("resize.same_one") : Loc.F("resize.same_many", same));
        if (errors.Count > 0) status.Text += (status.Text.Length > 0 ? "\n" : "") + Loc.T("resize.failed") + "\n" + string.Join("\n", errors.Take(6)) + (errors.Count > 6 ? "\n" + Loc.F("resize.and_more", errors.Count - 6) : "");
        bottom.Children.Clear();
        doneShown = true;
        // finished while the user was elsewhere: Painter's desktop notice with a thumbnail of the first result
        if (!IsActive && done.Count > 0) NotifyDone(done, errors.Count);
        if (done.Count > 0)
        {
            var folder = new Button { Style = U.S("FlatBtn"), Content = U.IconText("folder", Loc.T("resize.open_folder"), 15), Padding = new Thickness(12, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
            var first = done[0];
            folder.Click += (s, e) => { try { Process.Start("explorer.exe", $"/select,\"{first}\""); } catch { } };
            bottom.Children.Add(folder);
        }
        var again = new Button { Style = U.S("FlatBtn"), Content = Loc.T("resize.again"), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0), ToolTip = Loc.T("resize.again_tip") };
        again.Click += (s, e) => BackToReady();
        var close = new Button { Style = U.S("PrimaryBtn"), Content = U.IconText("check", Loc.T("common.ok"), 16), Padding = new Thickness(18, 8, 20, 8) };
        close.Click += (s, e) => Close();
        bottom.Children.Add(again);
        bottom.Children.Add(close);
        close.Focus();
    }

    /// <summary>Go back from the result screen to the settings/start screen.</summary>
    void BackToReady()
    {
        doneShown = false;
        bottom.Children.Clear(); bottom.Children.Add(openBtn); bottom.Children.Add(go);
        openBtn.IsEnabled = true; status.Text = ""; status.Foreground = U.Sub;
        UpdatePreview();
    }

    void OpenInEditor()
    {
        if (files.Count == 0) return;
        try
        {
            var exe = Environment.ProcessPath;
            if (exe != null) Process.Start(new ProcessStartInfo(exe, $"\"{files[0]}\"") { UseShellExecute = false });
            Close();
        }
        catch { }
    }

    /// <summary>Closing while busy: stops after the current image, then closes (no half-written files).</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (busy) { e.Cancel = true; cancelReq = true; status.Text = Loc.T("resize.stopping"); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        set.SaveRz();
        base.OnClosed(e);
    }
}
