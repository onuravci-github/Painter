using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Semi-transparent layer list floating over the canvas. Behind each row is a bar filled up to the layer's opacity:
/// drag a row sideways → opacity; drag up/down → the row lifts, follows the mouse and the others make room;
/// click → select, Ctrl/Shift+click → multi-select; double-click → rename. The paper row sits at the bottom.
/// </summary>
public partial class MainWindow
{
    readonly Dictionary<Layer, (int ver, SKBitmap bmp, BitmapSource src, int w, int h)> thumbs = new();
    readonly DispatcherTimer thumbTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    static Brush checkerBrush;

    const double RowH = 46, RowGap = 3, RowStep = RowH + RowGap;
    const double LiftScale = 0.02, Rubber = 5;
    static Brush IconInk => (Brush)Application.Current.Resources["C.Icon"];

    /// <summary>Parts and animation state of one row in the list. Rows are built once per layer, then reused.</summary>
    sealed class RowUI
    {
        public Layer L;
        /// <summary>The row that stands for all 3D objects lying together (one scene): its objects from the top; L is the lowest. Null: an ordinary row.</summary>
        public List<Layer> Group;
        public int Index;               // position in the list from the top (0 = topmost layer)
        public Border Row, Bar, Thumb;
        public Image Img;
        public StackPanel Names;
        public TextBlock Name, Sub;
        public Button Eye, Trash;
        public readonly TranslateTransform T = new();
        public readonly ScaleTransform S = new();
        public DropShadowEffect Shadow;
        public double Cur, Tgt, Tau = 0.04, Lift, LiftTgt;
        public bool Exact, Hover, Lifted;
        public FrameworkElement Open; public long ThumbV; public SKBitmap ThumbBmp; public BitmapSource Pic; // group row
    }

    sealed class LayerDrag
    {
        public RowUI Grab;
        public List<RowUI> D, O;     // the dragged block and the remaining rows (in list order)
        public double GrabOff;       // mouse y − block top
        public double StartY, LastY;
        public int K;                // which gap within O the block will drop into
        public bool Scattered;       // whether the selected rows were non-contiguous
    }

    readonly List<RowUI> rows = new();
    readonly Dictionary<Layer, RowUI> rowOf = new(), groupOf = new();
    bool objectsOpen;                    // the single objects are listed below their row
    readonly HashSet<Layer> layerSel = new();
    Layer selPrimary, selAnchor;
    LayerDrag ldrag;
    double? testDragY;
    bool animOn;
    TimeSpan animLast;
    int extGap = -1;
    Grid gapPh;
    TextBlock layerCount;
    Border paperRow, paperSwatch;
    TextBlock paperName, paperSub;
    Button paperEye;
    static string PaperTip => Loc.T("layers.paper_tip");

    // to restore the multi-selection after undo / redo: step id → (selection before, selection after)
    readonly ConditionalWeakTable<UndoStack, Dictionary<long, (HashSet<Layer> a, HashSet<Layer> b)>> selHist = new();
    UndoStack hookedUndo;
    long seenUndoId;

    void BuildLayerChrome()
    {
        thumbTimer.Tick += (s, e) => { thumbTimer.Stop(); UpdateThumbs(); };
        layerCount = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Icons.Get("layers", 18));
        head.Children.Add(layerCount);
        LayerHeadIcon.Content = head;
        foreach (var (icon, tip, a) in new (string, string, Action)[]
        {
            ("plus", Loc.T("layers.new_tip"), () => DocOps.AddLayer(Doc)),
            ("image", Loc.T("layers.add_image_tip"), AddImageDialog),
            ("copy", Loc.T("layers.duplicate_tip"), DuplicateSelected),
            ("merge", Loc.T("layers.merge_tip"), MergeSelected),
            ("trash", Loc.T("layers.delete_selected_tip"), DeleteLayer),
        })
        {
            var b = icon == "merge"
                ? new Button { Style = U.S("IconBtn"), Content = MergeGlyph(16), ToolTip = tip }
                : U.IconBtn(icon, tip, a, 16);
            if (icon == "merge") b.Click += (s, e) => a();
            b.Padding = new Thickness(5);
            LayerHeadBtns.Children.Add(b);
        }
        // keep a lifted row's scale/shadow from being clipped at the edge of the scroll area
        LayerList.Margin = new Thickness(3, 6, 3, 8);
        LayerList.Background = Brushes.Transparent; // so the gaps between rows also accept drag-and-drop
        // image dragged from Explorer: a gap opens between rows; on drop it goes in there as a layer
        LayerList.PreviewDragOver += (s, e) =>
        {
            if (ldrag != null || !e.Data.GetDataPresent(DataFormats.FileDrop) || rows.Count == 0) return;
            SetExtGap(GapAt(e.GetPosition(LayerList).Y));
        };
        LayerList.PreviewDragLeave += (s, e) =>
        {
            var p = e.GetPosition(LayerList);
            if (p.X < 0 || p.Y < 0 || p.X >= LayerList.ActualWidth || p.Y >= LayerList.ActualHeight) SetExtGap(-1);
        };
        LayerList.PreviewDrop += (s, e) =>
        {
            int k = extGap;
            SetExtGap(-1);
            // the new layer is inserted above the active layer: make the layer below the gap active
            if (k >= 0 && k < rows.Count && e.Data.GetDataPresent(DataFormats.FileDrop)) DocOps.SetActive(Doc, rows[k].Group?[0] ?? rows[k].L);
        };
        BuildPaperRow();
        CanvasHost.SizeChanged += (s, e) => LayersCard.MaxHeight = Math.Max(160, CanvasHost.ActualHeight - 24);
        UpdateLayersBg();
    }

    /// <summary>"Merge" icon: arrows from above and below meet in a single layer (so it isn't confused with the download/save arrow).</summary>
    static FrameworkElement MergeGlyph(double size)
    {
        var p = new System.Windows.Shapes.Path
        {
            Data = mergeGeo, StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 24, Height = 24, Stretch = Stretch.None
        };
#if MAC
        WpfExtensions.FollowInk(p, Shape.StrokeProperty);
#else
        p.SetBinding(Shape.StrokeProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1),
            FallbackValue = IconInk
        });
#endif
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { p } } };
    }

    static readonly Geometry mergeGeo = MakeMergeGeo();
    static Geometry MakeMergeGeo()
    {
        var g = Geometry.Parse(
            "M12,8 L21.5,12 L12,16 L2.5,12 Z " +
            "M12,1.5 V5.8 M9.2,3.4 L12,6.2 L14.8,3.4 M12,22.5 V18.2 M9.2,20.6 L12,17.8 L14.8,20.6");
        g.Freeze();
        return g;
    }

    void UpdateLayersBg()
    {
        var c = (Painter.Theme.Current.B("Card") as SolidColorBrush)?.Color ?? Colors.White;
        LayersCard.Background = new SolidColorBrush(WColor.FromArgb(222, c.R, c.G, c.B));
    }

    static Brush Checker()
    {
        checkerBrush ??= U.CheckerBrush(10, "#E4E6EA");
        return checkerBrush;
    }

    BitmapSource Thumb(Layer L)
    {
        if (thumbs.TryGetValue(L, out var t) && t.ver == L.Version && t.w == Doc.W && t.h == Doc.H) return t.src;
        var bmp = L.Obj3D != null ? Painter.Render.ObjectsThumb(new List<Layer> { L }, 88, 68) : Painter.Render.Thumb(Doc, L, 88, 64);
        var src = Pix.ToBitmapSource(bmp);
        if (thumbs.TryGetValue(L, out var old)) old.bmp?.Dispose();
        thumbs[L] = (L.Version, bmp, src, Doc.W, Doc.H);
        return src;
    }

    void ScheduleThumbs() { if (!thumbTimer.IsEnabled) thumbTimer.Start(); }

    void UpdateThumbs()
    {
        foreach (var r in rows)
            if (r.Group != null) r.Img.Source = GroupThumb(r); else if (!thumbs.TryGetValue(r.L, out var t) || t.ver != r.L.Version || t.w != Doc.W || t.h != Doc.H) r.Img.Source = Thumb(r.L);
    }

    // ================= selection =================

    List<Layer> SelectedLayers() => Doc.Layers.Where(layerSel.Contains).ToList();

    /// <summary>A row button applies to the whole selection if its layer is selected, otherwise only to that layer.</summary>
    List<Layer> Targets(Layer L) => layerSel.Contains(L) ? SelectedLayers() : new List<Layer> { L };

    /// <summary>Whether the layers are adjacent in the document (no unselected layer between them).</summary>
    bool Contiguous(IEnumerable<Layer> ls)
    {
        var idx = ls.Select(l => Doc.Layers.IndexOf(l)).Where(i => i >= 0).OrderBy(i => i).ToList();
        return idx.Count == 0 || idx[^1] - idx[0] == idx.Count - 1;
    }

    void ClickLayer(Layer L, bool ctrl, bool shift)
    {
        if (shift)
        {
            var a = selAnchor != null && Doc.Layers.Contains(selAnchor) ? selAnchor : Doc.Active;
            int i0 = Doc.Layers.IndexOf(a), i1 = Doc.Layers.IndexOf(L);
            if (!ctrl) layerSel.Clear();
            for (int i = Math.Min(i0, i1); i <= Math.Max(i0, i1); i++) layerSel.Add(Doc.Layers[i]);
            SetPrimary(L);
            return;
        }
        if (ctrl)
        {
            if (layerSel.Contains(L))
            {
                if (layerSel.Count == 1) return;
                layerSel.Remove(L);
                selAnchor = L;
                SetPrimary(Doc.Active == L ? Doc.Layers.Last(layerSel.Contains) : Doc.Active);
            }
            else { layerSel.Add(L); selAnchor = L; SetPrimary(L); }
            return;
        }
        layerSel.Clear(); layerSel.Add(L); selAnchor = L;
        SetPrimary(L);
    }

    void SetPrimary(Layer L)
    {
        selPrimary = L;
        if (Doc.Active != L) { DocOps.SetActive(Doc, L); if (View.V3.Visible) View.V3.Choose(); }
        else RefreshLayers();
    }

    // ---- store the selection together with the undo steps ----

    void HookSelHist()
    {
        if (Doc.Undo == hookedUndo) return;
        if (hookedUndo != null) hookedUndo.Changed -= OnLayerSelUndo;
        hookedUndo = Doc.Undo;
        hookedUndo.Changed += OnLayerSelUndo;
        seenUndoId = hookedUndo.CurrentId;
    }

    void OnLayerSelUndo()
    {
        if (Doc == null || Doc.Undo != hookedUndo) return;
        long cur = hookedUndo.CurrentId, last = seenUndoId;
        seenUndoId = cur;
        if (cur == last || !selHist.TryGetValue(hookedUndo, out var h)) return;
        HashSet<Layer> want = null;
        if (cur > last && h.TryGetValue(cur, out var redo)) want = redo.b;        // redo
        else if (cur < last && h.TryGetValue(last, out var undo)) want = undo.a;  // undo
        if (want == null) return;
        var s = want.Where(Doc.Layers.Contains).ToList();
        if (!s.Contains(Doc.Active)) return;
        layerSel.Clear(); foreach (var x in s) layerSel.Add(x);
        selPrimary = selAnchor = Doc.Active;
        RefreshLayers();
    }

    /// <summary>Attaches the previous and current selection to the undo step of the operation just performed.</summary>
    void RememberSel(long idBefore, HashSet<Layer> selBefore)
    {
        long id = Doc.Undo.CurrentId;
        if (id == idBefore) return;
        selHist.GetOrCreateValue(Doc.Undo)[id] = (selBefore, new HashSet<Layer>(layerSel));
        seenUndoId = id;
    }

    /// <summary>Runs the operation and attaches the selection to its step so undo/redo also restores the selection.</summary>
    void WithSel(Action op)
    {
        long id0 = Doc.Undo.CurrentId;
        var s0 = new HashSet<Layer>(layerSel);
        op();
        RememberSel(id0, s0);
    }

    // ================= operations (each one is a single undo step) =================

    void DeleteLayer() => DeleteLayers(SelectedLayers());

    void DeleteLayers(List<Layer> ls)
    {
        if (ls.Count == 0) return;
        if (ls.Count >= Doc.Layers.Count)
        {
            Toast(Doc.Layers.Count <= 1 ? Loc.T("layers.cant_delete_last") : Loc.T("layers.cant_delete_all"));
            return;
        }
        WithSel(() => DocOps.DeleteLayers(Doc, ls));
    }

    void SetVisible(List<Layer> ls, bool v)
    {
        string what = ls.Count > 1
            ? Loc.F(v ? "layers.undo_show_n" : "layers.undo_hide_n", ls.Count)
            : Loc.T(v ? "layers.undo_show" : "layers.undo_hide");
        WithSel(() => DocOps.SetProp(Doc, what, () => { foreach (var x in ls) x.Visible = v; }));
    }

    void MergeSelected()
    {
        var ls = SelectedLayers();
        if (ls.Count < 2) { MergeDownActive(); return; }
        if (ls.Any(l => l.Obj3D != null)) { ls = ls.Where(l => l.Obj3D == null).ToList(); Toast(Loc.T("layers.objects_stay")); if (ls.Count < 2) return; }
        var vis = ls.Where(l => l.Visible).ToList();
        bool skippedHidden = vis.Count > 0 && vis.Count < ls.Count;
        if (skippedHidden)
        {
            if (vis.Count < 2) { Toast(Loc.T("layers.merge_need_two_visible")); return; }
            ls = vis;
        }
        bool scattered = !Contiguous(ls);
        Layer t = null;
        WithSel(() =>
        {
            t = DocOps.MergeLayers(Doc, ls);
            if (t != null) { layerSel.Clear(); layerSel.Add(t); selPrimary = selAnchor = t; RefreshLayers(); }
        });
        if (t == null) return;
        if (skippedHidden) Toast(Loc.T("layers.merge_hidden_skipped"));
        else if (scattered) Toast(Loc.T("layers.merge_scattered"));
    }

    void MergeDownActive()
    {
        var L = Doc.Active;
        int i = Doc.Layers.IndexOf(L);
        if (i <= 0) { Toast(Loc.T("layers.nothing_below")); return; }
        if (L.Obj3D != null || Doc.Layers[i - 1].Obj3D != null) { Toast(Loc.T("layers.objects_stay")); return; }
        if (!L.Visible || !Doc.Layers[i - 1].Visible) { Toast(Loc.T("layers.merge_hidden")); return; }
        WithSel(() => DocOps.MergeDown(Doc));
    }

    void DuplicateSelected()
    {
        WithSel(() =>
        {
            var copies = DocOps.DuplicateLayers(Doc, SelectedLayers());
            if (copies.Count == 0) return;
            layerSel.Clear();
            foreach (var c in copies) layerSel.Add(c);
            selPrimary = selAnchor = Doc.Active;
            RefreshLayers();
        });
    }

    // ================= list =================

    public void RefreshLayers()
    {
        if (Doc == null) return;
        HookSelHist();
        var live = new HashSet<Layer>(Doc.Layers);
        foreach (var k in thumbs.Keys.Where(k => !live.Contains(k)).ToList()) { thumbs[k].bmp?.Dispose(); thumbs.Remove(k); }
        layerSel.RemoveWhere(l => !live.Contains(l));
        if (Doc.Active != selPrimary || !layerSel.Contains(Doc.Active))
        {
            layerSel.Clear(); layerSel.Add(Doc.Active);
            selPrimary = selAnchor = Doc.Active;
        }
        layerCount.Text = layerSel.Count > 1 ? Loc.F("layers.n_selected", layerSel.Count) : "";
        UpdatePaperRow();

        // from the top; 3D objects that lie together share one row, the single ones are listed below it when it is open
        var items = new List<(Layer L, List<Layer> group)>();
        for (int i = Doc.Layers.Count - 1; i >= 0; i--)
        {
            if (Doc.Layers[i].Obj3D == null) { items.Add((Doc.Layers[i], null)); continue; }
            var g = new List<Layer>(); for (; i >= 0 && Doc.Layers[i].Obj3D != null; i--) g.Add(Doc.Layers[i]); i++;
            items.Add((g[^1], g)); if (objectsOpen) foreach (var o in g) items.Add((o, null));
        }
        int n = items.Count;
        bool same = rows.Count == n;
        for (int i = 0; same && i < n; i++) { same = rows[i].L == items[i].L && (rows[i].Group != null) == (items[i].group != null); if (same) rows[i].Group = items[i].group; }
        if (same)
        {
            foreach (var r in rows) UpdateRow(r);
            return;
        }

        // structure changed: reuse rows, build rows only for new layers (drop any drag in progress)
        if (ldrag != null)
        {
            var g = ldrag; ldrag = null; testDragY = null;
            foreach (var r in rows) { r.Exact = false; r.LiftTgt = 0; }
            if (g.Grab.Row.IsMouseCaptured) g.Grab.Row.ReleaseMouseCapture();
        }
        SetExtGap(-1);
        bool animate = rows.Count > 0 && LayersCard.IsVisible;
        var oldY = rows.ToDictionary(r => r, r => r.Index * RowStep + r.Cur);
        foreach (var k in rowOf.Keys.Where(k => !live.Contains(k)).ToList()) rowOf.Remove(k);
        foreach (var k in groupOf.Keys.Where(k => !live.Contains(k)).ToList()) groupOf.Remove(k);
        rows.Clear();
        bool moving = false;
        for (int i = 0; i < n; i++)
        {
            var (L, group) = items[i]; var had = group != null ? groupOf : rowOf;
            if (!had.TryGetValue(L, out var ui)) had[L] = ui = group != null ? MakeGroupRow(L, group, i) : MakeRow(L, i);
            else { ui.Index = i; ui.Group = group; UpdateRow(ui); }
            // FLIP: a row that changed place slides from its old visible position into its new one
            if (animate && oldY.TryGetValue(ui, out var y0) && Math.Abs(y0 - i * RowStep) < RowStep * 12) { ui.Cur = y0 - i * RowStep; ui.Tau = 0.045; }
            else ui.Cur = 0;
            ui.Tgt = 0; ui.LiftTgt = 0; ui.Exact = false;
            if (!animate && ui.Lifted) { ui.Lift = 0; UnliftRow(ui); }
            if (Math.Abs(ui.Cur) > 0.3 || Math.Abs(ui.Lift) > 0.01) moving = true;
            ApplyAnim(ui);
            rows.Add(ui);
        }
        bool order = LayerList.Children.Count == n;
        for (int i = 0; order && i < n; i++) order = LayerList.Children[i] == rows[i].Row;
        if (!order)
        {
            LayerList.Children.Clear();
            foreach (var r in rows) LayerList.Children.Add(r.Row);
        }
        if (moving) StartAnim();
    }

    /// <summary>The row of all 3D objects: a click opens and closes the list of the single ones, dragging moves them all in front of or behind the pictures.</summary>
    RowUI MakeGroupRow(Layer L, List<Layer> group, int index)
    {
        var ui = new RowUI { L = L, Group = group, Index = index };
        var row = new Border { CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, RowGap), Height = RowH, BorderThickness = new Thickness(1.2), BorderBrush = Brushes.Transparent, Cursor = U.Click, ClipToBounds = true, RenderTransformOrigin = U.Rel(0.5, 0.5), ToolTip = Loc.T("layers.objects_tip") };
        ToolTipService.SetInitialShowDelay(row, 900); var tg = new TransformGroup(); tg.Children.Add(ui.S); tg.Children.Add(ui.T); row.RenderTransform = tg; ui.Row = row;
        ui.Bar = new Border(); var content = new Grid { Margin = new Thickness(4, 0, 1, 0) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) }); content.ColumnDefinitions.Add(new ColumnDefinition()); for (int i = 0; i < 3; i++) content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ui.Img = new Image { Stretch = Stretch.Uniform }; RenderOptions.SetBitmapScalingMode(ui.Img, BitmapScalingMode.HighQuality);
        ui.Thumb = new Border { Width = 44, Height = 34, CornerRadius = new CornerRadius(5), Child = ui.Img, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1) }; content.Children.Add(ui.Thumb);
        ui.Name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Text = Loc.T("layers.objects") }; ui.Sub = new TextBlock { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        ui.Names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) }; ui.Names.Children.Add(ui.Name); ui.Names.Children.Add(ui.Sub); Grid.SetColumn(ui.Names, 1); content.Children.Add(ui.Names);
        ui.Open = Icons.Get("chevron", 14); ui.Open.Margin = new Thickness(2, 0, 4, 0); ui.Open.VerticalAlignment = VerticalAlignment.Center; ui.Open.RenderTransformOrigin = U.Rel(0.5, 0.5); Grid.SetColumn(ui.Open, 2); content.Children.Add(ui.Open);
        ui.Trash = U.IconBtn("trash", Loc.T("layers.delete"), () => DeleteLayers(ui.Group.ToList()), 15); ui.Trash.Padding = new Thickness(5); Grid.SetColumn(ui.Trash, 3); content.Children.Add(ui.Trash);
        ui.Eye = U.IconBtn("eye", Loc.T("layers.hide"), () => SetVisible(ui.Group.ToList(), !ui.Group.Any(x => x.Visible)), 16); ui.Eye.Padding = new Thickness(5); Grid.SetColumn(ui.Eye, 4); content.Children.Add(ui.Eye);
        row.Child = content; row.MouseEnter += (s, e) => { if (ldrag != null) return; ui.Hover = true; UpdateRow(ui); }; row.MouseLeave += (s, e) => { if (ldrag != null || row.IsMouseCaptured) return; ui.Hover = false; UpdateRow(ui); };
        Point down = default; bool held = false;
        row.MouseLeftButtonDown += (s, e) => { if (ldrag == null) FinishAnimNow(); down = e.GetPosition(row); held = true; row.CaptureMouse(); e.Handled = true; };
        row.MouseMove += (s, e) => { if (!held || ldrag != null) return; if (e.LeftButton != MouseButtonState.Pressed) { held = false; return; } double dy = e.GetPosition(row).Y - down.Y; if (Math.Abs(dy) > 5) BeginDrag(ui, e.GetPosition(LayerList).Y - dy); };
        row.MouseLeftButtonUp += (s, e) =>
        {
            bool h = held; held = false; if (ldrag != null && ldrag.Grab == ui) { DropDrag(false); if (row.IsMouseCaptured) row.ReleaseMouseCapture(); return; }
            if (row.IsMouseCaptured) row.ReleaseMouseCapture(); if (h) { objectsOpen = !objectsOpen; RefreshLayers(); } if (!row.IsMouseOver && ui.Hover) { ui.Hover = false; UpdateRow(ui); }
        };
        row.LostMouseCapture += (s, e) => { if (ldrag != null && ldrag.Grab == ui) { held = false; DropDrag(true); } };
        UpdateRow(ui); return ui;
    }

    void UpdateGroupRow(RowUI ui)
    {
        bool sel = !objectsOpen && ui.Group.Any(layerSel.Contains), vis = ui.Group.Any(x => x.Visible);
        ui.Row.Background = ui.Lifted || sel ? U.AccentTint : ui.Hover && ldrag == null ? U.Hover : Brushes.Transparent; ui.Row.BorderBrush = ui.Lifted ? U.Accent : Brushes.Transparent;
        ui.Thumb.BorderBrush = sel ? U.Accent : U.Line; ui.Img.Source = GroupThumb(ui); ui.Img.Opacity = vis ? 1 : 0.35; ui.Name.FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal; ui.Name.Foreground = vis ? U.Ink : U.Sub;
        ui.Sub.Text = Loc.F("layers.objects_n", ui.Group.Count); ui.Sub.Foreground = U.Sub; ui.Open.RenderTransform = new RotateTransform(objectsOpen ? 180 : 0);
        ui.Eye.Content = Icons.Get(vis ? "eye" : "eyeoff", 16); ui.Eye.ToolTip = Loc.T(vis ? "layers.hide" : "layers.show"); ui.Eye.Foreground = vis ? IconInk : U.Sub;
        ui.Trash.ToolTip = Loc.F("layers.delete_n_tip", ui.Group.Count); ui.Trash.Visibility = ui.Hover && ldrag == null && !ui.Lifted ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>All objects of the group together, filling the little picture.</summary>
    BitmapSource GroupThumb(RowUI ui)
    {
        long v = 17; foreach (var l in ui.Group) v = v * 31 + l.Version + l.GetHashCode() + (l.Visible ? 1 : 0) + l.Xf.GetHashCode() * 7L; if (ui.ThumbV == v && ui.Pic != null) return ui.Pic;
        ui.ThumbV = v; ui.ThumbBmp?.Dispose(); ui.ThumbBmp = Painter.Render.ObjectsThumb(ui.Group, 88, 68); return ui.Pic = Pix.ToBitmapSource(ui.ThumbBmp);
    }

    static string SubText(Layer L)
    {
        var parts = new List<string>();
        if (L.IsBackground) { var bg = Loc.T("doc.background"); if (L.Name != bg && L.Name != "Arka plan" /* legacy (Ressam) default name */) parts.Add(bg); }
        else if (L.Text != null) parts.Add(Loc.T("layers.kind_text"));
        else if (L.Obj3D != null) parts.Add(Loc.T("layers.kind_3d"));
        else if (L.Vec != null) parts.Add(Loc.T("layers.kind_vector"));
        if (L.Opacity < 0.995f) parts.Add(Loc.F("layers.percent", Math.Round(L.Opacity * 100)));
        if (!L.Visible) parts.Add(Loc.T("layers.hidden"));
        return string.Join(" · ", parts);
    }

    RowUI MakeRow(Layer L, int index)
    {
        var ui = new RowUI { L = L, Index = index };
        var row = new Border
        {
            CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, RowGap), Height = RowH,
            BorderThickness = new Thickness(1.2), BorderBrush = Brushes.Transparent, Tag = L, Cursor = U.Click, ClipToBounds = true,
            RenderTransformOrigin = U.Rel(0.5, 0.5),
            ToolTip = Loc.T("layers.row_tip")
        };
        ToolTipService.SetInitialShowDelay(row, 900);
        var tg = new TransformGroup();
        tg.Children.Add(ui.S); tg.Children.Add(ui.T);
        row.RenderTransform = tg;
        ui.Row = row;

        var g = new Grid();
        ui.Bar = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8) };
        g.Children.Add(ui.Bar);
        row.SizeChanged += (s, e) => SizeBar(ui);

        var content = new Grid { Margin = new Thickness(4, 0, 1, 0) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ui.Img = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(ui.Img, BitmapScalingMode.HighQuality);
        ui.Thumb = new Border { Width = 44, Height = 34, CornerRadius = new CornerRadius(5), Background = Checker(), Child = ui.Img, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(ui.Thumb);
        ui.Names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        ui.Name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        ui.Sub = new TextBlock { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        ui.Names.Children.Add(ui.Name);
        ui.Names.Children.Add(ui.Sub);
        Grid.SetColumn(ui.Names, 1);
        content.Children.Add(ui.Names);

        // trash button: its space is always reserved (Hidden) and it shows on hover → the name doesn't shift
        ui.Trash = U.IconBtn("trash", Loc.T("layers.delete") + " (Delete)", () => DeleteLayers(Targets(L)), 15);
        ui.Trash.Padding = new Thickness(5);
        Grid.SetColumn(ui.Trash, 2);
        content.Children.Add(ui.Trash);
        ui.Eye = U.IconBtn("eye", Loc.T("layers.hide"), () => SetVisible(Targets(L), !L.Visible), 16);
        ui.Eye.Padding = new Thickness(5);
        Grid.SetColumn(ui.Eye, 3);
        content.Children.Add(ui.Eye);
        g.Children.Add(content);
        row.Child = g;

        row.MouseEnter += (s, e) => { if (ldrag != null) return; ui.Hover = true; UpdateRow(ui); };
        row.MouseLeave += (s, e) => { if (ldrag != null || row.IsMouseCaptured) return; ui.Hover = false; UpdateRow(ui); };

        // ---- mouse: select / opacity / drag ----
        Point down = default; int mode = 0; bool collapse = false; DocState before = null;
        List<Layer> opTargets = null; float[] op0 = null;
        void EndOpacity()
        {
            if (before != null && opTargets != null && opTargets.Where((x, i) => Math.Abs(x.Opacity - op0[i]) > 0.001f).Any())
            {
                long id0 = Doc.Undo.CurrentId; var s0 = new HashSet<Layer>(layerSel);
                Doc.Undo.Push(new StateStep(opTargets.Count > 1 ? Loc.F("layers.undo_opacity_n", opTargets.Count) : Loc.T("layers.undo_opacity"), before, Doc.Capture()));
                RememberSel(id0, s0);
            }
            before = null; opTargets = null;
            Dispatcher.BeginInvoke(RefreshLayers);
        }
        row.MouseLeftButtonDown += (s, e) =>
        {
            if (ldrag == null) FinishAnimNow(); // if a settle animation is running, finish it now so the click isn't lost
            if (e.ClickCount == 2) { e.Handled = true; BeginRename(ui); return; }
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            down = e.GetPosition(row); collapse = false;
            if (!ctrl && !shift && layerSel.Contains(L) && layerSel.Count > 1)
            {
                collapse = true; // defer collapsing to a single selection until release, so the multi-selection can be dragged
                SetPrimary(L);
            }
            else ClickLayer(L, ctrl, shift);
            mode = layerSel.Contains(L) && !shift ? 1 : 0;
            if (mode == 1) row.CaptureMouse();
            e.Handled = true;
        };
        row.MouseMove += (s, e) =>
        {
            if (mode == 0 || ldrag != null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { mode = 0; return; }
            var p = e.GetPosition(row);
            var d = p - down;
            if (mode == 1)
            {
                // dragging a non-contiguous multi-selection gathers it into a block: don't let a shaky hand trigger that
                double th = layerSel.Count > 1 && layerSel.Contains(L) && !Contiguous(layerSel) ? 14 : 5;
                if (Math.Abs(d.X) > 6 && Math.Abs(d.X) > Math.Abs(d.Y))
                {
                    mode = 2; collapse = false; before = Doc.Capture();
                    opTargets = Targets(L); op0 = opTargets.Select(x => x.Opacity).ToArray();
                    UpdateRow(ui);
                }
                else if (Math.Abs(d.Y) > th)
                {
                    mode = 3; collapse = false;
                    BeginDrag(ui, e.GetPosition(LayerList).Y - d.Y);
                    return;
                }
                else return;
            }
            if (mode == 2)
            {
                float v = (float)Math.Clamp(p.X / Math.Max(1, row.ActualWidth), 0, 1);
                if (v > 0.97f) v = 1;
                foreach (var x in opTargets)
                {
                    x.Opacity = v;
                    if (rowOf.TryGetValue(x, out var r)) { SizeBar(r); r.Sub.Text = SubText(x); r.Sub.Visibility = Visibility.Visible; }
                    View.InvalidateDocRect(x.DocBounds);
                }
            }
        };
        row.MouseLeftButtonUp += (s, e) =>
        {
            int m = mode; mode = 0;
            if (m == 3 && ldrag != null && ldrag.Grab == ui) { DropDrag(false); if (row.IsMouseCaptured) row.ReleaseMouseCapture(); return; }
            if (row.IsMouseCaptured) row.ReleaseMouseCapture();
            if (m == 2) EndOpacity();
            else if (m == 1 && collapse)
            {
                layerSel.Clear(); layerSel.Add(L); selAnchor = L;
                SetPrimary(L);
            }
            if (!row.IsMouseOver && ui.Hover) { ui.Hover = false; UpdateRow(ui); }
        };
        row.LostMouseCapture += (s, e) =>
        {
            if (ldrag != null && ldrag.Grab == ui) { mode = 0; DropDrag(true); }
            else if (mode == 2 && before != null) { mode = 0; EndOpacity(); }
        };
        row.PreviewMouseRightButtonDown += (s, e) => { if (ldrag == null && !layerSel.Contains(L)) ClickLayer(L, false, false); };
        var menu = new ContextMenu();
        row.ContextMenu = menu;
        row.ContextMenuOpening += (s, e) => { if (ldrag != null) { e.Handled = true; return; } FillLayerMenu(menu, L); };

        UpdateRow(ui);
        return ui;
    }

    void SizeBar(RowUI ui) => ui.Bar.Width = Math.Max(0, (ui.Row.ActualWidth - 2.4) * ui.L.Opacity);

    void UpdateRow(RowUI ui)
    {
        if (ui.Group != null) { UpdateGroupRow(ui); return; }
        var L = ui.L; ui.Row.Margin = new Thickness(L.Obj3D != null ? 14 : 0, 0, 0, RowGap); ui.Thumb.Background = L.Obj3D != null ? Brushes.Transparent : Checker();
        bool sel = layerSel.Contains(L), act = L == Doc.Active;
        var accent = (U.Accent as SolidColorBrush)?.Color ?? Colors.SteelBlue;
        // a lifted row keeps its selected color (opaque); the border is always 1.2 thick, only its color changes → content doesn't shift
        ui.Row.Background = ui.Lifted || sel ? U.AccentTint : ui.Hover && ldrag == null ? U.Hover : Brushes.Transparent;
        ui.Row.BorderBrush = ui.Lifted ? U.Accent : Brushes.Transparent;
        ui.Bar.Background = new SolidColorBrush(sel || ui.Lifted
            ? WColor.FromArgb(70, accent.R, accent.G, accent.B)
            : WColor.FromArgb(34, 128, 138, 158));
        SizeBar(ui);
        ui.Thumb.BorderBrush = act ? U.Accent : U.Line;
        ui.Thumb.BorderThickness = new Thickness(act ? 1.5 : 1);
        ui.Img.Source = Thumb(L);
        ui.Img.Opacity = L.Visible ? 1 : 0.35;
        ui.Name.Text = L.Name;
        ui.Name.FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
        ui.Name.Foreground = L.Visible ? U.Ink : U.Sub;
        ui.Sub.Text = SubText(L);
        ui.Sub.Foreground = U.Sub;
        ui.Sub.Visibility = ui.Sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool many = sel && layerSel.Count > 1;
        ui.Eye.Content = Icons.Get(L.Visible ? "eye" : "eyeoff", 16);
        var eyeTip = Loc.T(L.Visible ? "layers.hide" : "layers.show");
        ui.Eye.ToolTip = many ? Loc.F("layers.eye_many_tip", eyeTip, layerSel.Count) : eyeTip;
        ui.Eye.Foreground = L.Visible ? IconInk : U.Sub;
        ui.Trash.ToolTip = many ? Loc.F("layers.delete_n_tip", layerSel.Count) : Loc.T("layers.delete_layer_tip");
        ui.Trash.Visibility = (ui.Hover || sel) && ldrag == null && !ui.Lifted ? Visibility.Visible : Visibility.Hidden;
    }

    void FillLayerMenu(ContextMenu m, Layer L)
    {
        m.Items.Clear();
        MenuItem It(string text, Action a, string gesture = null, bool enabled = true)
        {
            var i = new MenuItem { Header = text, InputGestureText = gesture ?? "", IsEnabled = enabled };
            i.Click += (s, e) => a();
            m.Items.Add(i);
            return i;
        }
        void Sep() => m.Items.Add(new Separator { Style = U.S("MenuSep") });
        var ls = SelectedLayers();
        if (ls.Count > 1)
        {
            int n = ls.Count;
            It(Loc.F("layers.menu_merge_n", n), MergeSelected);
            It(Loc.F("layers.menu_duplicate_n", n), DuplicateSelected);
            bool anyVis = ls.Any(x => x.Visible);
            It(anyVis ? Loc.F("layers.menu_hide_n", n) : Loc.F("layers.menu_show_n", n), () => SetVisible(ls, !anyVis));
            Sep();
            It(Loc.F("layers.menu_delete_n", n), DeleteLayer, "Delete", n < Doc.Layers.Count);
            return;
        }
        void On(Action a) { DocOps.SetActive(Doc, L); a(); }
        if (L.Obj3D == null) { It(Loc.T("ai.bg_tool"), () => On(RemoveBackground)); Sep(); }
        It(Loc.T("layers.rename"), () => { if (rowOf.TryGetValue(L, out var r)) BeginRename(r); }, Loc.T("layers.double_click"));
        It(Loc.T("layers.duplicate"), () => On(DuplicateSelected), "Ctrl+J");
        if (L.Obj3D == null) It(Loc.T("layers.merge_down"), () => On(MergeDownActive), null, Doc.Layers.IndexOf(L) > 0);
        Sep();
        It(Loc.T("layers.flip_h"), () => On(() => DocOps.FlipLayer(Doc, true)));
        It(Loc.T("layers.flip_v"), () => On(() => DocOps.FlipLayer(Doc, false)));
        It(Loc.T("layers.fit_canvas"), () => On(() => DocOps.FitLayer(Doc, false)));
        It(Loc.T("layers.fill_canvas"), () => On(() => DocOps.FitLayer(Doc, true)));
        Sep();
        It(Loc.T("layers.save_as_image"), () => ExportLayer(L));
        It(Loc.T("layers.flatten_all"), () => DocOps.FlattenAll(Doc), null, Doc.Layers.Count > 1);
        It(Loc.T("layers.delete"), () => DeleteLayers(new List<Layer> { L }), "Delete", Doc.Layers.Count > 1);
    }

    void BeginRename(RowUI ui)
    {
        var L = ui.L; var host = ui.Names; var label = ui.Name;
        var tb = new TextBox { Text = L.Name, FontSize = 12.5, Margin = new Thickness(-2, -3, 0, -3) };
        int idx = host.Children.IndexOf(label);
        if (idx < 0) return;
        host.Children.RemoveAt(idx);
        host.Children.Insert(idx, tb);
        tb.Focus(); tb.SelectAll();
        bool done = false;
        void Finish(bool ok)
        {
            if (done) return; done = true;
            var name = tb.Text.Trim();
            int i = host.Children.IndexOf(tb);
            if (i >= 0) { host.Children.RemoveAt(i); host.Children.Insert(i, label); }
            if (ok && name.Length > 0 && name != L.Name) DocOps.SetProp(Doc, Loc.T("layers.rename"), () => L.Name = name);
            else RefreshLayers();
            View.Focus();
        }
        tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Finish(true); e.Handled = true; } else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; } };
        tb.LostKeyboardFocus += (s, e) => Finish(true);
    }

    // ================= live drag-to-reorder =================

    void LiftRow(RowUI r, int z)
    {
        r.Lifted = true;
        Panel.SetZIndex(r.Row, z);
        r.Row.ClipToBounds = false;
        r.Shadow ??= new DropShadowEffect { BlurRadius = 12, ShadowDepth = 3, Direction = 270, Opacity = 0, Color = Colors.Black };
        r.Row.Effect = r.Shadow;
        ToolTipService.SetIsEnabled(r.Row, false);
        UpdateRow(r);
    }

    void UnliftRow(RowUI r)
    {
        r.Lifted = false;
        Panel.SetZIndex(r.Row, 0);
        r.Row.ClipToBounds = true;
        r.Row.Effect = null; r.Shadow = null;
        ToolTipService.SetIsEnabled(r.Row, true);
        r.Hover = r.Row.IsMouseOver;
        UpdateRow(r);
    }

    void BeginDrag(RowUI grab, double mouseY)
    {
        FinishAnimNow();
        SetExtGap(-1);
        var D = grab.Group != null ? rows.Where(r => r == grab || grab.Group.Contains(r.L)).ToList() : layerSel.Contains(grab.L) ? rows.Where(r => r.Group == null && layerSel.Contains(r.L)).ToList() : new List<RowUI> { grab };
        var O = rows.Where(r => !D.Contains(r)).ToList();
        int iD = D.IndexOf(grab);
        ldrag = new LayerDrag
        {
            Grab = grab, D = D, O = O, StartY = mouseY, LastY = mouseY, GrabOff = mouseY - grab.Index * RowStep + iD * RowStep,
            Scattered = D.Count > 1 && D[^1].Index - D[0].Index != D.Count - 1
        };
        foreach (var r in rows) { r.Hover = false; r.Exact = false; }
        foreach (var r in D) { r.Tau = 0.05; r.LiftTgt = 1; LiftRow(r, r == grab ? 11 : 10); }
        foreach (var r in O) { r.Tau = 0.04; UpdateRow(r); }
        grab.Exact = true;
        StartAnim();
    }

    void DragStep(double dt)
    {
        var g = ldrag;
        int N = rows.Count, nD = g.D.Count;
        double y;
        if (testDragY is double ty) y = ty;
        else
        {
            // scroll the list when nearing an edge (at most ~600 px/s)
            double sp = Mouse.GetPosition(LayerScroll).Y, H = LayerScroll.ActualHeight, edge = 36;
            double f = sp < edge ? -(edge - sp) / edge : sp > H - edge ? (sp - (H - edge)) / edge : 0;
            f = Math.Clamp(f, -1, 1);
            if (f != 0 && LayerScroll.ScrollableHeight > 0)
                LayerScroll.ScrollToVerticalOffset(Math.Clamp(LayerScroll.VerticalOffset + f * Math.Abs(f) * 600 * dt, 0, LayerScroll.ScrollableHeight));
            y = Mouse.GetPosition(LayerList).Y;
        }
        g.LastY = y;
        // stretches a little like rubber at the ends (doesn't overflow the list and get clipped)
        double raw = y - g.GrabOff, hi = (N - nD) * RowStep;
        static double Rub(double x) => Rubber * (1 - Math.Exp(-x / 40));
        double top = raw < 0 ? -Rub(-raw) : raw > hi ? hi + Rub(raw - hi) : raw;
        int K = Math.Clamp((int)Math.Round(top / RowStep), 0, g.O.Count);
        g.K = K;
        for (int i = 0; i < nD; i++) g.D[i].Tgt = top + i * RowStep - g.D[i].Index * RowStep;
        for (int j = 0; j < g.O.Count; j++)
        {
            int f = j < K ? j : j + nD;
            g.O[j].Tgt = (f - g.O[j].Index) * RowStep;
        }
    }

    void DropDrag(bool cancel)
    {
        var g = ldrag;
        if (g == null) return;
        DragStep(0);
        ldrag = null; testDragY = null;
        foreach (var r in rows) { r.Exact = false; r.Tau = 0.045; }
        // with a non-contiguous selection a small move counts as a "click": order stays, selection collapses to the clicked row
        Layer clickInstead = null;
        if (!cancel && g.Scattered && Math.Abs(g.LastY - g.StartY) < RowStep / 2) { cancel = true; clickInstead = g.Grab.L; }
        var final = g.O.Take(g.K).Concat(g.D).Concat(g.O.Skip(g.K)).ToList();
        bool same = final.SequenceEqual(rows);
        if (cancel || same)
        {
            foreach (var r in rows) { r.Tgt = 0; r.LiftTgt = 0; }
            StartAnim();
            if (clickInstead != null) ClickLayer(clickInstead, false, false);
            return;
        }
        // the objects always stay together: they come where their row lies
        var order = final.SelectMany(r => r.Group != null ? objectsOpen ? final.Where(q => q.Group == null && r.Group.Contains(q.L)).Select(q => q.L) : r.Group : r.L.Obj3D != null ? Enumerable.Empty<Layer>() : new[] { r.L }).Reverse().ToList();
        long id0 = Doc.Undo.CurrentId; var s0 = new HashSet<Layer>(layerSel);
        if (DocOps.Reorder(Doc, order, g.D.Count > 1 ? Loc.F("layers.undo_move_n", g.D.Count) : Loc.T("layers.undo_order"))) RememberSel(id0, s0);
        else
        {
            foreach (var r in rows) { r.Tgt = 0; r.LiftTgt = 0; }
            StartAnim();
        }
    }

    /// <summary>Esc: cancels the drag if one is in progress.</summary>
    internal bool CancelLayerDrag()
    {
        if (ldrag == null) return false;
        var grab = ldrag.Grab;
        DropDrag(true);
        if (grab.Row.IsMouseCaptured) grab.Row.ReleaseMouseCapture();
        return true;
    }

    /// <summary>While a file is dragged in from outside, opens a "drop here" gap between rows (k = row to insert above, −1 = close).</summary>
    void SetExtGap(int k)
    {
        if (k == extGap) return;
        extGap = k;
        if (gapPh == null)
        {
            var rect = new Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 } };
            rect.SetResourceReference(Shape.StrokeProperty, "C.Accent");
            rect.SetResourceReference(Shape.FillProperty, "C.Tint");
            var t = new TextBlock { Text = Loc.T("layers.drop_here"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "C.Accent");
            gapPh = new Grid { Height = 0, Margin = new Thickness(0, 0, 0, RowGap), ClipToBounds = true, Children = { rect, t } };
        }
        LayerList.Children.Remove(gapPh);
        if (k < 0) { gapPh.BeginAnimation(HeightProperty, null); gapPh.Height = 0; return; }
        LayerList.Children.Insert(Math.Min(k, LayerList.Children.Count), gapPh);
        gapPh.BeginAnimation(HeightProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 30, TimeSpan.FromMilliseconds(120))
        { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() });
    }

    /// <summary>Which row the mouse falls above (based on row midpoints).</summary>
    int GapAt(double y)
    {
        int k = 0;
        foreach (var r in rows) if (U.At(r.Row, new Point(0, RowH / 2), LayerList).Y - r.Cur < y) k++;
        return Math.Clamp(k, 0, rows.Count - 1);
    }

    void StartAnim()
    {
        if (animOn) return;
        animOn = true; animLast = default;
        CompositionTarget.Rendering += AnimTick;
    }

    void StopAnim()
    {
        if (!animOn) return;
        animOn = false;
        CompositionTarget.Rendering -= AnimTick;
    }

    /// <summary>Instantly finishes a running settle animation (so a new click/drag doesn't have to wait).</summary>
    void FinishAnimNow()
    {
        if (!animOn || ldrag != null) return;
        foreach (var r in rows)
        {
            r.Cur = r.Tgt; r.Lift = r.LiftTgt; r.Exact = false;
            ApplyAnim(r);
            if (r.Lifted && r.LiftTgt == 0) UnliftRow(r);
        }
        StopAnim();
    }

    static void ApplyAnim(RowUI r)
    {
        r.T.Y = r.Cur;
        r.S.ScaleX = r.S.ScaleY = 1 + LiftScale * r.Lift;
        if (r.Shadow != null) r.Shadow.Opacity = 0.30 * r.Lift;
    }

    void AnimTick(object s, EventArgs e)
    {
        var now = e is RenderingEventArgs re ? re.RenderingTime : TimeSpan.FromTicks(DateTime.Now.Ticks);
        if (now == animLast) return;
        double dt = animLast == default ? 1 / 60.0 : Math.Clamp((now - animLast).TotalSeconds, 0.001, 0.05);
        animLast = now;
        AnimAdvance(dt);
    }

    void AnimAdvance(double dt)
    {
        if (ldrag != null) DragStep(dt);
        bool busy = ldrag != null;
        double la = 1 - Math.Exp(-dt / 0.05);
        foreach (var r in rows)
        {
            if (r.Exact) r.Cur = r.Tgt;
            else r.Cur += (r.Tgt - r.Cur) * (1 - Math.Exp(-dt / r.Tau));
            r.Lift += (r.LiftTgt - r.Lift) * la;
            if (Math.Abs(r.Tgt - r.Cur) < 0.3) r.Cur = r.Tgt; else busy = true;
            if (Math.Abs(r.LiftTgt - r.Lift) < 0.01) r.Lift = r.LiftTgt; else busy = true;
            ApplyAnim(r);
        }
        if (!busy)
        {
            foreach (var r in rows) if (r.Lifted && r.LiftTgt == 0) UnliftRow(r);
            StopAnim();
        }
    }

    // ================= paper row =================

    void BuildPaperRow()
    {
        if (LayersCard.Child is not Grid grid) return;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        paperSwatch = new Border
        {
            Width = 44, Height = 34, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
        paperName = new TextBlock { Text = Loc.T("layers.paper"), FontSize = 12.5 };
        paperName.SetResourceReference(TextBlock.ForegroundProperty, "C.Ink");
        names.Children.Add(paperName);
        paperSub = new TextBlock { FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        paperSub.SetResourceReference(TextBlock.ForegroundProperty, "C.Sub");
        names.Children.Add(paperSub);
        paperEye = U.IconBtn("eye", PaperTip, TogglePaper, 16);
        paperEye.Padding = new Thickness(5);

        var content = new Grid { Margin = new Thickness(5.2, 0, 2.2, 0) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(paperSwatch);
        Grid.SetColumn(names, 1); content.Children.Add(names);
        Grid.SetColumn(paperEye, 2); content.Children.Add(paperEye);

        paperRow = new Border { CornerRadius = new CornerRadius(9), Height = RowH, Background = Brushes.Transparent, Child = content, ToolTip = PaperTip, Cursor = U.Click };
        ToolTipService.SetInitialShowDelay(paperRow, 700);
        paperRow.MouseEnter += (s, e) => paperRow.SetResourceReference(Border.BackgroundProperty, "C.Hover");
        paperRow.MouseLeave += (s, e) => paperRow.Background = Brushes.Transparent;
        // anywhere on the row except the eye opens the color picker
        bool pressed = false;
        paperRow.PreviewMouseLeftButtonDown += (s, e) => pressed = !paperEye.IsMouseOver;
        paperRow.MouseLeftButtonUp += (s, e) =>
        {
            if (!pressed || paperEye.IsMouseOver) { pressed = false; return; }
            pressed = false; e.Handled = true;
            PickPaper();
        };
        var wrap = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 4, 0, 0), Margin = new Thickness(3, 1, 3, 0), Child = paperRow };
        wrap.SetResourceReference(Border.BorderBrushProperty, "C.Line");
        Grid.SetRow(wrap, 2);
        grid.Children.Add(wrap);
    }

    void TogglePaper() =>
        WithSel(() => DocOps.SetProp(Doc, Doc.Transparent ? Loc.T("layers.undo_paper_show") : Loc.T("layers.undo_paper_hide"), () => Doc.Transparent = !Doc.Transparent));

    // opaque layer that fully covers the canvas (makes the paper invisible) — cached per version
    readonly ConditionalWeakTable<Layer, Tuple<int, SKMatrix, int, int, bool>> coverCache = new();

    bool CoversCanvas(Layer L)
    {
        if (!L.Visible || L.Opacity < 0.995f || L.Bmp == null) return false;
        var db = L.DocBounds;
        if (db.Left > 0.5f || db.Top > 0.5f || db.Right < Doc.W - 0.5f || db.Bottom < Doc.H - 0.5f) return false;
        if (coverCache.TryGetValue(L, out var c) && c.Item1 == L.Version && c.Item2.Equals(L.Xf) && c.Item3 == Doc.W && c.Item4 == Doc.H) return c.Item5;
        bool ok = L.Xf.TryInvert(out var inv);
        const int G = 40;
        for (int gy = 0; ok && gy < G; gy++)
            for (int gx = 0; ok && gx < G; gx++)
            {
                var p = inv.MapPoint((gx + 0.5f) * Doc.W / G, (gy + 0.5f) * Doc.H / G);
                int x = (int)p.X, y = (int)p.Y;
                ok = x >= 0 && y >= 0 && x < L.Bmp.Width && y < L.Bmp.Height && L.Bmp.GetPixel(x, y).Alpha == 255;
            }
        coverCache.AddOrUpdate(L, Tuple.Create(L.Version, L.Xf, Doc.W, Doc.H, ok));
        return ok;
    }

    void UpdatePaperRow()
    {
        if (paperRow == null || Doc == null) return;
        var c = Doc.Paper;
        bool tr = Doc.Transparent;
        var cover = Doc.Layers.LastOrDefault(CoversCanvas);
        paperSwatch.Background = tr ? Checker() : new SolidColorBrush(WColor.FromRgb(c.Red, c.Green, c.Blue));
        paperSwatch.BorderBrush = U.Line;
        paperName.SetResourceReference(TextBlock.ForegroundProperty, tr || cover != null ? "C.Sub" : "C.Ink");
        paperEye.Content = Icons.Get(tr ? "eyeoff" : "eye", 16);
        paperEye.Foreground = tr ? U.Sub : IconInk;
        if (cover != null)
        {
            // an opaque layer (e.g. an opened photo) covers the canvas: the paper setting is invisible, so say so
#if MAC
            paperSwatch.Opacity = 0.5; // only the swatch: the text beside it has to be read
#else
            paperRow.Opacity = 0.6;
#endif
            paperSub.Text = Loc.F("layers.paper_covered", cover.Name);
            var t = Loc.F("layers.paper_covered_tip", cover.Name);
            paperRow.ToolTip = t; paperEye.ToolTip = t;
            return;
        }
#if MAC
        paperSwatch.Opacity = 1;
#endif
        paperRow.Opacity = 1;
        paperSub.Text = tr ? Loc.T("layers.paper_transparent") : c.Red == 255 && c.Green == 255 && c.Blue == 255 ? Loc.T("layers.paper_white") : $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
        paperRow.ToolTip = PaperTip;
        paperEye.ToolTip = tr ? Loc.T("layers.paper_show_tip") : Loc.T("layers.paper_hide_tip");
    }

    void PickPaper()
    {
        var doc = Doc;
        var before = doc.Capture();
        var pop = new ColorPopup();
        pop.Changed += c =>
        {
            if (Doc != doc) return;
            doc.Paper = c.WithAlpha(255); doc.Transparent = false;
            View.InvalidateAll(); UpdatePaperRow();
        };
        pop.Closed += c =>
        {
            if (Doc != doc) return;
            if (before.Paper != doc.Paper || before.Transparent != doc.Transparent)
            {
                doc.Undo.Push(new StateStep(Loc.T("layers.undo_paper_color"), before, doc.Capture()));
                doc.NotifyStructure();
            }
        };
        pop.Open(paperSwatch, doc.Paper);
    }

#if LOCAL_TESTS
    // ================= test helpers (TestRunner) =================

    string testPerf = "";

    internal void TestLayerClick(int disp, string mod) => ClickLayer(rows[disp].L, mod.Contains("ctrl"), mod.Contains("shift"));

    internal void TestLayerHover(int disp)
    {
        for (int i = 0; i < rows.Count; i++) { rows[i].Hover = i == disp; UpdateRow(rows[i]); }
        if (paperRow == null) return;
        if (disp == -2) paperRow.SetResourceReference(Border.BackgroundProperty, "C.Hover"); else paperRow.Background = Brushes.Transparent;
    }

    internal void TestLayerDragBegin(int disp)
    {
        var r = rows[disp];
        if (!layerSel.Contains(r.L)) ClickLayer(r.L, false, false);
        r = rows[disp];
        double y = r.Index * RowStep + RowH / 2;
        testDragY = y;
        BeginDrag(r, y);
    }

    internal void TestLayerDragTo(double dy) { if (ldrag != null) testDragY = ldrag.StartY + dy; }

    internal void TestLayerDrop(bool cancel) => DropDrag(cancel);

    internal void TestLayerOp(string op)
    {
        switch (op)
        {
            case "del": DeleteLayer(); break;
            case "merge": MergeSelected(); break;
            case "dup": DuplicateSelected(); break;
            case "eye": SetVisible(Targets(Doc.Active), !Doc.Active.Visible); break;
            case "finish": FinishAnimNow(); break;
            case "gapoff": SetExtGap(-1); break;
            case "perf":
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 10; i++) { rows.Clear(); rowOf.Clear(); groupOf.Clear(); LayerList.Children.Clear(); RefreshLayers(); LayerList.UpdateLayout(); }
                double full = sw.Elapsed.TotalMilliseconds / 10; sw.Restart();
                sw.Reset();
                for (int i = 0; i < 10; i++)
                {
                    // simulate a structure change: put the list in reverse order, then let it be sorted back
                    rows.Reverse(); LayerList.Children.Clear(); foreach (var r in rows) LayerList.Children.Add(r.Row); LayerList.UpdateLayout();
                    sw.Start(); RefreshLayers(); LayerList.UpdateLayout(); sw.Stop();
                }
                double reuse = sw.Elapsed.TotalMilliseconds / 10; sw.Restart();
                for (int i = 0; i < 10; i++) { RefreshLayers(); LayerList.UpdateLayout(); }
                double inplace = sw.Elapsed.TotalMilliseconds / 10;
                FinishAnimNow();
                testPerf = $"initial build {full:0.0} ms · structure change {reuse:0.0} ms · in place {inplace:0.0} ms ({rows.Count} rows)";
                Toast(testPerf);
                break;
            }
            default:
                if (op.StartsWith("gap")) SetExtGap(int.Parse(op[3..]));
                else if (op.StartsWith("op"))
                {
                    // same as an opacity drag on the selected layers
                    var before = Doc.Capture(); var tg = Targets(Doc.Active);
                    foreach (var x in tg) x.Opacity = int.Parse(op[2..]) / 100f;
                    long id0 = Doc.Undo.CurrentId; var s0 = new HashSet<Layer>(layerSel);
                    Doc.Undo.Push(new StateStep(tg.Count > 1 ? $"{tg.Count} layers opacity" : "Opacity", before, Doc.Capture()));
                    RememberSel(id0, s0);
                    Doc.NotifyAll();
                }
                break;
        }
    }

    /// <summary>Changes the theme without writing it to settings (live theme-switch test).</summary>
    internal void TestLayerTheme(string id) { Painter.Theme.Apply(Painter.Theme.Find(id));
#if MAC
        ThemeLines();
#endif
        UpdateLayersBg(); RefreshLayers(); }

    internal void TestPaper(string v)
    {
        if (v == "eye") TogglePaper();
        else if (v == "pick") PickPaper();
        else DocOps.SetProp(Doc, "Paper color", () => { Doc.Paper = SKColor.Parse(v).WithAlpha(255); Doc.Transparent = false; });
    }

    internal string TestLayerInfo() =>
        "layers(bottom-up): " + string.Join(" | ", Doc.Layers.Select(l => (l == Doc.Active ? "*" : "") + (layerSel.Contains(l) ? "[" + l.Name + "]" : l.Name) + (l.Visible ? "" : "(hidden)") + (l.Text != null ? "{text}" : "") + (l.Opacity < 0.995f ? $"%{Math.Round(l.Opacity * 100)}" : "")))
        + $"  {testPerf} paper={Doc.Paper} transparent={Doc.Transparent} paperRow='{paperSub?.Text}' undo={Doc.Undo.UndoName} rows={rows.Count}";
#endif
}
