using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkiaSharp;
using SPath = System.Windows.Shapes.Path;

namespace Painter;

/// <summary>What a notification shows. Thumb may be null (the app icon is used then).</summary>
public sealed class NoticeData
{
    public string Title, Body, Detail;
    public BitmapSource Thumb;
    public bool ThumbIsIcon;
    /// <summary>Clicking the card (outside the buttons).</summary>
    public Action Click;
    public List<(string label, Action act, bool primary)> Actions = new();
    /// <summary>Important notices still show in Do Not Disturb / Focus Assist (never during fullscreen apps).</summary>
    public bool Important;
    /// <summary>Longer text under the body (release notes), shown in a small scrollable "What's new" box.</summary>
    public string Notes;
    /// <summary>Seconds before the notice hides itself (0 = default: 6, or 8 with actions).</summary>
    public double Seconds;
    /// <summary>Detail line in warning red (something failed).</summary>
    public bool DetailIsError;
}

/// <summary>
/// Painter's own desktop notification: a small card at the bottom-right of the screen with a brush-stroke swipe behind the
/// title and a thumbnail of the picture. It never takes focus (WS_EX_NOACTIVATE), is not in the taskbar or Alt+Tab,
/// stacks with other notices, hides itself after a few seconds (hovering pauses the timer) and stays away in fullscreen
/// and Do Not Disturb. Users can turn it off in the settings menu ("Notifications").
/// </summary>
public sealed class PaintNotice : Window
{
    static readonly List<PaintNotice> open = new();
    /// <summary>Tests: set to show notices even when Windows is quiet; null = normal rules.</summary>
    public static bool? ForceShow;
    /// <summary>Last notice shown (tests take screenshots of it).</summary>
    public static PaintNotice Last { get; private set; }
    /// <summary>The "Notifications" setting (the main window points this at its own settings).</summary>
    public static Func<bool> Enabled = () => Settings.Load().Notifications;

    readonly NoticeData data;
    readonly Grid root;
    readonly Border card;
    readonly ScaleTransform swipeScale = new(0, 1);
    readonly ScaleTransform timerScale = new(1, 1);
    readonly TranslateTransform slide = new(40, 0);
    readonly DispatcherTimerLite timer;
    readonly double seconds;
    bool closing;

    static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    /// <summary>Shows a notice if notifications are on and Windows is not in a quiet state. Returns null if nothing was shown.</summary>
    public static PaintNotice Show(NoticeData d, bool force = false)
    {
        if (ForceShow != true && !force)
        {
            if (!Enabled()) return null;
            var q = QuietState.Now();
            if (q == QuietState.Level.Silent) return null;
            if (q == QuietState.Level.ImportantOnly && !d.Important) return null;
        }
        var n = new PaintNotice(d);
        open.Add(n);
        n.Closed += (s, e) => { open.Remove(n); foreach (var o in open) o.Place(); };
        n.Show();
        Last = n;
        return n;
    }

    public static void CloseAll() { foreach (var n in open.ToList()) n.Close(); }

    PaintNotice(NoticeData d)
    {
        data = d;
#if MAC
        WindowDecorations = Avalonia.Controls.WindowDecorations.None; TransparencyLevelHint = new[] { Avalonia.Controls.WindowTransparencyLevel.Transparent }; Background = Brushes.Transparent;
#else
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
#endif
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; Focusable = false;
        SizeToContent = SizeToContent.Height; Width = 404;
#if MAC
        Width = 470; // three buttons in one line
#endif
        FontSize = 13;
#if !MAC
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
#endif
        Title = AppPaths.AppName;
        seconds = d.Seconds > 0 ? d.Seconds : d.Actions.Count > 0 ? 8 : 6;

        // ---- left: thumbnail on a small "canvas" (white mat, slight tilt) or the app icon
        FrameworkElement thumb;
        if (d.Thumb != null && !d.ThumbIsIcon)
        {
            var img = new Image { Source = d.Thumb, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var inner = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = Checker(), Child = img };
            inner.Clip = new RectangleGeometry(new Rect(0, 0, 70, 70), 6, 6);
            inner.Width = inner.Height = 70;
            thumb = new Border
            {
                Width = 80, Height = 80, Background = Brushes.White, CornerRadius = new CornerRadius(9), Padding = new Thickness(5), Child = inner,
                RenderTransform = new RotateTransform(-3), RenderTransformOrigin = U.Rel(0.5, 0.5),
                Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.28, Direction = 270 }
            };
        }
        else
        {
            var img = new Image { Source = d.Thumb ?? AppIcon(), Width = 60, Height = 60 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            thumb = new Grid { Width = 80, Height = 80, Children = { Blob(), img } };
        }
        thumb.VerticalAlignment = VerticalAlignment.Top;
        thumb.Margin = new Thickness(0, 2, 0, 0);

        // ---- right: app line, title on a brush swipe, file name, detail, actions
        var sp = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        var appLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        appLine.Children.Add(Icons.Get("brush", 13, 1.8, U.Sub));
        appLine.Children.Add(new TextBlock { Text = AppPaths.AppName, FontSize = 11.5, Foreground = U.Sub, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(appLine);

        var titleGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 0) };
        var swipe = Swipe();
        swipe.RenderTransform = swipeScale;
        swipe.RenderTransformOrigin = U.Rel(0, 0.5);
        swipe.HorizontalAlignment = HorizontalAlignment.Left;
        var titleText = new TextBlock
        {
            Text = d.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["C.OnAccent"],
            Margin = new Thickness(12, 4, 18, 6), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240
        };
        // the swipe is as long as the title (plus its tail)
        titleText.SizeChanged += (s, e) => swipe.Width = e.NewSize.Width + 30;
        swipe.Width = 60;
        titleGrid.Children.Add(swipe);
        titleGrid.Children.Add(titleText);
        sp.Children.Add(titleGrid);
        if (!string.IsNullOrEmpty(d.Body))
            sp.Children.Add(new TextBlock { Text = d.Body, Foreground = U.Ink, FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxHeight = 36, LineHeight = 17 });
        if (!string.IsNullOrEmpty(d.Detail))
            sp.Children.Add(new TextBlock { Text = d.Detail, Foreground = d.DetailIsError ? new SolidColorBrush(Color.FromRgb(0xE0, 0x56, 0x5B)) : U.Sub, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(d.Notes))
        {
            sp.Children.Add(new TextBlock { Text = Loc.T("update.whats_new"), Foreground = U.Sub, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 3) });
            sp.Children.Add(new Border
            {
                Background = U.BtnBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 6, 7),
                Child = new ScrollViewer
                {
                    MaxHeight = 92, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
                    Content = new TextBlock { Text = d.Notes, Foreground = U.Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 17 }
                }
            });
        }
        if (d.Actions.Count > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
#if MAC
            row.LineSpacing = 6; // longer button texts may need a second line
            row.HorizontalAlignment = HorizontalAlignment.Right;
            foreach (var (label, act, primary) in Enumerable.Reverse(d.Actions)) // the action stands at the right
#else
            foreach (var (label, act, primary) in d.Actions)
#endif
            {
                var b = new Button { Style = U.S(primary ? "PrimaryBtn" : "FlatBtn"), Content = label, Padding = new Thickness(12, 5, 12, 6), Margin = new Thickness(0, 0, 8, 0), FontSize = 12.5, Focusable = false };
#if MAC
                b.FontSize = 13; b.MinHeight = 28;
#endif
                var a = act;
                b.Click += (s, e) => { e.Handled = true; try { a?.Invoke(); } catch { } Dismiss(); };
                row.Children.Add(b);
            }
            sp.Children.Add(row);
        }

        var body = new Grid { Margin = new Thickness(16, 16, 14, 16) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(sp, 1);
        body.Children.Add(thumb);
        body.Children.Add(sp);

        var close = new Button { Style = U.S("IconBtn"), Content = Icons.Get("close", 12, 2, U.Sub), Width = 28, Height = 28, Focusable = false, ToolTip = Loc.T("notice.close"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 8, 0) };
        close.Click += (s, e) => { e.Handled = true; Dismiss(); };

        // time left: a thin paint line at the bottom that dries up
        var line = new Border
        {
            Height = 3, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(1.5), Background = AccentGradient(), Opacity = 0.75,
            RenderTransform = timerScale, RenderTransformOrigin = U.Rel(0, 0.5)
        };

        var inside = new Grid { Children = { body, close, line } };
        card = new Border
        {
            Background = U.Card, BorderBrush = U.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Child = inside,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.32, Direction = 270 }, Cursor = d.Click != null ? Cursors.Hand : Cursors.Arrow
        };
        card.MouseLeftButtonUp += (s, e) =>
        {
            if (e.OriginalSource is DependencyObject o && FindParent<Button>(o) != null) return;
            try { data.Click?.Invoke(); } catch { }
            Dismiss();
        };
        root = new Grid { Margin = new Thickness(18, 14, 18, 18), Children = { card }, RenderTransform = slide };
        Content = root;

        timer = new DispatcherTimerLite(this, seconds, Dismiss, f => timerScale.ScaleX = f);
        MouseEnter += (s, e) => timer.Pause();
        MouseLeave += (s, e) => timer.Resume();

#if !MAC
        SourceInitialized += (s, e) => NoActivate();
#endif
        Loaded += (s, e) => { Place(); Appear(); };
        if (ReduceMotion) { swipeScale.ScaleX = 1; slide.X = 0; }
        else Opacity = 0;
    }

    // ===================== look =====================

    static Brush AccentGradient()
    {
        var a = (U.Accent as SolidColorBrush)?.Color ?? Colors.SlateBlue;
        var b = (Application.Current.Resources["C.Accent2"] as SolidColorBrush)?.Color ?? a;
        return U.Grad(a, b, 0);
    }

    /// <summary>A dry-brush swipe: thick rounded head, ragged tapering tail with a few bristle streaks (stretched to the title).</summary>
    static FrameworkElement Swipe()
    {
        var g = new Grid();
        var fill = AccentGradient();
        g.Children.Add(new SPath
        {
            Data = Geometry.Parse("M3,15 C2,7 9,3 22,3 C45,2 70,3 88,5 C93,5.5 97,6 99,8 L96,10 L100,12 L95,14 L99,17 L94,19 L97,22 C90,25 70,27 45,27 C25,27.5 10,27 5,24 C2,22 3,18 3,15 Z"),
            Fill = fill, Stretch = Stretch.Fill
        });
        // glossy highlight along the top edge
        g.Children.Add(new SPath
        {
            Data = Geometry.Parse("M8,8 C30,5.5 60,5.5 85,7.5"), Stroke = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)), StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Stretch = Stretch.Fill, Margin = new Thickness(6, 3, 18, 18)
        });
        return g;
    }

    /// <summary>Soft paint blob behind the app icon.</summary>
    static FrameworkElement Blob()
    {
        var a = (U.Accent as SolidColorBrush)?.Color ?? Colors.SlateBlue;
        var g = U.Radial(0.5, 0.5, 0.5, 0.5, 0.5);
        g.GradientStops.Add(new GradientStop(Color.FromArgb(70, a.R, a.G, a.B), 0)); g.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        return new SPath
        {
            Data = Geometry.Parse("M40,6 C58,4 74,16 74,36 C75,55 62,74 40,73 C20,74 5,60 6,40 C6,22 20,7 40,6 Z"),
            Fill = g, Width = 80, Height = 80, Stretch = Stretch.Fill
        };
    }

    static Brush Checker() => U.CheckerBrush(12, "#E3E6EA");

    static BitmapSource appIcon;
    static BitmapSource AppIcon()
    {
        if (appIcon != null) return appIcon;
        try
        {
#if MAC
            appIcon = U.AppPicture();
#else
            var dec = new IconBitmapDecoder(new Uri("pack://application:,,,/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            appIcon = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
#endif
        }
        catch { }
        return appIcon;
    }

    static T FindParent<T>(DependencyObject o) where T : DependencyObject
    {
        while (o != null && o is not T) o = U.ParentOf(o);
        return o as T;
    }

    // ===================== placement and motion =====================

    void Place()
    {
        var wa = WorkAreaDip();
        double y = wa.Bottom;
        foreach (var n in open)
        {
            if (n == this) break;
            y -= n.ActualHeight - 22;
        }
#if MAC
        double k = DesktopScaling; // window positions on a Mac are in points, also on Retina screens
        Position = new Avalonia.PixelPoint((int)((wa.Right - ActualWidth + 6) * k), (int)((y - ActualHeight + 8) * k));
#else
        Left = wa.Right - ActualWidth + 6;
        Top = y - ActualHeight + 8;
#endif
    }

    /// <summary>Work area (DIPs) of the monitor that shows Painter's active window, otherwise the one under the mouse.</summary>
    Rect WorkAreaDip()
    {
#if !MAC
        try
        {
            IntPtr owner = IntPtr.Zero;
            foreach (Window w in Application.Current.Windows) if (w != this && w is not PaintNotice && w.IsVisible) { owner = new WindowInteropHelper(w).Handle; if (w.IsActive) break; }
            IntPtr mon = owner != IntPtr.Zero ? MonitorFromWindow(owner, 2) : IntPtr.Zero;
            if (mon == IntPtr.Zero && GetCursorPos(out var pt)) mon = MonitorFromPoint(pt, 2);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
            {
                var src = PresentationSource.FromVisual(this);
                var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var tl = m.Transform(new Point(mi.rcWork.Left, mi.rcWork.Top));
                var br = m.Transform(new Point(mi.rcWork.Right, mi.rcWork.Bottom));
                return new Rect(tl, br);
            }
        }
        catch { }
#endif
        return SystemParameters.WorkArea;
    }

    void Appear()
    {
        timer.Start();
        if (ReduceMotion) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        swipeScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(460)) { BeginTime = TimeSpan.FromMilliseconds(140), EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } });
    }

    public void Dismiss()
    {
        if (closing) return;
        closing = true;
        timer.Stop();
        if (ReduceMotion) { Close(); return; }
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        a.Completed += (s, e) => Close();
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(30, TimeSpan.FromMilliseconds(180)));
        BeginAnimation(OpacityProperty, a);
    }

    /// <summary>Stops the countdown (tests: keep the notice still for a screenshot).</summary>
    public void Hold() { timer.Stop(); swipeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); swipeScale.ScaleX = 1; slide.BeginAnimation(TranslateTransform.XProperty, null); slide.X = 0; BeginAnimation(OpacityProperty, null); Opacity = 1; }

#if !MAC
    /// <summary>The window's own native handle has WS_EX_NOACTIVATE (clicks never take focus) and WS_EX_TOOLWINDOW (no Alt+Tab).</summary>
    void NoActivate()
    {
        var h = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(h, GWL_EXSTYLE);
        SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public bool HasNoActivateStyle => (GetWindowLong(new WindowInteropHelper(this).Handle, GWL_EXSTYLE) & WS_EX_NOACTIVATE) != 0;

    /// <summary>Renders the notice at a given DPI scale (tests: screenshots at 100% and 150%).</summary>
    public void SaveImage(string path, double scale)
    {
        int w = (int)Math.Ceiling(ActualWidth * scale), h = (int)Math.Ceiling(ActualHeight * scale);
        var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x63, 0x73)), null, new Rect(0, 0, ActualWidth, ActualHeight));
        rtb.Render(bg);
        rtb.Render((Visual)Content); // drawn at its own offset (margin) inside the window
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }
#endif

    // ===================== helpers for callers =====================

    /// <summary>Small thumbnail of a picture file (null if it can't be read).</summary>
    public static BitmapSource ThumbOf(string path, int max = 200)
    {
        try
        {
            using var b = FileIO.IsProject(path) ? FileIO.ReadPreview(path) : Pix.Load(path);
            return b == null ? null : ThumbOf(b, max);
        }
        catch { return null; }
    }

    public static BitmapSource ThumbOf(SKBitmap b, int max = 200)
    {
        float s = Math.Min(1f, max / (float)Math.Max(b.Width, b.Height));
        using var small = Pix.New(Math.Max(1, (int)(b.Width * s)), Math.Max(1, (int)(b.Height * s)));
        using (var c = new SKCanvas(small))
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High })
            c.DrawBitmap(b, new SKRect(0, 0, small.Width, small.Height), p);
        return Pix.ToBitmapSource(small);
    }

    public static string SizeText(long bytes) =>
        bytes >= 1024 * 1024 ? Loc.F("notice.mb", bytes / 1048576.0) : Loc.F("notice.kb", Math.Max(1, bytes / 1024.0));

#if MAC
    public static void OpenFile(string path) => MacNative.Open(path);
    public static void ShowInFolder(string path) => MacNative.Reveal(path);
#else
    public static void OpenFile(string path) { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } }
    public static void ShowInFolder(string path) { try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } }
#endif

#if !MAC
    // ===================== native =====================

    const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, int flags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

#endif
    /// <summary>Countdown that can pause (hover) and reports the remaining fraction for the paint line.</summary>
    sealed class DispatcherTimerLite
    {
        readonly System.Windows.Threading.DispatcherTimer t;
        readonly double total; double left; DateTime last;
        readonly Action done; readonly Action<double> tick;
        bool running;
        public DispatcherTimerLite(Window w, double seconds, Action done, Action<double> tick)
        {
            total = left = seconds; this.done = done; this.tick = tick;
            t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal, w.Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
            t.Tick += (s, e) =>
            {
                var now = DateTime.UtcNow; left -= (now - last).TotalSeconds; last = now;
                tick(Math.Max(0, left / total));
                if (left <= 0) { Stop(); done(); }
            };
        }
        public void Start() { running = true; last = DateTime.UtcNow; t.Start(); }
        public void Stop() { running = false; t.Stop(); }
        public void Pause() { if (running) t.Stop(); }
        public void Resume() { if (running) { last = DateTime.UtcNow; t.Start(); } }
    }
}

/// <summary>Whether Windows says the user should not be disturbed right now.</summary>
public static class QuietState
{
    public enum Level { Normal, ImportantOnly, Silent }

    /// <summary>Test hook: forces a level (null = ask Windows).</summary>
    public static Level? Override;

    public static Level Now()
    {
        if (Override is Level o) return o;
        try
        {
#if !MAC
            // 2 = busy (fullscreen app), 3 = fullscreen Direct3D game/video, 4 = presentation mode → nothing pops up
            if (SHQueryUserNotificationState(out int s) == 0 && s is 2 or 3 or 4) return Level.Silent;
#endif
        }
        catch { }
#if MAC
        return Level.Normal; // macOS keeps other windows away from full-screen apps by itself
#else
        return FocusAssistOn() ? Level.ImportantOnly : Level.Normal;
#endif
    }

#if !MAC
    /// <summary>
    /// Do Not Disturb / Focus Assist (Windows 10/11). There is no public API; this reads the shell's WNF state
    /// "quiet hours profile" (0 = off, 1 = priority only, 2 = alarms only). Any failure counts as off.
    /// </summary>
    static bool FocusAssistOn()
    {
        try
        {
            var state = new WNF_STATE_NAME { Data0 = 0xA3BF1C75, Data1 = 0x0D83063E };
            int size = 4; int value = 0;
            int r = NtQueryWnfStateData(ref state, IntPtr.Zero, IntPtr.Zero, out _, ref value, ref size);
            return r == 0 && value > 0;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] struct WNF_STATE_NAME { public uint Data0, Data1; }
    [DllImport("ntdll.dll")] static extern int NtQueryWnfStateData(ref WNF_STATE_NAME name, IntPtr typeId, IntPtr scope, out uint changeStamp, ref int buffer, ref int bufferSize);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
#endif
}
