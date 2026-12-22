using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;

namespace Painter;

public partial class MainWindow : Window
{
    public readonly Settings Settings = Settings.Load();
    public Doc Doc { get; private set; }
    SKColor color1 = SKColors.Black, color2 = SKColors.White;
    /// <summary>The color used for drawing: the primary color with the left button, the secondary color while drawing with the right button.</summary>
    public SKColor Color { get => UseSecondary ? color2 : color1; set => color1 = value; }
    public SKColor Color1 => color1;
    public SKColor Color2 => color2;
    /// <summary>True while drawing with the right button.</summary>
    public bool UseSecondary;
    public event Action ColorChanged;

    public readonly SelectTool TSelect = new();
    public readonly MoveTool TMove = new();
    public readonly BrushTool TBrush = new();
    public readonly FillTool TFill = new();
    public readonly PickTool TPick = new();
    public readonly CanvasTool TCanvas = new();
    public readonly ShapeTool TShape = new();
    public readonly TextTool TText = new();
    public readonly CollageTool TCollage = new();
    Tool beforePick;

    TextBlock zoomText;
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    bool closingConfirmed;

    /// <summary>The app's main window (null while only the resize window is open).</summary>
    public static MainWindow Current { get; private set; }

    public MainWindow()
    {
        Current = this;
        InitializeComponent();
        View.Win = this; View.Overlay = Over; Over.V = View;
        foreach (var t in new Tool[] { TSelect, TMove, TBrush, TFill, TPick, TCanvas, TShape, TText, TCollage, TMagic, TVec, TObj }) { t.V = View; t.W = this; }
        if (Enum.TryParse<ShapeKind>(Settings.Shape, out var sk)) TShape.Kind = sk;
        if (SKColor.TryParse(Settings.Color, out var c)) color1 = c;
        if (SKColor.TryParse(Settings.Color2 ?? "", out var c2)) color2 = c2;
        if (Enum.TryParse<BrushKind>(Settings.Brush, out var bk)) TBrush.Kind = bk;
        View.V3.Gap = Settings.Gap3D;

        BuildTop();
        TransToggle.Click += (s, e) => SetTransparent(TransToggle.IsChecked == true);
        ApplyUiScale(Settings.UiScale);
        ColorChanged += UpdateColorUi;
        BuildStatus();
        BuildBar3D();
        BuildLayerChrome();
        RestoreWindow();

        View.ViewChanged += () => { UpdateZoomText(); PlaceTextBox(); PlaceSelActions(); };
        View.ToolDownChanged += () => BuildSelActions();
        TCanvas.PendingChanged += () => BuildSelActions();
        CanvasHost.SizeChanged += (s, e) => PlaceSelActions();
#if MAC
        ScalingChanged += (s, e) => View.InvalidateAll(); // moved between a Retina and an ordinary screen
#endif
        View.V3.Exited += () => { btn3D.IsChecked = false; Bar3D.Visibility = Visibility.Collapsed; };
        View.V3.Picked += () => RefreshLayers();
        toastTimer.Tick += (s, e) => HideToast();
        // hovering the notice keeps it open
        ToastBox.MouseEnter += (s, e) => toastTimer.Stop();
        ToastBox.MouseLeave += (s, e) => { if (ToastBox.Visibility == Visibility.Visible) toastTimer.Start(); };

        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += OnKeyUp;
        Drop += OnDrop;
        DragOver += (s, e) => { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        Closing += OnClosing;
        Deactivated += (s, e) => { if (View.SpaceDown) { View.SpaceDown = false; View.UpdateCursor(); } };

        SetDoc(Doc.Blank(Settings.NewW, Settings.NewH, SKColors.White));
        SelectTool(TBrush);
        StartAutosave();
        PaintNotice.Enabled = () => Settings.Notifications;
#if !MAC
        AppQuit.Listen(this, QuitForInstaller);
#endif
        Loaded += (s, e) => InitUpdates();
        // AI models are loaded only when a tool first needs them (saves 300+ MB RAM at idle)
    }

    // ===================== document =====================

    public void SetDoc(Doc d)
    {
        var old = Doc;
        CancelText();
        pendingName = null;
        if (old != null) { old.StructureChanged -= OnStructure; old.SelectionChanged -= OnSelection; old.Undo.Changed -= OnUndoChanged; old.PixelsChanged -= OnPixels; }
        if (View.V3.Visible) { View.V3.Visible = false; View.V3.Animating = false; btn3D.IsChecked = false; Bar3D.Visibility = Visibility.Collapsed; }
        Doc = d;
        d.StructureChanged += OnStructure; d.SelectionChanged += OnSelection; d.Undo.Changed += OnUndoChanged; d.PixelsChanged += OnPixels;
        View.SetDoc(d);
        TCanvas.CancelPending(); // don't carry the old document's crop frame over to the new one
        if (old != null && old != d) old.DisposeAll();
        RefreshLayers(); UpdateTitle(); UpdateUndo(); UpdateSize(); SyncTransToggle();
        SyncLightFromDoc();
        if (View.Tool != null) BuildOptions();
    }

    void OnStructure() { TCanvas.ValidatePending(); RefreshLayers(); UpdateSize(); SyncTransToggle(); BuildSelActions(); if (View.Tool == TCanvas || View.Tool == TCollage) BuildOptions(); }
    void OnSelection() => BuildSelBar();
    void OnUndoChanged() { UpdateUndo(); UpdateTitle(); }
    void OnPixels(SKRect r) => ScheduleThumbs();

    void UpdateTitle()
    {
        string name = ProjectName;
        Title = (Doc.Dirty ? "• " : "") + name + " — Painter";
    }

    void UpdateUndo()
    {
        undoBtn.IsEnabled = Doc.Undo.CanUndo; redoBtn.IsEnabled = Doc.Undo.CanRedo;
        undoBtn.ToolTip = Doc.Undo.CanUndo ? Loc.F("main.undo_named", Doc.Undo.UndoName) : Loc.T("main.undo_tip");
        redoBtn.ToolTip = Doc.Undo.CanRedo ? Loc.F("main.redo_named", Doc.Undo.RedoName) : Loc.T("main.redo_tip");
    }

    public void UpdateSize()
    {
        string s = $"{Doc.W} × {Doc.H} px";
        if (View.HoverIn && !View.V3.Visible)
        {
            var p = View.HoverDoc;
            if (p.X >= 0 && p.Y >= 0 && p.X < Doc.W && p.Y < Doc.H) s += $"   ·   {(int)p.X}, {(int)p.Y}";
        }
        SizeText.Text = s;
    }

    public void OnHover() => UpdateSize();

    public void SelectTool(Tool t)
    {
        if (t != TText) CommitText();
        if (t != TMove && FloatOps.Commit(Doc)) View.InvalidateAll();
        if (View.V3.Visible) View.V3.Exit();
        if (t == TPick && View.Tool != TPick) beforePick = View.Tool;
        View.SetTool(t);
        BuildOptions();
    }

    internal void AfterUndo()
    {
        SyncLightFromDoc();
        if (View.Tool == TCanvas || View.Tool == TSelect || View.Tool == TMove || View.Tool == TMagic || View.Tool == TCollage) BuildOptions();
        View.Overlay.InvalidateVisual();
    }

    // ===================== zoom / 3D =====================

    void BuildStatus()
    {
        var minus = U.IconBtn("minus", Loc.T("main.zoom_out_tip"), () => View.ZoomStep(-1), 15);
        var plus = U.IconBtn("plus", Loc.T("main.zoom_in_tip"), () => View.ZoomStep(1), 15);
        zoomText = new TextBlock { Width = 50, Foreground = U.Ink, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Cursor = U.Click, ToolTip = Loc.F("main.percent", 100) + " (Ctrl+1)" };
        zoomText.MouseLeftButtonUp += (s, e) => View.ZoomAt(new SKPoint(View.PixelWidth / 2f, View.PixelHeight / 2f), 1);
        var fit = new Button { Style = U.S("IconBtn"), Content = Icons.Get("fit", 15), ToolTip = Loc.T("main.fit_tip") };
        fit.Click += (s, e) => View.Fit();
        var magnet = new System.Windows.Controls.Primitives.ToggleButton { Style = U.S("IconBtn"), Content = Icons.Get("magnet", 15), IsChecked = Settings.Magnet, ToolTip = Loc.T("main.magnet_tip") };
        magnet.Click += (s, e) => { Settings.Magnet = magnet.IsChecked == true; Settings.Save(); };
        var grid = new System.Windows.Controls.Primitives.ToggleButton { Style = U.S("IconBtn"), Content = Icons.Get("grid", 15), IsChecked = Settings.Grid, ToolTip = Loc.T("main.grid_tip") };
        grid.Click += (s, e) => { Settings.Grid = grid.IsChecked == true; Settings.Save(); View.InvalidateAll(); };
        var gm = new ContextMenu();
        foreach (var g in new[] { 10, 20, 25, 50, 100, 200 })
        {
            int gg = g;
            var it = new MenuItem { Header = Loc.F("main.grid_spacing", g) };
            it.Click += (s, e) => { Settings.GridSize = gg; Settings.Grid = true; grid.IsChecked = true; Settings.Save(); View.InvalidateAll(); };
            gm.Items.Add(it);
        }
        grid.ContextMenu = gm;
        ZoomRow.Children.Add(magnet); ZoomRow.Children.Add(grid);
        ZoomRow.Children.Add(new Border { Width = 1, Height = 18, Background = U.Line, Margin = new Thickness(4, 0, 4, 0) });
        ZoomRow.Children.Add(minus); ZoomRow.Children.Add(zoomText); ZoomRow.Children.Add(plus);
        ZoomRow.Children.Add(new Border { Width = 1, Height = 18, Background = U.Line, Margin = new Thickness(4, 0, 2, 0) });
        ZoomRow.Children.Add(fit);
    }

    void UpdateZoomText() => zoomText.Text = Loc.F("main.percent", Math.Round(View.ZoomPercent * 100));

    void BuildBar3D()
    {
        Bar3DRow.ToolTip = Loc.T("main.view3d_help");
        Bar3DRow.Children.Add(new ContentControl { Content = Icons.Get("gap", 17), Foreground = U.Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = Loc.T("main.layer_gap") });
        var sl = new Slider { Width = 130, Minimum = 0.2, Maximum = 2.5, Value = Settings.Gap3D, VerticalAlignment = VerticalAlignment.Center };
        sl.ValueChanged += (s, e) => { View.V3.Gap = (float)sl.Value; Settings.Gap3D = (float)sl.Value; View.InvalidateAll(); };
        Bar3DRow.Children.Add(sl);
        var close = U.IconBtn("close", Loc.T("main.close3d_tip"), Toggle3D, 17);
        close.Margin = new Thickness(8, 0, 0, 0);
        Bar3DRow.Children.Add(close);
    }

    public void Toggle3D()
    {
        if (View.V3.On) { View.V3.Exit(); btn3D.IsChecked = false; Bar3D.Visibility = Visibility.Collapsed; }
        else
        {
            CommitText();
            TCanvas.CancelPending(); // the frame is invisible in 3D: don't let it crop unseen
            View.V3.Enter(); btn3D.IsChecked = true; Bar3D.Visibility = Visibility.Visible;
        }
        BuildSelActions();
    }

    // ===================== color =====================

    public void SetColor2(SKColor c)
    {
        color2 = c.WithAlpha(255);
        Settings.Color2 = color2.ToString();
        ColorChanged?.Invoke();
    }

    public void SwapColors()
    {
        (color1, color2) = (color2, color1);
        Settings.Color = color1.ToString(); Settings.Color2 = color2.ToString();
        ColorChanged?.Invoke();
        textColorHook?.Invoke();
    }

    public void SetColor(SKColor c)
    {
        color1 = c.WithAlpha(255);
        Settings.Color = color1.ToString();
        ColorChanged?.Invoke();
        textColorHook?.Invoke();
    }

    public void PickColorAt(SKPoint p)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= Doc.W || p.Y >= Doc.H) return;
        var c = Painter.Render.Sample(Doc, p);
        if (c.Alpha == 0) return;
        if (UseSecondary) SetColor2(c); else SetColor(c); // Alt+right click: to the secondary color
    }

    public void AfterPick()
    {
        if (beforePick != null && beforePick != TPick) SelectTool(beforePick);
    }

    // ===================== toast =====================

    public void Toast(string msg, string action = null, Action onAction = null, double seconds = 2.6, BitmapSource thumb = null)
    {
        ToastText.Text = msg;
        var ac = (U.Accent as SolidColorBrush)?.Color ?? Colors.SlateBlue;
        var ac2 = (Application.Current.Resources["C.Accent2"] as SolidColorBrush)?.Color ?? ac;
        ToastMark.Fill = U.Grad(ac, ac2, 90);
        if (thumb != null) { ToastThumb.Fill = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }; ToastThumb.Visibility = Visibility.Visible; }
        else ToastThumb.Visibility = Visibility.Collapsed;
        if (action != null)
        {
            ToastAction.Content = action; ToastAction.Visibility = Visibility.Visible;
            ToastAction.Click -= ToastClick; toastAct = onAction; ToastAction.Click += ToastClick;
        }
        else ToastAction.Visibility = Visibility.Collapsed;
        bool wasShown = ToastBox.Visibility == Visibility.Visible && ToastBox.Opacity > 0.5;
        ToastBox.BeginAnimation(OpacityProperty, null); // a running fade-out must not hide the new notice
        ToastBox.Visibility = Visibility.Visible;
        if (!wasShown && SystemParameters.ClientAreaAnimation)
        {
            // slides down a little and fades in; the brush mark "paints" from top to bottom
            ToastBox.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            ToastShift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            var sc = new ScaleTransform(1, 0); ToastMark.RenderTransform = sc; ToastMark.RenderTransformOrigin = U.Rel(0.5, 0);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(80) });
        }
        toastTimer.Stop(); toastTimer.Interval = TimeSpan.FromSeconds(seconds); toastTimer.Start();
    }

    void HideToast()
    {
        toastTimer.Stop();
        if (!SystemParameters.ClientAreaAnimation) { ToastBox.Visibility = Visibility.Collapsed; return; }
        var a = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        a.Completed += (s, e) => { if (!toastTimer.IsEnabled) { ToastBox.Visibility = Visibility.Collapsed; ToastBox.BeginAnimation(OpacityProperty, null); } };
        ToastBox.BeginAnimation(OpacityProperty, a);
    }
    Action toastAct;
    void ToastClick(object s, RoutedEventArgs e) { ToastBox.Visibility = Visibility.Collapsed; toastAct?.Invoke(); }

    // ===================== question dialog =====================

    public Task<int> Ask(string title, string message, params string[] buttons)
    {
        cancelAsk?.Invoke(); // a question still open is answered with its last button, so nobody waits for it forever
        var tcs = new TaskCompletionSource<int>();
        ModalHost.Children.Clear();
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Foreground = U.Ink, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(message)) sp.Children.Add(new TextBlock { Text = message, Foreground = U.Sub, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        bool risky = askRisky; askRisky = false;
        KeyEventHandler esc = null;
        void Done(int i) { cancelAsk = null; ModalHost.Visibility = Visibility.Collapsed; ModalHost.Children.Clear();
#if MAC
            PreviewKeyDown -= esc;
#else
            KeyDown -= esc;
#endif
            tcs.TrySetResult(i); }
#if MAC
        // Esc cancels; Return presses the action, but never one that can't be undone
        esc = (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Done(buttons.Length - 1); } else if (e.Key == Key.Enter) { e.Handled = true; if (!risky) Done(0); } };
        row = DialogRow(buttons, Done, risky);
        View.Focus(); // typing must not reach a field behind the question
#else
        esc = (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Done(buttons.Length - 1); } };
        for (int i = 0; i < buttons.Length; i++)
        {
            int k = i;
            var b = U.Btn(buttons[i], null, () => Done(k), i == 0);
            b.Margin = new Thickness(8, 0, 0, 0); b.MinWidth = 90;
            row.Children.Add(b);
        }
#endif
        sp.Children.Add(row);
        var card = new Border
        {
#if MAC
            MinWidth = 460, MaxWidth = 560,
#else
            Width = 460,
#endif
            Background = U.Card, CornerRadius = new CornerRadius(14), Padding = new Thickness(24, 22, 22, 18), Child = sp,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 4, Opacity = 0.25 }
        };
        cancelAsk = () => Done(buttons.Length - 1);
        ModalHost.Children.Add(card);
        ModalHost.Visibility = Visibility.Visible;
#if MAC
        PreviewKeyDown += esc;
#else
        KeyDown += esc;
#endif
        return tcs.Task;
    }

    Action cancelAsk;
    bool askRisky;
    /// <summary>A question whose first button destroys something for good (on a Mac: red, and Return doesn't press it).</summary>
    Task<int> AskRisky(string title, string message, params string[] buttons) { askRisky = true; return Ask(title, message, buttons); }
    bool ModalOpen => ModalHost.Visibility == Visibility.Visible;

    // ===================== keyboard =====================

    void OnKeyDown(object sender, KeyEventArgs e)
    {
#if MAC
        if (!MacMenu.FirstTime(this, e)) { e.Handled = true; return; } // the menu bar has just done it
#endif
        if (ModalOpen) return;
#if MAC
        if (e.Key == Key.Escape && ColorPopup.CloseOpen()) { e.Handled = true; return; }
#endif
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        if (key == Key.Escape && CancelLayerDrag()) { e.Handled = true; return; }

        if (FilePage.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape) { HideFilePage(); e.Handled = true; }
#if MAC
            else if (ctrl && (key == Key.OemOpenBrackets || key == Key.Left && Keyboard.FocusedElement is not TextBox)) { HideFilePage(); e.Handled = true; }
#endif
            return;
        }
        if (Keyboard.FocusedElement is TextBox) { if (key == Key.Escape) { View.Focus(); e.Handled = true; } return; }

        if (key == Key.Space && !ctrl)
        {
            e.Handled = true;
            if (!View.SpaceDown) { View.SpaceDown = true; View.UpdateCursor(); }
            return;
        }

        if (ctrl)
        {
            switch (key)
            {
                case Key.Z when shift: Doc.Undo.Redo(); AfterUndo(); break;
                case Key.Z: Doc.Undo.Undo(); AfterUndo(); break;
                case Key.Y: Doc.Undo.Redo(); AfterUndo(); break;
                case Key.N when shift: DocOps.AddLayer(Doc); break;
                case Key.N: ShowNewDialog(); break;
                case Key.O: OpenDialog(); break;
                case Key.S when shift: _ = SaveAs(); break;
                case Key.S: _ = Save(); break;
                case Key.E when shift: ExportDialog(); break;
                case Key.E: QuickSave(); break;
                case Key.C: CopySel(); break;
                case Key.X: CutSel(); break;
                case Key.V: Paste(); break;
                case Key.A: DocOps.SelectAll(Doc); break;
                case Key.D: FloatOps.Commit(Doc); DocOps.Deselect(Doc); break;
                case Key.I when shift: DocOps.InvertSelection(Doc); break;
                case Key.J: if (Doc.Sel != null) DocOps.SelectionToLayer(Doc, false, Loc.T("main.undo_to_new_layer")); else DocOps.Duplicate(Doc); break;
                case Key.D0: case Key.NumPad0: View.Fit(); break;
                case Key.D1: case Key.NumPad1: View.ZoomAt(new SKPoint(View.PixelWidth / 2f, View.PixelHeight / 2f), 1); break;
                case Key.OemPlus: case Key.Add: View.ZoomStep(1); break;
                case Key.OemMinus: case Key.Subtract: View.ZoomStep(-1); break;
#if MAC
                case Key.OemComma: OpenSettings(); break;
                case Key.W: Close(); break;
                case Key.M: WindowState = WindowState.Minimized; break;
#endif
                default: return;
            }
            e.Handled = true;
            return;
        }

        if (!View.V3.Visible && View.Tool != null && View.Tool.Key(key, mods)) { e.Handled = true; return; }

        switch (key)
        {
            case Key.B: SelectBrush(TBrush.Kind == BrushKind.Eraser ? BrushKind.Brush : TBrush.Kind); break;
            case Key.E: SelectBrush(BrushKind.Eraser); break;
            case Key.V: SelectTool(TMove); break;
            case Key.M: SelectTool(TSelect); break;
            case Key.G: SelectTool(TFill); break;
            case Key.I: SelectTool(TPick); break;
            case Key.C: SelectTool(TCanvas); break;
            case Key.T: SelectTool(TText); break;
            case Key.X: SwapColors(); break;
            case Key.U: SelectTool(TVec); break;
            case Key.O: SelectTool(TObj); break;
            case Key.K: SelectTool(TCollage); break;
            case Key.W: SelectTool(TMagic); break;
            case Key.D3: case Key.NumPad3: Toggle3D(); break;
            case Key.Delete: case Key.Back:
                if (Doc.Sel != null) DocOps.DeleteSelection(Doc);
                else DeleteLayer();
                break;
            case Key.Escape:
            case Key.Enter:
                if (FloatOps.Commit(Doc)) View.InvalidateAll();
                else if (key == Key.Enter) return;
                else if (View.V3.Visible) Toggle3D();
                else if (Doc.Sel != null) DocOps.Deselect(Doc);
                else return;
                break;
            case Key.OemOpenBrackets: ChangeBrushSize(-1); break;
            case Key.OemCloseBrackets: ChangeBrushSize(1); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && View.SpaceDown) { View.SpaceDown = false; View.UpdateCursor(); e.Handled = true; }
    }

    public void SelectBrush(BrushKind k)
    {
        TBrush.Kind = k; Settings.Brush = k.ToString();
        if (View.Tool != TBrush) SelectTool(TBrush); else BuildOptions();
        View.Overlay.InvalidateVisual();
    }

    void ChangeBrushSize(int dir)
    {
        if (View.Tool != TBrush) return;
        float s = Settings.Size(TBrush.Kind);
        s = dir > 0 ? Math.Min(500, MathF.Max(s + 1, s * 1.15f)) : Math.Max(1, MathF.Min(s - 1, s / 1.15f));
        Settings.Sizes[TBrush.Kind.ToString()] = MathF.Round(s);
        SyncRibbon();
        View.Overlay.InvalidateVisual();
    }

    // ===================== window =====================

    void RestoreWindow()
    {
#if MAC
        Opened += (s, e) => FitToScreen();
#endif
        if (!double.IsNaN(Settings.WinX) && Settings.WinW > 400)
        {
#if MAC
            Position = new Avalonia.PixelPoint((int)Settings.WinX, (int)Settings.WinY);
#else
            Left = Settings.WinX; Top = Settings.WinY;
#endif
            Width = Settings.WinW; Height = Settings.WinH;
            WindowStartupLocation = WindowStartupLocation.Manual;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Settings.WinMax) WindowState = WindowState.Maximized;
    }

    void SaveWindow()
    {
        Settings.WinMax = WindowState == WindowState.Maximized;
#if MAC
        // a maximized or full-screen window keeps the last normal place
        if (WindowState == WindowState.Normal && Width > 0) { Settings.WinX = Position.X; Settings.WinY = Position.Y; Settings.WinW = Width; Settings.WinH = Height; }
#else
        var r = RestoreBounds;
        if (!r.IsEmpty) { Settings.WinX = r.Left; Settings.WinY = r.Top; Settings.WinW = r.Width; Settings.WinH = r.Height; }
#endif
        Settings.Save();
    }

    async void OnClosing(object sender, CancelEventArgs e)
    {
        // text still being typed counts as unsaved work. An error here must not let the window close without the question
        bool unsaved;
        try { if (Doc != null) CommitText(); unsaved = Doc?.Dirty == true; } catch { unsaved = true; }
        if (quitForUpdate) { SaveWindow(); return; } // keep the recovery file: the next start offers it back
        if (closingConfirmed || TestMode) { SaveWindow(); ClearRecovery(); return; }
        if (unsaved)
        {
            e.Cancel = true;
#if MAC
            try { Autosave(); } catch { autosaving = false; } // log-out and shutdown wait only so long for the answer: the recovery file has the work whatever happens
#endif
            int r = await Ask(Loc.T("main.save_changes_title"), Loc.T("main.save_changes_msg"), Loc.T("main.save"), Loc.T("main.dont_save"), Loc.T("common.cancel"));
            if (r == 2) return;
            if (r == 0 && !await Save()) return;
#if MAC
            while (autosaving) await Task.Delay(30); // otherwise a picture given up on purpose would be offered at the next start
#endif
            closingConfirmed = true;
            Close();
            if (IsVisible) closingConfirmed = false; // something kept the window open: ask again next time
            return;
        }
        SaveWindow();
        ClearRecovery();
    }

    public bool TestMode;
    bool quitForUpdate;

    /// <summary>"--quit" from the installer: unsaved work is written to the recovery file, then the window closes without asking.</summary>
    void QuitForInstaller()
    {
        if (quitForUpdate) return;
        quitForUpdate = true;
        try
        {
            ModalHost.Visibility = Visibility.Collapsed;
            CommitText();
            if (Doc != null && Doc.Dirty && !TestMode)
            {
                var snap = FileIO.Snap(Doc, true);
                try { Directory.CreateDirectory(Settings.RecoveryDir); FileIO.SaveProject(snap, RecoveryPath); }
                finally { snap.Dispose(); }
            }
        }
        catch { }
        PaintNotice.CloseAll();
        Close();
        if (IsVisible) quitForUpdate = false;
    }

    /// <summary>After the canvas is cropped/expanded, fit it if it overflows the screen.</summary>
    public void EnsureCanvasVisible()
    {
        // after cropping / enlarging, the new canvas is fitted to the screen and centered
        View.Fit();
        if (View.Tool == TCanvas) SyncRibbon();
    }


    public void OnLayerMoved() { }
}
