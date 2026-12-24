using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>Dark top bar: Menu | tools (icon + name) | paste, undo, redo, 3D view, theme.</summary>
public partial class MainWindow
{
    public readonly VectorTool TVec = new();
    public readonly Obj3DTool TObj = new();

    readonly List<(ToggleButton b, Func<bool> on)> topTools = new();
    Button undoBtn, redoBtn;
    ToggleButton btn3D;
    ColorPopup colorPop;

    static StackPanel IconLabel(string icon, string text, double size = 20)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(Icons.Get(icon, size));
        sp.Children.Add(new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        return sp;
    }

    void BuildTop()
    {
        var menu = new Button { Style = U.S("TopBtn"), Content = IconLabel("menu", Loc.T("top.menu")), ToolTip = Loc.T("top.menu_tip") };
        menu.Click += (s, e) => ShowFilePage();
        TopLeft.Children.Add(menu);

        // Draw: the draw tools (strip on the left) + text and shapes (panel on the right) are one workspace
        Cat("brush", Loc.T("top.draw"), Loc.T("top.draw_shapes_tip"), () => SelectTool(lastDrawTool ?? TBrush), () => IsDrawTool(PanelTool));
        Cat("crop", Loc.T("top.canvas"), Loc.T("top.canvas_tip"), () => SelectTool(TCanvas), () => PanelTool is CanvasTool);
        Cat("collage", Loc.T("top.collage"), Loc.T("top.collage_tip"), () => SelectTool(TCollage), () => PanelTool is CollageTool);

        undoBtn = new Button { Style = U.S("TopBtn"), Content = IconLabel("undo", Loc.T("top.undo")) };
        undoBtn.Click += (s, e) => { Doc.Undo.Undo(); AfterUndo(); };
        redoBtn = new Button { Style = U.S("TopBtn"), Content = IconLabel("redo", Loc.T("top.redo")) };
        redoBtn.Click += (s, e) => { Doc.Undo.Redo(); AfterUndo(); };
        btn3D = new ToggleButton { Style = U.S("CatBtn"), Width = 46, Content = Icons.Get("cube", 20), ToolTip = Loc.T("top.view3d_tip") };
        btn3D.Click += (s, e) => Toggle3D();
        var theme = new Button { Style = U.S("TopBtn"), MinWidth = 46, Content = Icons.Get("settings", 20), ToolTip = Loc.T("top.settings_tip") };
        theme.Click += (s, e) => ShowThemeMenu(theme);
        TopRight.Children.Add(undoBtn); TopRight.Children.Add(redoBtn);
        TopRight.Children.Add(new Border { Width = 1, Height = 30, Background = U.B("#40FFFFFF"), Margin = new Thickness(6, 0, 6, 0) });
        TopRight.Children.Add(btn3D); TopRight.Children.Add(theme);
        BuildDrawStrip();
        CanvasHost.SizeChanged += (s, e) => FitSelBar();
        LayersCard.SizeChanged += (s, e) => FitSelBar();
    }

    Tool lastShapeTool, lastDrawTool;
    readonly List<(ToggleButton b, Func<bool> on)> stripTools = new();

    /// <summary>Tools of the Draw workspace: the strip's draw tools, text, lines/shapes and 3D objects.</summary>
    bool IsDrawTool(Tool t) => t is BrushTool or FillTool or PickTool or TextTool or VectorTool or Obj3DTool;

    /// <summary>The vertical strip on the left of the canvas: brushes (round brush first), eraser, fill, eyedropper.</summary>
    void BuildDrawStrip()
    {
        DrawRow.Children.Clear();
        stripTools.Clear();
        ToggleButton Add(BitmapSource art, string icon, string tip, Action click, Func<bool> on)
        {
            FrameworkElement content = art != null ? new Image { Source = art, Width = 34, Height = 34, Stretch = Stretch.Uniform } : Icons.Get(icon, 22);
            if (art != null) RenderOptions.SetBitmapScalingMode(content, BitmapScalingMode.HighQuality);
            var b = new ToggleButton { Style = U.S("ToolTile"), Content = content, ToolTip = tip };
            b.Click += (s, e) => { click(); SyncRibbon(); };
            stripTools.Add((b, on));
            DrawRow.Children.Add(b);
            return b;
        }
        foreach (var k in BrushDefs.All)
            Add(Art.Brush(k.ToString()), BrushIcon(k), BrushDefs.Name(k) + (k == BrushKind.Eraser ? " (E)" : k == BrushKind.Brush ? " (B)" : "") + (BrushDefs.Tip(k) is string tip ? "\n" + tip : ""), () => SelectBrush(k), () => View.Tool == TBrush && TBrush.Kind == k);
        DrawRow.Children.Add(new Border { Height = 1, Background = U.Line, Margin = new Thickness(4, 3, 8, 8) });
        Add(Art.Brush("Fill"), "bucket", Loc.T("panel.fill") + " (G)", () => SelectTool(TFill), () => View.Tool == TFill);
        Add(null, "pipette", Loc.T("panel.pick") + " (I)", () => SelectTool(TPick), () => View.Tool == TPick);
    }

    /// <summary>The selection bar may not run under the layer card: it wraps onto a second row when the canvas is narrow.</summary>
    void FitSelBar()
    {
        if (SelBar == null || CanvasHost == null || LayersCard == null) return;
        double s = (SelBar.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        double room = CanvasHost.ActualWidth - LayersCard.ActualWidth * s - 12 - 12 - 6; // margins: bar left, card right, gap between
        SelBar.MaxWidth = room > 0 ? Math.Max(240, room / s) : double.PositiveInfinity;
    }

    void Cat(string icon, string label, string tip, Action click, Func<bool> on)
    {
        var b = new ToggleButton { Style = U.S("CatBtn"), Content = IconLabel(icon, label), ToolTip = tip };
        b.Click += (s, e) => { click(); SyncRibbon(); };
        topTools.Add((b, on));
        Tools.Children.Add(b);
    }

    /// <summary>Updates the selected tool in the top bar.</summary>
    void SyncRibbon()
    {
        foreach (var (b, on) in topTools) b.IsChecked = on();
        foreach (var (b, on) in stripTools) b.IsChecked = on();
        BuildSelBar();
    }

    bool IsSelectTool(Tool t) => t == TSelect || t == TMagic || t == TMove;

    /// <summary>The tool shown in the right panel: while a selection tool is active, the last category stays.</summary>
    Tool PanelTool => IsSelectTool(View.Tool) ? (lastPanelTool ?? TBrush) : View.Tool;
    Tool lastPanelTool;

    /// <summary>The built-in selection bar at the top left of the canvas.</summary>
    void BuildSelBar()
    {
        if (SelRow == null) return;
        SelRow.Children.Clear();
        var c = (Painter.Theme.Current.B("Card") as SolidColorBrush)?.Color ?? Colors.White;
        SelBar.Background = new SolidColorBrush(WColor.FromArgb(230, c.R, c.G, c.B));
        ToggleButton Tg(string icon, string tip, bool on, Action a)
        {
            var b = new ToggleButton { Style = U.S("RTool"), Content = Icons.Get(icon, 19), ToolTip = tip, IsChecked = on };
            b.Click += (s, e) => { a(); };
            SelRow.Children.Add(b);
            return b;
        }
        void Sep() => SelRow.Children.Add(new Border { Width = 1, Height = 22, Background = U.Line, Margin = new Thickness(5, 0, 5, 0) });
        var t = View.Tool;
        Tg("move", Loc.T("top.move_tip"), t == TMove, () => SelectTool(TMove));
        Tg("rect", Loc.T("main.rect_select") + " (M)", t == TSelect && TSelect.Shape == SelShape.Rectangle, () => { TSelect.Shape = SelShape.Rectangle; SelectTool(TSelect); });
        Tg("ellipse", Loc.T("main.ellipse_select"), t == TSelect && TSelect.Shape == SelShape.Ellipse, () => { TSelect.Shape = SelShape.Ellipse; SelectTool(TSelect); });
        Tg("lasso", Loc.T("main.free_select"), t == TSelect && TSelect.Shape == SelShape.Freehand, () => { TSelect.Shape = SelShape.Freehand; SelectTool(TSelect); });
        Tg("wand", Loc.T("main.color_select"), t == TSelect && TSelect.Shape == SelShape.Magic, () => { TSelect.Shape = SelShape.Magic; SelectTool(TSelect); });
        Tg("magic", Loc.T("top.magic_tip"), t == TMagic, () => SelectTool(TMagic));
        if (t == TMagic || t == TMove)
        {
            Sep();
            var nb = new Button { Style = U.S("FlatBtn"), Content = U.IconText("nobg", Loc.T("ai.bg_tool"), 16), Padding = new Thickness(10, 5, 12, 5), Margin = new Thickness(2, 0, 2, 0), ToolTip = Loc.T("top.remove_bg_tip") };
            nb.Click += (s, e) => RemoveBackground();
            SelRow.Children.Add(nb);
        }
        if (t == TSelect && TSelect.Shape == SelShape.Magic)
        {
            Sep();
            var sl = new Slider { Width = 90, Minimum = 0, Maximum = 100, Value = Settings.WandTol * 100, VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("main.tolerance") };
            sl.ValueChanged += (s, e) => Settings.WandTol = (float)(sl.Value / 100);
            SelRow.Children.Add(new ContentControl { Content = Icons.Get("tolerance", 16), Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0), Focusable = false });
            SelRow.Children.Add(sl);
        }
        DrawToolOptions(Sep);
        BuildSelActions();
    }

    /// <summary>Options of the active draw tool, in the bar on the canvas: brush size + opacity, fill tolerance + "visible picture".</summary>
    void DrawToolOptions(Action sep)
    {
        var t = View.Tool;
        if (t == TBrush)
        {
            var kind = TBrush.Kind;
            sep();
            SelRow.Children.Add(BarSlider(Loc.T("panel.brush_size"), 0, 1000, ToS(Settings.Size(kind), 500), v => $"{FromS(v, 500)}px", s => Num(s) is double d ? ToS(Math.Clamp(d, 1, 500), 500) : null,
                v => { Settings.Sizes[kind.ToString()] = (float)FromS(v, 500); View.Overlay.InvalidateVisual(); }));
            SelRow.Children.Add(BarSlider(Loc.T(kind == BrushKind.Blender ? "panel.strength" : "panel.opacity"), 1, 100, Settings.Opacity(kind) * 100, v => Loc.F("main.percent", Math.Round(v)), Num, v => Settings.Opacities[kind.ToString()] = (float)(v / 100)));
        }
        else if (t == TFill)
        {
            sep();
            SelRow.Children.Add(BarSlider(Loc.T("main.tolerance"), 0, 100, Settings.FillTol * 100, v => Loc.F("main.percent", Math.Round(v)), Num, v => Settings.FillTol = (float)(v / 100)));
            var all = new ToggleButton { Style = U.S("Chip"), Content = Loc.T("panel.fill_visible"), ToolTip = Loc.T("panel.fill_all"), IsChecked = Settings.FillAll, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            all.Click += (s, e) => Settings.FillAll = all.IsChecked == true;
            SelRow.Children.Add(all);
        }
    }

    /// <summary>Compact "name  slider  value" for the bar on the canvas (the value can be typed in).</summary>
    FrameworkElement BarSlider(string label, double min, double max, double v, Func<double, string> fmt, Func<string, double?> parse, Action<double> changed)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, Height = 33 };
        var lab = new TextBlock { Text = label, FontSize = 12.5, Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        var s = new Slider { Width = 58, Minimum = min, Maximum = max, Value = v, VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox { Text = fmt(v), Width = 48, TextAlignment = TextAlignment.Right, FontSize = 12.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("panel.value_tip") };
        bool sync = false;
        s.ValueChanged += (o, e) => { if (sync) return; sync = true; box.Text = fmt(s.Value); sync = false; changed(s.Value); };
        void Commit() { var p = parse(box.Text); if (p is double d) { sync = true; s.Value = Math.Clamp(d, min, max); sync = false; changed(s.Value); } box.Text = fmt(s.Value); }
        box.KeyDown += (o, e) => { if (e.Key == Key.Enter) { Commit(); View.Focus(); e.Handled = true; } };
        box.LostKeyboardFocus += (o, e) => Commit();
        sp.Children.Add(lab); sp.Children.Add(s); sp.Children.Add(box);
        return sp;
    }

    /// <summary>Selection actions while there is a selection, layer actions in the Move tool: a separate bar floating below the selection/layer.</summary>
    void BuildSelActions()
    {
        if (SelActRow == null) return;
        SelActRow.Children.Clear();
        void Btn(string icon, string tip, Action a)
        {
            var b = new Button { Style = U.S("IconBtn"), Content = Icons.Get(icon, 18), ToolTip = tip, Padding = new Thickness(7) };
            b.Click += (s, e) => a();
            SelActRow.Children.Add(b);
        }
        void Sep() => SelActRow.Children.Add(new Border { Width = 1, Height = 22, Background = U.Line, Margin = new Thickness(5, 0, 5, 0) });
        var t = View.Tool;
        if (t == TCanvas && TCanvas.Pending != null)
        {
            var ok = new Button { Style = U.S("PrimaryBtn"), Content = U.IconText("check", Loc.T("main.crop"), 16), Padding = new Thickness(12, 5, 14, 5), Margin = new Thickness(2, 0, 4, 0), ToolTip = Loc.T("top.crop_tip") };
            ok.Click += (s, e) => TCanvas.ApplyPending();
#if MAC
            Btn("close", Loc.T("common.cancel") + " (Esc)", () => TCanvas.CancelPending()); // the action stands at the right
            SelActRow.Children.Add(ok);
#else
            SelActRow.Children.Add(ok);
            Btn("close", Loc.T("common.cancel") + " (Esc)", () => TCanvas.CancelPending());
#endif
        }
        else if (Doc?.Sel != null)
        {
            Btn("cut", Loc.T("main.cut_tip"), CutSel);
            Btn("copy", Loc.T("main.copy_tip"), CopySel);
            Btn("newlayer", Loc.T("top.sel_to_layer_tip"), () => DocOps.SelectionToLayer(Doc, false, Loc.T("main.undo_to_new_layer")));
            Btn("trash", Loc.T("top.delete_sel_tip"), () => DocOps.DeleteSelection(Doc));
            Btn("crop", Loc.T("main.crop_to_sel"), () => { DocOps.CropToSelection(Doc); View.Fit(); });
            Sep();
            Btn("fliph", Loc.T("top.flip_sel_h"), () => MirrorOps.FlipSelection(Doc, true));
            Btn("flipv", Loc.T("top.flip_sel_v"), () => MirrorOps.FlipSelection(Doc, false));
            Btn("mirror", Loc.T("top.mirror_tip"), () => { if (MirrorOps.MirrorCopy(Doc, true) == null) Toast(Loc.T("top.sel_empty")); });
            Sep();
            Btn("invert", Loc.T("main.invert_tip"), () => DocOps.InvertSelection(Doc));
        }
        else if (t == TMove && Doc?.Active?.FloatOf != null)
        {
            Btn("fliph", Loc.T("main.flip_h"), () => DocOps.FlipLayer(Doc, true));
            Btn("flipv", Loc.T("main.flip_v"), () => DocOps.FlipLayer(Doc, false));
            Btn("rotcw", Loc.T("main.rotate90"), () => DocOps.RotateLayer(Doc, 90));
        }
        else if (t == TMove && Doc?.Active != null && !Doc.Active.IsBackground && Doc.Active.Obj3D == null) // (an object has everything on its frame)
        {
            Btn("fliph", Loc.T("main.flip_h"), () => DocOps.FlipLayer(Doc, true));
            Btn("flipv", Loc.T("main.flip_v"), () => DocOps.FlipLayer(Doc, false));
            Btn("rotcw", Loc.T("main.rotate90"), () => DocOps.RotateLayer(Doc, 90));
            Btn("fit", Loc.T("main.fit_canvas"), () => DocOps.FitLayer(Doc, false));
            Btn("reset", Loc.T("main.reset"), () => DocOps.ResetLayer(Doc));
        }
        PlaceSelActions();
    }

    /// <summary>Areas of the canvas view under the floating panels (selection bar, layer list, 3D bar): handles keep out of them.</summary>
    public List<Rect> Covers()
    {
        var l = new List<Rect>();
        foreach (var e in new FrameworkElement[] { SelBar, LayersCard, Bar3D })
        {
            if (e == null || e.Visibility != Visibility.Visible || e.ActualWidth < 4) continue;
            var a = U.At(e, new Point(0, 0), View); var b = U.At(e, new Point(e.ActualWidth, e.ActualHeight), View); l.Add(new Rect(a, b));
        }
        return l;
    }

    /// <summary>Places the floating action bar below the selection (or the active layer if there is none), or above it if it doesn't fit.</summary>
    void PlaceSelActions()
    {
        if (SelActBar == null) return;
        if (SelActRow.Children.Count == 0 || Doc == null || View.V3.Visible || View.IsToolDown || TCanvas.Dragging) { SelActBar.Visibility = Visibility.Collapsed; return; }
        SKRect r;
        if (View.Tool == TCanvas && TCanvas.Pending is SKRect pr) r = pr;
        else if (Doc.Sel != null) r = Doc.Sel.Bounds;
        else if (Doc.Active?.Bmp != null) r = Doc.Active.Xf.MapRect(Doc.Active.FloatOf != null && Doc.Active.FloatBox is SKRect fb ? fb : new SKRect(0, 0, Doc.Active.Bmp.Width, Doc.Active.Bmp.Height));
        else { SelActBar.Visibility = Visibility.Collapsed; return; }
        SelActBar.Visibility = Visibility.Visible;
        SelActBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // DesiredSize includes the Margin: subtract it to get the bar's own size
        var mg = SelActBar.Margin;
        var sz = new Size(Math.Max(0, SelActBar.DesiredSize.Width - mg.Left - mg.Right), Math.Max(0, SelActBar.DesiredSize.Height - mg.Top - mg.Bottom));
        double hostW = CanvasHost.ActualWidth, hostH = CanvasHost.ActualHeight;
        var tl = View.DocToDip(new SKPoint(r.Left, r.Top));
        var br = View.DocToDip(new SKPoint(r.Right, r.Bottom));
        double cx = (tl.X + br.X) / 2, gap = 12;
        double y = br.Y + gap;
        double topLimit = SelBar.ActualHeight + 24;
        double pill = View.Tool == TCanvas && TCanvas.Pending != null ? 30 : 46; // don't cover the size bubble or the rotate button above
        if (y + sz.Height > hostH - 8) y = tl.Y - gap - pill - sz.Height;   // no room below: put it above
        if (y < topLimit) y = Math.Min(hostH - sz.Height - 12, Math.Max(topLimit, br.Y - sz.Height - gap)); // no room either way: put it inside
        double x = Math.Clamp(cx - sz.Width / 2, 8, Math.Max(8, hostW - sz.Width - 8));
        SelActBar.Margin = new Thickness(x, y, 0, 0);
    }

    void OpenColorPopup(UIElement target)
    {
        if (colorPop == null)
        {
            colorPop = new ColorPopup();
            colorPop.Changed += c => { if (colorTarget2) SetColor2(c); else SetColor(c); };
            colorPop.Closed += c =>
            {
                var s = c.WithAlpha(255).ToString();
                if (Palette.Any(p => SKColor.Parse(p) == c.WithAlpha(255))) return;
                Settings.Custom.Remove(s); Settings.Custom.Insert(0, s);
                if (Settings.Custom.Count > 6) Settings.Custom.RemoveRange(6, Settings.Custom.Count - 6);
                BuildColorArea();
            };
        }
        colorPop.Open(target, colorTarget2 ? Color2 : Color1);
    }

    void ApplyTheme(Theme t)
    {
        Painter.Theme.Apply(t);
        Settings.Theme = t.Id; Settings.Save();
#if MAC
        ThemeLines();
#endif
        colorPop = null;
        UpdateLayersBg();
        View.InvalidateAll();
        BuildOptions(); RefreshLayers();
    }

    void ShowThemeMenu(UIElement target)
    {
        var m = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        // language: each language is shown under its own name (not translated)
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = Loc.T("settings.language"), Foreground = U.Sub, FontSize = 12 }, IsEnabled = false });
        var langs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 6) };
        foreach (var (code, langName) in new[] { ("en", "English"), ("tr", "Türkçe") })
        {
            var lb = new ToggleButton { Style = U.S("Chip"), Content = langName, IsChecked = (string.IsNullOrEmpty(Settings.Language) ? Loc.Lang : Settings.Language) == code, Margin = new Thickness(0, 0, 5, 0) };
            lb.Click += (s, e) => { m.IsOpen = false; ChangeLanguage(code); };
            langs.Children.Add(lb);
        }
        m.Items.Add(langs);
        m.Items.Add(new Separator { Style = U.S("MenuSep") });
        // desktop notifications (save / export / AI model finished while Painter is in the background)
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = Loc.T("settings.notifications"), Foreground = U.Sub, FontSize = 12 }, IsEnabled = false, ToolTip = Loc.T("settings.notifications_tip") });
        var notif = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 6) };
        foreach (var (on, key) in new[] { (true, "settings.on"), (false, "settings.off") })
        {
            var nb = new ToggleButton { Style = U.S("Chip"), Content = Loc.T(key), IsChecked = Settings.Notifications == on, Margin = new Thickness(0, 0, 5, 0) };
            nb.Click += (s, e) => { m.IsOpen = false; Settings.Notifications = on; Settings.Save(); if (!on) PaintNotice.CloseAll(); };
            notif.Children.Add(nb);
        }
        m.Items.Add(notif);
        m.Items.Add(new Separator { Style = U.S("MenuSep") });
        // updates: the version, and for an installed copy "Check for updates" + automatic daily check on/off
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = Loc.F("update.section", AppPaths.AppName, AppVersion), Foreground = U.Sub, FontSize = 12 }, IsEnabled = false });
        if (CanCheckUpdates)
        {
            var check = new MenuItem { Header = U.IconText("refresh", Loc.T("update.check_now"), 16) };
            check.Click += async (s, e) => await CheckForUpdates(true);
            m.Items.Add(check);
            var auto = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 6) };
            auto.Children.Add(new TextBlock { Text = Loc.T("update.auto"), Foreground = U.Ink, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) });
            foreach (var (on, key) in new[] { (true, "settings.on"), (false, "settings.off") })
            {
                var ab = new ToggleButton { Style = U.S("Chip"), Content = Loc.T(key), IsChecked = Settings.CheckForUpdatesAutomatically == on, Margin = new Thickness(0, 0, 5, 0) };
                ab.Click += (s, e) => { m.IsOpen = false; Settings.CheckForUpdatesAutomatically = on; Settings.Save(); };
                auto.Children.Add(ab);
            }
            m.Items.Add(auto);
        }
        m.Items.Add(new Separator { Style = U.S("MenuSep") });
        // Creaps: Hub, feedback, coffee
        AddCreapsItems(m);
        m.Items.Add(new Separator { Style = U.S("MenuSep") });
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = Loc.T("top.ui_size"), Foreground = U.Sub, FontSize = 12 }, IsEnabled = false });
        var sizes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 6) };
        foreach (var sc in UiScales)
        {
            var ss = sc;
            var b = new ToggleButton { Style = U.S("Chip"), Content = Loc.F("main.percent", Math.Round(sc * 100)), IsChecked = Math.Abs(Settings.UiScale - sc) < 0.01, Margin = new Thickness(0, 0, 5, 0) };
            b.Click += (s, e) => { m.IsOpen = false; SetUiScale(ss); };
            sizes.Children.Add(b);
        }
        m.Items.Add(sizes);
        m.Items.Add(new Separator { Style = U.S("MenuSep") });
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = Loc.T("top.theme"), Foreground = U.Sub, FontSize = 12 }, IsEnabled = false });
        foreach (var t in Painter.Theme.All)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition()); inner.ColumnDefinitions.Add(new ColumnDefinition()); inner.ColumnDefinitions.Add(new ColumnDefinition());
            var a = new Border { Background = U.B(t.C["Top"]), CornerRadius = new CornerRadius(9, 0, 0, 9) };
            var m2 = new Border { Background = U.B(t.C["Panel"]) };
            var b2 = new Border { Background = U.B(t.C["Accent"]), CornerRadius = new CornerRadius(0, 9, 9, 0) };
            Grid.SetColumn(m2, 1); Grid.SetColumn(b2, 2);
            inner.Children.Add(a); inner.Children.Add(m2); inner.Children.Add(b2);
            sp.Children.Add(new Border { Width = 42, Height = 18, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), BorderBrush = U.Line, Margin = new Thickness(0, 0, 10, 0), Child = inner, ClipToBounds = true });
            sp.Children.Add(new TextBlock { Text = t.Name, VerticalAlignment = VerticalAlignment.Center, FontWeight = t == Painter.Theme.Current ? FontWeights.SemiBold : FontWeights.Normal });
            var it = new MenuItem { Header = sp };
            var tt = t;
            it.Click += (s, e) => ApplyTheme(tt);
            m.Items.Add(it);
        }
        m.IsOpen = true;
    }
}
