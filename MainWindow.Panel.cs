using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkiaSharp;

namespace Painter;

/// <summary>The single settings panel on the right: title, the tool's tiles and settings, colors at the bottom.</summary>
public partial class MainWindow
{
    // harmonious, vivid selection: neutrals + earth tones / warms / cools
    static readonly string[] Palette =
    {
        "#1F2128","#4A4F5A","#8A909C","#D3D7DE","#FFFFFF","#9C6B4E","#D9A27A","#F6D7BE",
        "#E63946","#FF6B6B","#FF9F1C","#FFD23F","#F7F06D","#A3D977","#3BB273","#17A398",
        "#4CC9F0","#3A86FF","#4361EE","#5E2BFF","#9B5DE5","#C77DFF","#F15BB5","#FF99C8",
    };

    Action<int, int> canvasDragUpdate;
    public void OnCanvasDrag(int w, int h) => canvasDragUpdate?.Invoke(w, h);
    Action textColorHook;
    readonly List<(Border b, SKColor c)> palette = new();
    Border curColor;

    public void BuildOptions()
    {
        canvasDragUpdate = null;
        textColorHook = null;
        SidePanel.Children.Clear();
        var t = View.Tool;
        bool colors = true;
        if (!IsSelectTool(t)) lastPanelTool = t;
        if (t == TVec || t == TObj) lastShapeTool = t;
        if (IsDrawTool(t)) lastDrawTool = t;
        t = PanelTool;
        // the draw tools are in the strip on the left; the right panel is the text + shapes panel for all of them
        if (View.V3.On) ScenePanel();
        else if (IsDrawTool(t)) ShapesPanel();
        else if (t == TCanvas) { CanvasPanel(); colors = false; }
        else if (t == TCollage) { CollagePanel(); colors = false; }
        ColorArea.Visibility = colors ? Visibility.Visible : Visibility.Collapsed;
        if (colors) BuildColorArea();
        SyncRibbon();
    }

    // ================= building blocks =================

    void PTitle(string t) => PanelTitle.Text = t;
    void P(UIElement e) => SidePanel.Children.Add(e);
    void Head(string t, double top = 14) => P(new TextBlock { Text = t, FontSize = 12.5, Foreground = U.Sub, Margin = new Thickness(0, top, 0, 8) });
    void Divider() => P(new Border { Height = 1, Background = U.Line, Margin = new Thickness(0, 14, 0, 2) });

    WrapPanel Tiles() { var w = new WrapPanel(); P(w); return w; }

    ToggleButton Tile(WrapPanel host, BitmapSource art, string icon, string tip, bool on, Action click, List<ToggleButton> group = null)
    {
        FrameworkElement content = art != null
            ? new Image { Source = art, Width = 34, Height = 34, Stretch = Stretch.Uniform }
            : Icons.Get(icon, 22);
        if (art != null) RenderOptions.SetBitmapScalingMode(content, BitmapScalingMode.HighQuality);
        var b = new ToggleButton { Style = U.S("ToolTile"), Content = content, ToolTip = tip, IsChecked = on };
        b.Click += (s, e) =>
        {
            if (group != null) foreach (var o in group) o.IsChecked = o == b;
            click();
        };
        group?.Add(b);
        host.Children.Add(b);
        return b;
    }

    Button Action(WrapPanel host, string icon, string tip, Action a, bool enabled = true)
    {
        var b = new Button { Style = U.S("IconBtn"), Content = Icons.Get(icon, 20), ToolTip = tip, Width = 44, Height = 42, Margin = new Thickness(0, 0, 4, 5), IsEnabled = enabled };
        b.Click += (s, e) => a();
        host.Children.Add(b);
        return b;
    }

    /// <summary>Like Paint 3D: name + value box on top, slider below.</summary>
    (Slider s, TextBox box) SliderRow(string label, double min, double max, double v, Func<double, string> fmt, Func<string, double?> parse, Action<double> changed)
    {
        // single row: name | slider | value that can be typed in
        var g = new Grid { Margin = new Thickness(0, SliderGap, 8, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        var lab = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = label };
        var box = new TextBox { Text = fmt(v), TextAlignment = TextAlignment.Right, FontSize = 12.5, ToolTip = Loc.T("panel.value_tip") };
        var s = new Slider { Minimum = min, Maximum = max, Value = v, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(s, 1); Grid.SetColumn(box, 2);
        g.Children.Add(lab); g.Children.Add(box); g.Children.Add(s);
        bool sync = false;
        s.ValueChanged += (o, e) => { if (sync) return; sync = true; box.Text = fmt(s.Value); sync = false; changed(s.Value); };
        void Commit() { var p = parse(box.Text); if (p is double d) { sync = true; s.Value = Math.Clamp(d, min, max); sync = false; changed(s.Value); } box.Text = fmt(s.Value); }
        box.KeyDown += (o, e) => { if (e.Key == Key.Enter) { Commit(); View.Focus(); e.Handled = true; } };
        box.LostKeyboardFocus += (o, e) => Commit();
        P(g);
        return (s, box);
    }

    static double? Num(string s) => double.TryParse(new string(s.Where(ch => char.IsDigit(ch) || ch == ',' || ch == '.').ToArray()).Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    static FrameworkElement Labeled(string label, FrameworkElement el)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = U.Sub, Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(el);
        return sp;
    }

#if MAC
    const double SwitchGap = 3, SliderGap = 7; // the rows are higher here (28 to click), so they stand closer
#else
    const double SwitchGap = 12, SliderGap = 12;
#endif
    CheckBox Switch(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Style = U.S("Switch"), Content = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(0, SwitchGap, 0, 0) };
        c.Checked += (s, e) => changed(true); c.Unchecked += (s, e) => changed(false);
        P(c);
        return c;
    }

    Button Wide(string icon, string text, Action a, bool primary = false)
    {
        var b = U.Btn(text, icon, a, primary);
        b.HorizontalAlignment = HorizontalAlignment.Stretch; b.Margin = new Thickness(0, 10, 0, 0); b.Padding = new Thickness(12, 9, 12, 9);
        P(b);
        return b;
    }

    // log-scaled size slider
    static double ToS(double v, double max) => Math.Pow((v - 1) / (max - 1), 1 / 2.2) * 1000;
    static double FromS(double s, double max) => Math.Round(1 + (max - 1) * Math.Pow(s / 1000, 2.2));

    // ================= brushes (strip on the left: MainWindow.Top.cs) =================

    static string BrushIcon(BrushKind k) => k switch
    {
        BrushKind.Pencil => "pencil", BrushKind.Marker => "highlighter", BrushKind.Ink => "nib", BrushKind.Airbrush => "spray",
        BrushKind.Eraser => "eraser", _ => "brush"
    };

    // ================= 2D shapes / vector =================

    /// <summary>The panel on the right of the Draw workspace (always open there): text on top, then lines/curves, 2D shapes and 3D objects, their options.
    /// The brushes are in the strip on the left; their size / opacity are in the bar on the canvas.</summary>
    void ShapesPanel()
    {
        bool is3 = View.Tool == TObj, isVec = View.Tool == TVec, isText = View.Tool == TText;
        PTitle(is3 ? Obj3DRender.Name(TObj.Kind) : isVec ? VecRender.Name(TVec.Kind == "curve" ? "curve" : TVec.Kind) : isText ? Loc.T("panel.text") : Loc.T("panel.text_shapes"));
        var grp = new List<ToggleButton>();
        // text: one row at the top (tile + caption)
        var xw = Tiles();
        Tile(xw, null, "type", Loc.T("panel.text") + " (T)", isText, () => SelectTool(TText), grp);
        xw.Children.Add(new TextBlock { Text = Loc.T("panel.text"), FontSize = 12.5, Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 5) });
        if (isText) { TextBody(); Divider(); }
        Head(Loc.T("panel.lines_curves"));
        var lw = Tiles();
        Tile(lw, null, "line", Loc.T("panel.line"), isVec && TVec.Kind == "line", () => { TVec.Kind = "line"; SelectTool(TVec); }, grp);
        foreach (var n in new[] { 1, 2, 3 })
            Tile(lw, null, "curve" + n, (n == 1 ? Loc.T("panel.curve_one") : Loc.F("panel.curve_n", n)), isVec && TVec.Kind == "curve" && TVec.CurvePoints == n, () => { TVec.Kind = "curve"; TVec.CurvePoints = n; SelectTool(TVec); }, grp);
        Head(Loc.T("panel.shapes_2d"));
        var sw = Tiles();
        foreach (var k in VecRender.Shapes)
            Tile(sw, null, "s_" + k, VecRender.Name(k), isVec && TVec.Kind == k, () => { TVec.Kind = k; SelectTool(TVec); }, grp);
        Head(Loc.T("panel.objects_3d"));
        var tw = Tiles();
        foreach (var k in Obj3DRender.Kinds)
            Tile(tw, Art.Solid(k), "cube", Obj3DRender.Name(k), is3 && TObj.Kind == k, () => { TObj.Kind = k; SelectTool(TObj); }, grp);
        Divider();
        if (is3)
        {
            Head(Loc.T("panel.surface"), 8);
            P(U.Chips(new[] { Loc.T("panel.matte"), Loc.T("panel.glossy") }, TObj.Gloss ? 1 : 0, i =>
            {
                TObj.Gloss = i == 1;
                var L = Doc.Active;
                if (L?.Obj3D != null) Obj3DTool.Restyle(Doc, L, L.Obj3D.Color, TObj.Gloss);
            }));
            Head(Loc.T("panel.light"));
            P(LightPad());
            textColorHook = () => { var L = Doc.Active; if (L?.Obj3D != null && L.Obj3D.Color != Color) Obj3DTool.Restyle(Doc, L, Color, L.Obj3D.Gloss); };
        }
        else
        {
            Switch(Loc.T("panel.shape_fill"), Settings.ShapeFill, on => { Settings.ShapeFill = on; if (isVec) RestyleVec(); });
            Switch(Loc.T("panel.stroke"), Settings.ShapeStroke, on => { Settings.ShapeStroke = on; if (isVec) RestyleVec(); });
            SliderRow(Loc.T("panel.line_width"), 1, 80, Settings.ShapeWidth, v => $"{Math.Round(v)}px", Num, v => { Settings.ShapeWidth = (float)Math.Round(v); if (isVec) RestyleVecLater(); });
            if (isVec) textColorHook = RestyleVec;
        }
        if (is3) return; // a 3D object is always an object of its own
        // where new shapes and lines go: their own layer, or the selected layer
        var own = new ToggleButton { Style = U.S("Chip"), Content = Loc.T("panel.objects_new_layer"), ToolTip = Loc.T("panel.objects_new_layer_tip"), IsChecked = Settings.ObjectsOnNewLayer, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        own.Click += (s, e) => { Settings.ObjectsOnNewLayer = own.IsChecked == true; Settings.Save(); };
        P(own);
    }

    void ShapePanel()
    {
        PTitle(VecRender.Name(TVec.Kind));
        Head(Loc.T("panel.lines_curves"), 0);
        var lw = Tiles();
        var grp = new List<ToggleButton>();
        Tile(lw, null, "line", Loc.T("panel.line"), TVec.Kind == "line", () => { TVec.Kind = "line"; PTitle(Loc.T("panel.line")); }, grp);
        foreach (var n in new[] { 1, 2, 3 })
            Tile(lw, null, "curve" + n, (n == 1 ? Loc.T("panel.curve_one") : Loc.F("panel.curve_n", n)), TVec.Kind == "curve" && TVec.CurvePoints == n, () => { TVec.Kind = "curve"; TVec.CurvePoints = n; PTitle(Loc.T("panel.curve")); }, grp);
        Head(Loc.T("panel.shapes_2d"));
        var sw = Tiles();
        foreach (var k in VecRender.Shapes)
            Tile(sw, null, "s_" + k, VecRender.Name(k), TVec.Kind == k, () => { TVec.Kind = k; PTitle(VecRender.Name(k)); }, grp);
        Divider();
        Switch(Loc.T("panel.shape_fill"), Settings.ShapeFill, on => { Settings.ShapeFill = on; RestyleVec(); });
        Switch(Loc.T("panel.stroke"), Settings.ShapeStroke, on => { Settings.ShapeStroke = on; RestyleVec(); });
        SliderRow(Loc.T("panel.line_width"), 1, 80, Settings.ShapeWidth, v => $"{Math.Round(v)}px", Num, v => { Settings.ShapeWidth = (float)Math.Round(v); RestyleVecLater(); });
        textColorHook = RestyleVec;
    }

    readonly System.Windows.Threading.DispatcherTimer vecRestyleTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    void RestyleVecLater() { vecRestyleTimer.Stop(); vecRestyleTimer.Tick -= VecTick; vecRestyleTimer.Tick += VecTick; vecRestyleTimer.Start(); }
    void VecTick(object s, EventArgs e) { vecRestyleTimer.Stop(); RestyleVec(); }
    void RestyleVec()
    {
        var L = Doc.Active;
        if (L?.Vec != null) VectorTool.Restyle(Doc, L, Color, Settings.ShapeWidth, Settings.ShapeFill, Settings.ShapeStroke);
    }

    // ================= 3D shapes =================

    void SolidPanel()
    {
        PTitle(Obj3DRender.Name(TObj.Kind));
        Head(Loc.T("panel.objects_3d"), 0);
        var w = Tiles();
        var grp = new List<ToggleButton>();
        foreach (var k in Obj3DRender.Kinds)
            Tile(w, Art.Solid(k), "cube", Obj3DRender.Name(k), TObj.Kind == k, () => { TObj.Kind = k; PTitle(Obj3DRender.Name(k)); }, grp);
        Head(Loc.T("panel.surface"));
        var chips = U.Chips(new[] { Loc.T("panel.matte"), Loc.T("panel.glossy") }, TObj.Gloss ? 1 : 0, i =>
        {
            TObj.Gloss = i == 1;
            var L = Doc.Active;
            if (L?.Obj3D != null) Obj3DTool.Restyle(Doc, L, L.Obj3D.Color, TObj.Gloss);
        });
        P(chips);
        Head(Loc.T("panel.light"));
        P(LightPad());
        textColorHook = () => { var L = Doc.Active; if (L?.Obj3D != null && L.Obj3D.Color != Color) Obj3DTool.Restyle(Doc, L, Color, L.Obj3D.Gloss); };
    }

    // ================= text =================

    void TextBody()
    {
        var fontBtn = new Button { Style = U.S("FlatBtn"), Padding = new Thickness(12, 8, 10, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = Loc.T("panel.font") };
        void SetLabel()
        {
            var dp = new DockPanel();
            var ch = Icons.Get("chevron", 14); DockPanel.SetDock(ch, Dock.Right); dp.Children.Add(ch);
            dp.Children.Add(new TextBlock { Text = Settings.Font, FontFamily = new FontFamily(TextRender.Local(Settings.Font)), FontSize = 15 });
            fontBtn.Content = dp;
        }
        SetLabel();
        fontBtn.Click += (s, e) =>
        {
            var m = new ContextMenu { PlacementTarget = fontBtn, Placement = PlacementMode.Bottom, MinWidth = 240 };
            foreach (var f in TextRender.Fonts)
            {
                var it = new MenuItem { Header = new TextBlock { Text = f, FontFamily = new FontFamily(f), FontSize = 17 } };
                it.Click += (o, a) => { Settings.Font = f; SetLabel(); TextStyleChanged(); };
                m.Items.Add(it);
            }
            m.IsOpen = true;
        };
        P(fontBtn);
        SliderRow(Loc.T("panel.size"), 8, 400, Settings.FontSize, v => $"{Math.Round(v)}", Num, v => { Settings.FontSize = (float)Math.Round(v); StyleTextBox(); });
        var w = Tiles(); w.Margin = new Thickness(0, 12, 0, 0);
        var b = Tile(w, null, "bold", Loc.T("panel.bold"), Settings.Bold, () => { });
        b.Click += (s, e) => { Settings.Bold = b.IsChecked == true; TextStyleChanged(); };
        var it2 = Tile(w, null, "italic", Loc.T("panel.italic"), Settings.Italic, () => { });
        it2.Click += (s, e) => { Settings.Italic = it2.IsChecked == true; TextStyleChanged(); };
        var grp = new List<ToggleButton>();
        foreach (var (icon, tip, i) in new[] { ("alignleft", Loc.T("panel.align_left"), 0), ("aligncenter", Loc.T("panel.align_center"), 1), ("alignright", Loc.T("panel.align_right"), 2) })
            Tile(w, null, icon, tip, Settings.Align == i, () => { Settings.Align = i; TextStyleChanged(); }, grp);
        textColorHook = () => { if (TextEditing) StyleTextBox(); else if (Doc.Active?.Text != null && Doc.Active.Text.Color != Color) TextStyleChanged(); };
    }

    // ================= select / magic / move =================

    /// <summary>Select tab: move + all selection modes in one panel.</summary>
    void SelectAllPanel()
    {
        var w = Tiles();
        var grp = new List<ToggleButton>();
        bool sel = View.Tool == TSelect;
        Tile(w, null, "move", Loc.T("panel.move_resize_tip"), View.Tool == TMove, () => SelectTool(TMove), grp);
        foreach (var (icon, tip, i) in new[] { ("rect", Loc.T("main.rect_select"), 0), ("ellipse", Loc.T("main.ellipse_select"), 1), ("lasso", Loc.T("main.free_select"), 2), ("wand", Loc.T("main.color_select"), 3) })
            Tile(w, null, icon, tip, sel && (int)TSelect.Shape == i, () => { TSelect.Shape = (SelShape)i; SelectTool(TSelect); }, grp);
        Tile(w, null, "magic", Loc.T("panel.magic_tip"), View.Tool == TMagic, () => SelectTool(TMagic), grp);
        if (View.Tool == TMove) { PTitle(Loc.T("panel.move")); MoveBody(); return; }
        if (View.Tool == TMagic)
        {
            PTitle(Loc.T("ai.magic_tool"));
            Wide("nobg", Loc.T("ai.bg_tool"), RemoveBackground, true);
        }
        else
        {
            PTitle(TSelect.Shape switch { SelShape.Ellipse => Loc.T("main.ellipse_select"), SelShape.Freehand => Loc.T("main.free_select"), SelShape.Magic => Loc.T("main.color_select"), _ => Loc.T("main.rect_select") });
            if (TSelect.Shape == SelShape.Magic)
            {
                SliderRow(Loc.T("main.tolerance"), 0, 100, Settings.WandTol * 100, v => Loc.F("main.percent", Math.Round(v)), Num, v => Settings.WandTol = (float)(v / 100));
                Switch(Loc.T("panel.sample_all"), Settings.WandAll, on => Settings.WandAll = on);
            }
        }
        Head(Loc.T("panel.selection"));
        var o = Tiles(); var og = new List<ToggleButton>();
        foreach (var (icon, tip, i) in new[] { ("selnew", Loc.T("panel.new_sel"), 0), ("seladd", Loc.T("panel.add_sel"), 1), ("selsub", Loc.T("panel.sub_sel"), 2) })
            Tile(o, null, icon, tip, (View.Tool == TMagic ? TMagic.Op : TSelect.Op) == i, () => { if (View.Tool == TMagic) TMagic.Op = i; else TSelect.Op = i; }, og);
        SelectionActions();
    }

    void MoveBody()
    {
        Head(Loc.T("panel.selected_layer"));
        var w = Tiles();
        Action(w, "fliph", Loc.T("main.flip_h"), () => DocOps.FlipLayer(Doc, true));
        Action(w, "flipv", Loc.T("main.flip_v"), () => DocOps.FlipLayer(Doc, false));
        Action(w, "rotcw", Loc.T("main.rotate90"), () => DocOps.RotateLayer(Doc, 90));
        Action(w, "center", Loc.T("panel.center"), () => DocOps.CenterLayer(Doc));
        Action(w, "fit", Loc.T("main.fit_canvas"), () => DocOps.FitLayer(Doc, false));
        Action(w, "reset", Loc.T("main.reset"), () => DocOps.ResetLayer(Doc));
        Wide("nobg", Loc.T("ai.bg_tool"), RemoveBackground);
        Wide("trash", Loc.T("panel.delete_layer"), DeleteLayer);
    }

    void SelectPanel()
    {
        PTitle(Loc.T("panel.select"));
        var w = Tiles();
        var grp = new List<ToggleButton>();
        foreach (var (icon, tip, i) in new[] { ("rect", Loc.T("panel.rect"), 0), ("ellipse", Loc.T("panel.ellipse"), 1), ("lasso", Loc.T("panel.free"), 2), ("wand", Loc.T("panel.by_color_wand"), 3) })
            Tile(w, null, icon, tip, (int)TSelect.Shape == i, () => { TSelect.Shape = (SelShape)i; BuildOptions(); }, grp);
        if (TSelect.Shape == SelShape.Magic)
        {
            SliderRow(Loc.T("main.tolerance"), 0, 100, Settings.WandTol * 100, v => Loc.F("main.percent", Math.Round(v)), Num, v => Settings.WandTol = (float)(v / 100));
            Switch(Loc.T("panel.sample_all"), Settings.WandAll, on => Settings.WandAll = on);
        }
        Head(Loc.T("panel.selection"));
        var o = Tiles(); var og = new List<ToggleButton>();
        foreach (var (icon, tip, i) in new[] { ("selnew", Loc.T("panel.new_sel"), 0), ("seladd", Loc.T("panel.add_sel"), 1), ("selsub", Loc.T("panel.sub_sel"), 2) })
            Tile(o, null, icon, tip, TSelect.Op == i, () => TSelect.Op = i, og);
        SelectionActions();
    }

    void SelectionActions()
    {
        Head(Loc.T("panel.with_selection"));
        var w = Tiles();
        bool has = Doc.Sel != null;
        Action(w, "selectall", Loc.T("panel.select_all_tip"), () => DocOps.SelectAll(Doc));
        Action(w, "invert", Loc.T("main.invert_tip"), () => DocOps.InvertSelection(Doc));
        Action(w, "close", Loc.T("main.deselect_tip"), () => DocOps.Deselect(Doc), has);
        Action(w, "cut", Loc.T("main.cut_tip"), CutSel, has);
        Action(w, "copy", Loc.T("main.copy_tip"), CopySel, has);
        Action(w, "newlayer", Loc.T("panel.to_layer_tip"), () => DocOps.SelectionToLayer(Doc, false, Loc.T("main.undo_to_new_layer")), has);
        Action(w, "trash", Loc.T("panel.delete_tip"), () => DocOps.DeleteSelection(Doc), has);
        Action(w, "crop", Loc.T("main.crop_to_sel"), () => { DocOps.CropToSelection(Doc); View.Fit(); }, has);
    }

    void MagicPanel()
    {
        PTitle(Loc.T("ai.magic_tool"));
        Wide("nobg", Loc.T("ai.bg_tool"), RemoveBackground, true);
        Head(Loc.T("panel.selection"));
        var o = Tiles(); var og = new List<ToggleButton>();
        foreach (var (icon, tip, i) in new[] { ("selnew", Loc.T("panel.new_sel"), 0), ("seladd", Loc.T("panel.add_click"), 1), ("selsub", Loc.T("panel.sub_click"), 2) })
            Tile(o, null, icon, tip, TMagic.Op == i, () => TMagic.Op = i, og);
        SelectionActions();
    }

    void MovePanel()
    {
        PTitle(Loc.T("panel.move"));
        var w = Tiles();
        Action(w, "fliph", Loc.T("main.flip_h"), () => DocOps.FlipLayer(Doc, true));
        Action(w, "flipv", Loc.T("main.flip_v"), () => DocOps.FlipLayer(Doc, false));
        Action(w, "rotcw", Loc.T("main.rotate90"), () => DocOps.RotateLayer(Doc, 90));
        Action(w, "center", Loc.T("panel.center"), () => DocOps.CenterLayer(Doc));
        Action(w, "fit", Loc.T("main.fit_canvas"), () => DocOps.FitLayer(Doc, false));
        Action(w, "reset", Loc.T("main.reset"), () => DocOps.ResetLayer(Doc));
        Wide("nobg", Loc.T("ai.bg_tool"), RemoveBackground);
        Wide("trash", Loc.T("panel.delete_layer"), DeleteLayer);
    }

    // ================= canvas / crop =================

    void CanvasPanel()
    {
        PTitle(Loc.T("top.canvas"));
        Head(Loc.T("main.crop"), 0);
        var ratios = new (string n, float r)[] { (Loc.T("panel.ratio_free"), 0), ("1:1", 1), ("4:5", 0.8f), ("3:2", 1.5f), ("16:9", 16 / 9f), ("9:16", 9 / 16f) };
        int rsel = Array.FindIndex(ratios, r => Math.Abs(r.r - TCanvas.Ratio) < 0.001f);
        P(U.Chips(ratios.Select(r => r.n).ToArray(), Math.Max(0, rsel), i => { if (View.Tool != TCanvas) SelectTool(TCanvas); TCanvas.Propose(ratios[i].r); }));
        P(new TextBlock { Text = Loc.T("panel.crop_help"), Foreground = U.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        Divider();
        Head(Loc.T("panel.resize_canvas"));
        SizeFields(out var wBox, out var hBox, out Func<bool> lockOn);
        var lockBox = new CheckBox { Content = Loc.T("panel.keep_ratio"), IsChecked = true, Margin = new Thickness(0, 10, 0, 0), Foreground = U.Ink };
        P(lockBox);
        var resample = new CheckBox { Content = Loc.T("panel.resample"), IsChecked = Settings.Resample, Margin = new Thickness(0, 8, 0, 0), Foreground = U.Ink };
        resample.Checked += (s, e) => Settings.Resample = true; resample.Unchecked += (s, e) => Settings.Resample = false;
        P(resample);
        lockRatio = () => lockBox.IsChecked == true;
        Wide("check", Loc.T("panel.apply"), () =>
        {
            if (TCanvas.Pending != null) { TCanvas.ApplyPending(); return; } // pending crop frame: crop
            if (!int.TryParse(wBox.Text, out var w) || !int.TryParse(hBox.Text, out var h) || w < 1 || h < 1 || w > 30000 || h > 30000) { Toast(Loc.T("panel.invalid_size")); return; }
            if (Settings.Resample) DocOps.Resample(Doc, w, h);
            else DocOps.ResizeCanvas(Doc, w, h, MathF.Round((w - Doc.W) / 2f), MathF.Round((h - Doc.H) / 2f), Loc.T("panel.undo_canvas_size"));
            View.Fit();
        }, true);
        Head(Loc.T("panel.rotate_flip"));
        var t = Tiles();
        Action(t, "rotccw", Loc.T("panel.rot_left"), () => { DocOps.RotateCanvas(Doc, false); View.Fit(); });
        Action(t, "rotcw", Loc.T("panel.rot_right"), () => { DocOps.RotateCanvas(Doc, true); View.Fit(); });
        Action(t, "fliph", Loc.T("main.flip_h"), () => DocOps.FlipCanvas(Doc, true));
        Action(t, "flipv", Loc.T("main.flip_v"), () => DocOps.FlipCanvas(Doc, false));
        Action(t, "trim", Loc.T("panel.trim"), () => { if (DocOps.TrimToContent(Doc)) View.Fit(); else Toast(Loc.T("panel.nothing_to_trim")); });
    }

    Func<bool> lockRatio = () => true;

    void SizeFields(out TextBox wBox, out TextBox hBox, out Func<bool> lockOn)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) }); g.ColumnDefinitions.Add(new ColumnDefinition());
        var wb = new TextBox { Text = Doc.W.ToString() };
        var hb = new TextBox { Text = Doc.H.ToString() };
        var lw = new StackPanel(); lw.Children.Add(new TextBlock { Text = Loc.T("panel.width"), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }); lw.Children.Add(wb);
        var lh = new StackPanel(); lh.Children.Add(new TextBlock { Text = Loc.T("panel.height"), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }); lh.Children.Add(hb);
        Grid.SetColumn(lh, 2);
        g.Children.Add(lw); g.Children.Add(lh);
        P(g);
        float ratio = Doc.W / (float)Doc.H; bool sync = false;
        wb.TextChanged += (s, e) => { if (sync || !lockRatio() || !int.TryParse(wb.Text, out var w)) return; sync = true; hb.Text = Math.Max(1, (int)Math.Round(w / ratio)).ToString(); sync = false; };
        hb.TextChanged += (s, e) => { if (sync || !lockRatio() || !int.TryParse(hb.Text, out var h)) return; sync = true; wb.Text = Math.Max(1, (int)Math.Round(h * ratio)).ToString(); sync = false; };
        canvasDragUpdate = (w, h) => { sync = true; wb.Text = w.ToString(); hb.Text = h.ToString(); sync = false; };
        wBox = wb; hBox = hb; lockOn = lockRatio;
    }

    void CropPanel()
    {
        PTitle(Loc.T("main.crop"));
        P(new TextBlock { Text = Loc.T("panel.drag_handles"), Foreground = U.Sub, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        Head(Loc.T("panel.ratio"));
        var ratios = new (string n, float r)[] { (Loc.T("panel.ratio_free"), 0), ("1:1", 1), ("4:5", 0.8f), ("3:2", 1.5f), ("16:9", 16 / 9f), ("9:16", 9 / 16f) };
        int sel = Array.FindIndex(ratios, r => Math.Abs(r.r - TCanvas.Ratio) < 0.001f);
        P(U.Chips(ratios.Select(r => r.n).ToArray(), Math.Max(0, sel), i => { if (View.Tool != TCanvas) SelectTool(TCanvas); TCanvas.Propose(ratios[i].r); }));
        Head(Loc.T("panel.size"));
        SizeFields(out _, out _, out _);
        Wide("trim", Loc.T("panel.trim"), () => { if (DocOps.TrimToContent(Doc)) View.Fit(); else Toast(Loc.T("panel.nothing_to_trim")); });
    }

    void CropToRatio(float r)
    {
        int w = Doc.W, h = Doc.H;
        int nw = w, nh = (int)Math.Round(w / r);
        if (nh > h) { nh = h; nw = (int)Math.Round(h * r); }
        if (nw == w && nh == h) return;
        float ox = MathF.Round((w - nw) / 2f), oy = MathF.Round((h - nh) / 2f);
        DocOps.ResizeCanvas(Doc, nw, nh, -ox, -oy, Loc.T("panel.undo_crop_ratio"));
        View.ShiftView(ox, oy);
        EnsureCanvasVisible();
    }

    /// <summary>Transparent canvas: hides/shows the background layer (adds a white background if there is none).</summary>
    internal void TestTransparent(bool on) => SetTransparent(on);
    /// <summary>Syncs the "Transparent" toggle on the layer card with the document.</summary>
    void SyncTransToggle() { if (TransToggle != null && Doc != null) TransToggle.IsChecked = Doc.Transparent; }

    void SetTransparent(bool on)
    {
        if (Doc.Transparent == on) { SyncTransToggle(); return; }
        // if an old document has a white "Background" layer, hide/show it too
        var bg = Doc.Layers.FirstOrDefault(l => l.IsBackground && l.Visible == on);
        DocOps.SetProp(Doc, on ? Loc.T("panel.undo_transparent_on") : Loc.T("panel.undo_transparent_off"), () => { Doc.Transparent = on; });
    }

    // ================= collage =================

    void CollagePanel()
    {
        PTitle(Loc.T("top.collage"));
        var col = Doc.Collage;
        Head(Loc.T("panel.template"), 0);
        var w = Tiles(); var grp = new List<ToggleButton>();
        for (int i = 0; i < Collage.Templates.Length; i++)
        {
            int k = i;
            var tb = new ToggleButton { Style = U.S("ToolTile"), Content = TemplateIcon(i, 26), IsChecked = col != null && col.Template == i, ToolTip = Loc.F("panel.photos_n", Collage.Templates[i].Length) };
            tb.Click += (s, e) => { foreach (var o in grp) o.IsChecked = o == tb; ChooseTemplate(k); };
            grp.Add(tb); w.Children.Add(tb);
        }
        if (col == null) return;
        Wide("image", Loc.T("panel.add_photos"), () => PickCollagePhotos(-1), true);
        SliderRow(Loc.T("panel.gap"), 0, 120, col.Gap, v => $"{Math.Round(v)}px", Num, v => CollageLive(c => c.Gap = (float)Math.Round(v)));
        SliderRow(Loc.T("panel.corner_radius"), 0, 200, col.Radius, v => $"{Math.Round(v)}px", Num, v => CollageLive(c => c.Radius = (float)Math.Round(v)));
        PhotoSection(col);
        Head(Loc.T("panel.background"));
        var bw = Tiles();
        bool fixedBg = false;
        foreach (var h in CollageBgs)
        {
            var c = SKColor.Parse(h);
            bool on = col.Bg == c;
            fixedBg |= on;
            var b = new Border { Width = 30, Height = 30, Margin = new Thickness(0, 0, 6, 6), Cursor = U.Click, Background = U.B(h), BorderBrush = on ? U.Accent : U.Line, BorderThickness = new Thickness(on ? 3 : 1) };
            b.MouseLeftButtonUp += (s, e) => { CollageOps.Change(Doc, Loc.T("panel.undo_collage_bg"), () => Doc.Collage.Bg = c); BuildOptions(); };
            bw.Children.Add(b);
        }
        // pick your own color: the app's color picker; the swatch shows the custom color while it is in use
        var own = new Border
        {
            Width = 30, Height = 30, Margin = new Thickness(0, 0, 6, 6), Cursor = U.Click, ToolTip = Loc.T("panel.collage_bg_custom"),
            Background = fixedBg ? U.BtnBg : new SolidColorBrush(WColor.FromRgb(col.Bg.Red, col.Bg.Green, col.Bg.Blue)),
            BorderBrush = fixedBg ? U.Line : U.Accent, BorderThickness = new Thickness(fixedBg ? 1 : 3)
        };
        var plus = Icons.Get("plus", 16);
        if (fixedBg) own.Child = new ContentControl { Content = plus, Foreground = U.Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsHitTestVisible = false };
        own.MouseLeftButtonUp += (s, e) => OpenCollageColor(own);
        bw.Children.Add(own);
        Head(Loc.T("panel.size"));
        var sizes = new (string n, int w, int h)[] { (Loc.T("panel.square"), 2000, 2000), ("4:5", 1600, 2000), ("3:2", 2400, 1600), ("9:16", 1080, 1920) };
        int cur = Array.FindIndex(sizes, s => s.w == Doc.W && s.h == Doc.H);
        bool free = collageFreeSize || cur < 0;
        var names = sizes.Select(s => s.n).Append(Loc.T("panel.ratio_free")).ToArray();
        P(U.Chips(names, free ? sizes.Length : cur, i =>
        {
            if (i == sizes.Length) { collageFreeSize = true; BuildOptions(); return; }
            collageFreeSize = false;
            var (_, sw, sh) = sizes[i];
            CollageOps.Change(Doc, Loc.T("panel.undo_collage_size"), () => { Doc.W = sw; Doc.H = sh; });
            View.Fit(); BuildOptions();
        }));
        if (free) CollageFreeSize();
    }

    bool collageFreeSize;
    ColorPopup collageColorPop;

    /// <summary>Custom collage background: live while picking, one undo step.</summary>
    void OpenCollageColor(UIElement target)
    {
        if (Doc.Collage == null) return;
        collageColorPop ??= new ColorPopup();
        collageColorPop.Changed -= CollageColorChanged; collageColorPop.Changed += CollageColorChanged;
        collageColorPop.Closed -= CollageColorClosed; collageColorPop.Closed += CollageColorClosed;
        collageColorPop.Open(target, Doc.Collage.Bg);
    }

    void CollageColorChanged(SKColor c) => SetCollageBg(c);
    void CollageColorClosed(SKColor c) { CollageLiveCommit(null, EventArgs.Empty); BuildOptions(); }

    /// <summary>Sets the collage background (a live change: becomes one undo step).</summary>
    internal void SetCollageBg(SKColor c) { if (Doc.Collage != null && Doc.Collage.Bg != c) CollageLive(col => col.Bg = c.WithAlpha(255)); }

    // test hooks (Tests\StepsD.cs)
    internal void TestCollageFree(bool on) { collageFreeSize = on; BuildOptions(); }
    internal void TestCollageBg(SKColor c) { SetCollageBg(c); CollageLiveCommit(null, EventArgs.Empty); BuildOptions(); }

    /// <summary>"Free" collage size: width / height fields + apply.</summary>
    void CollageFreeSize()
    {
        var g = new Grid { Margin = new Thickness(0, 4, 8, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) }); g.ColumnDefinitions.Add(new ColumnDefinition());
        var wb = new TextBox { Text = Doc.W.ToString() };
        var hb = new TextBox { Text = Doc.H.ToString() };
        var lw = Labeled(Loc.T("panel.width"), wb);
        var lh = Labeled(Loc.T("panel.height"), hb);
        Grid.SetColumn(lh, 2);
        g.Children.Add(lw); g.Children.Add(lh);
        P(g);
        void Apply()
        {
            if (!int.TryParse(wb.Text.Trim(), out var w) || !int.TryParse(hb.Text.Trim(), out var h) || w < 100 || h < 100 || w > 10000 || h > 10000) { Toast(Loc.F("panel.collage_size_range", 100, 10000)); return; }
            ApplyCollageSize(w, h);
        }
        foreach (var tb in new[] { wb, hb }) tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        var b = Wide("check", Loc.T("panel.apply"), Apply, true);
        b.Margin = new Thickness(0, 10, 8, 0);
    }

    /// <summary>Changes the collage's size (an undo step); the cells keep their layout.</summary>
    internal void ApplyCollageSize(int w, int h)
    {
        if (Doc.Collage == null || (w == Doc.W && h == Doc.H)) return;
        CollageOps.Change(Doc, Loc.T("panel.undo_collage_size"), () => { Doc.W = w; Doc.H = h; });
        View.Fit(); BuildOptions();
    }

    /// <summary>The selected cell's photo: zoom and rotation (also with the handles on the canvas), reset.</summary>
    void PhotoSection(Collage col)
    {
        var c = TCollage.SelCell;
        if (c == null) return;
        Head(Loc.T("panel.collage_photo"));
        SliderRow(Loc.T("panel.collage_zoom"), 100, 600, c.Zoom * 100, v => Loc.F("main.percent", Math.Round(v)), Num, v => CollageLive(_ => c.Zoom = (float)(v / 100)));
        SliderRow(Loc.T("panel.collage_rotation"), -180, 180, c.Rot, v => $"{Math.Round(v)}°", s => Num(s.Replace("-", "")) is double d ? (s.TrimStart().StartsWith("-") ? -d : d) : null, v => CollageLive(_ => c.Rot = CollageTool.NormDeg((float)Math.Round(v))));
        var w = Tiles(); w.Margin = new Thickness(0, 10, 0, 0);
        Action(w, "rotccw", Loc.T("panel.rot_left"), () => { TCollage.SetPhoto(Loc.T("tool.collage_rotate"), x => x.Rot = CollageTool.NormDeg(x.Rot - 90)); BuildOptions(); });
        Action(w, "rotcw", Loc.T("panel.rot_right"), () => { TCollage.SetPhoto(Loc.T("tool.collage_rotate"), x => x.Rot = CollageTool.NormDeg(x.Rot + 90)); BuildOptions(); });
        var reset = new Button { Style = U.S("FlatBtn"), Content = U.IconText("reset", Loc.T("panel.collage_reset_photo"), 16), Padding = new Thickness(10, 5, 12, 5), Height = 42, Margin = new Thickness(4, 0, 0, 5), VerticalAlignment = VerticalAlignment.Top };
        reset.Click += (s, e) => { TCollage.SetPhoto(Loc.T("panel.collage_reset_photo"), x => { x.Zoom = 1; x.Pan = default; x.Rot = 0; }); BuildOptions(); };
        w.Children.Add(reset);
        P(new TextBlock { Text = Loc.T("panel.collage_photo_help"), Foreground = U.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 8, 0) });
    }

    FrameworkElement TemplateIcon(int t, double size)
    {
        var c = new Canvas { Width = size, Height = size };
        foreach (var n in Collage.Templates[t])
        {
            var r = new Rectangle { Width = Math.Max(2, n.Width * size - 2.5), Height = Math.Max(2, n.Height * size - 2.5), RadiusX = 1.5, RadiusY = 1.5 };
#if MAC
            WpfExtensions.FollowInk(r, Shape.FillProperty);
#else
            r.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
#endif
            Canvas.SetLeft(r, n.Left * size + 1.25); Canvas.SetTop(r, n.Top * size + 1.25);
            c.Children.Add(r);
        }
        return c;
    }

    // ================= colors (at the bottom of the panel) =================

    TextBlock curHex;
    Border curColor2;
    bool colorTarget2;

#if MAC
    // everything to click is at least 28 x 28
    const double DotSize = 28, DotGap = 2, PairW = 74;
    static readonly Thickness SwapPlace = new(45, -6, 0, 0);
#else
    const double DotSize = 24, DotGap = 3.5, PairW = 66;
    static readonly Thickness SwapPlace = new(34, -4, 0, 0);
#endif

    void BuildColorArea()
    {
        ColorArea.Children.Clear();
        palette.Clear();
        ColorArea.Children.Add(new Border { Height = 1, Background = U.Line, Margin = new Thickness(0, 0, 0, 14) });

        // current color: large ringed circle + hex code + eyedropper + custom color
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        // two colors: primary in front (left button), secondary behind (right button)
        var ring = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Brushes.White, Padding = new Thickness(3), Cursor = U.Click, ToolTip = Loc.T("panel.color1_tip"),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.2 } };
        curColor = new Border { CornerRadius = new CornerRadius(19) };
        ring.Child = curColor;
        ring.MouseLeftButtonUp += (s, e) => { colorTarget2 = false; OpenColorPopup(ring); e.Handled = true; };
        var ring2 = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Brushes.White, Padding = new Thickness(3), Cursor = U.Click, ToolTip = Loc.T("panel.color2_tip"),
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.2 }, Margin = new Thickness(30, 22, 0, 0) };
        curColor2 = new Border { CornerRadius = new CornerRadius(14) };
        ring2.Child = curColor2;
        ring2.MouseLeftButtonUp += (s, e) => { colorTarget2 = true; OpenColorPopup(ring2); e.Handled = true; };
        var swap = new Button { Style = U.S("IconBtn"), Content = Icons.Get("swap", 13), Padding = new Thickness(3), ToolTip = Loc.T("panel.swap_tip"), Margin = SwapPlace, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        swap.Click += (s, e) => SwapColors();
        var pair = new Grid { Width = PairW, Height = 58 };
        pair.Children.Add(ring2); pair.Children.Add(new Border { Child = ring, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
        pair.Children.Add(swap);
        var plus = RoundBtn("plus", Loc.T("panel.custom_color"), () => { colorTarget2 = false; OpenColorPopup(ring); });
        var pick = RoundBtn("pipette", Loc.T("panel.pick_tip"), () => SelectTool(TPick));
        DockPanel.SetDock(plus, Dock.Right); DockPanel.SetDock(pick, Dock.Right);
        top.Children.Add(plus); top.Children.Add(pick);
        top.Children.Add(pair);
        curHex = new TextBlock { FontSize = 13, Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontFamily = new FontFamily("Consolas, Menlo") };
        top.Children.Add(curHex);
        ColorArea.Children.Add(top);

        Border Dot(SKColor c)
        {
            var b = new Border
            {
                Width = DotSize, Height = DotSize, CornerRadius = new CornerRadius(DotSize / 2), Margin = new Thickness(DotGap),
                Background = new SolidColorBrush(WColor.FromRgb(c.Red, c.Green, c.Blue)),
                Cursor = U.Click, ToolTip = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}"
            };
            b.MouseLeftButtonUp += (s, e) => SetColor(c);
            b.MouseRightButtonUp += (s, e) => { SetColor2(c); e.Handled = true; };
            b.ToolTip = Loc.F("panel.dot_tip", $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}");
            palette.Add((b, c));
            return b;
        }
        var grid = new UniformGrid { Columns = 8, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var h in Palette) grid.Children.Add(Dot(SKColor.Parse(h)));
        ColorArea.Children.Add(grid);
        if (Settings.Custom.Count > 0)
        {
            var cg = new UniformGrid { Columns = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), ToolTip = Loc.T("panel.recent_colors") };
            foreach (var h in Settings.Custom.Take(8)) if (SKColor.TryParse(h, out var c)) cg.Children.Add(Dot(c));
            ColorArea.Children.Add(new Border { Height = 1, Background = U.Line, Margin = new Thickness(24, 6, 24, 2), Opacity = 0.7 });
            ColorArea.Children.Add(cg);
        }
        UpdateColorUi();
    }

    Button RoundBtn(string icon, string tip, Action a)
    {
        var b = new Button { Style = U.S("IconBtn"), Content = Icons.Get(icon, 17), ToolTip = tip, Width = 36, Height = 36, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (s, e) => a();
        return b;
    }

    void UpdateColorUi()
    {
        if (curColor == null) return;
        var c = Color1;
        curColor.Background = new SolidColorBrush(WColor.FromRgb(c.Red, c.Green, c.Blue));
        if (curColor2 != null) curColor2.Background = new SolidColorBrush(WColor.FromRgb(Color2.Red, Color2.Green, Color2.Blue));
        if (curHex != null) curHex.Text = $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
        foreach (var (b, sc) in palette)
        {
            bool on = sc.Red == c.Red && sc.Green == c.Green && sc.Blue == c.Blue;
            bool light = sc.Red + sc.Green + sc.Blue > 690;
#if MAC
            light |= Painter.Theme.Current.Dark && sc.Red + sc.Green + sc.Blue < 130; // nearly black on a dark panel needs an edge as well
#endif
            b.BorderThickness = new Thickness(on ? 2.5 : light ? 1 : 0);
            b.BorderBrush = on ? U.Accent : light ? U.Line : null;
            b.Width = b.Height = on ? DotSize + 2 : DotSize;
            b.Margin = new Thickness(on ? DotGap - 1 : DotGap);
            b.CornerRadius = new CornerRadius((on ? DotSize + 2 : DotSize) / 2);
        }
    }
}
