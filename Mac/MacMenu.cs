using Avalonia.Controls;
using Avalonia.Input;
using AKey = Avalonia.Input.Key;
using ATextBox = Avalonia.Controls.TextBox;

namespace Painter;

/// <summary>
/// The menu bar at the top of the screen. Items with a key have a Gesture: macOS presses them by itself. The window's own key handler
/// (MainWindow.OnKeyDown) knows the same keys, for the preview and in case a key does not reach the menu; FirstTime makes sure each press counts once.
/// </summary>
static class MacMenu
{
    static readonly KeyModifiers Cmd = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    static KeyGesture G(AKey k, KeyModifiers more = 0) => new(k, Cmd | more);

    // ---------- each key once ----------

    static readonly HashSet<(AKey, KeyModifiers)> keys = new();
    static (AKey, KeyModifiers) last; static bool lastByMenu; static double lastEvent;
    /// <summary>When macOS recorded the key press being handled: the same number both times it arrives, another one for every other press. 0 = unknown.</summary>
    internal static Func<double> EventTime = MacNative.EventTime;

    /// <summary>The menu bar or the window: false if the other one has already handled this very press.</summary>
    static bool Mine((AKey, KeyModifiers) key, bool byMenu)
    {
        if (Done(key, byMenu)) return false;
        last = key; lastByMenu = byMenu; lastEvent = EventTime(); return true;
    }
    static bool Done((AKey, KeyModifiers) key, bool byMenu) => last == key && lastByMenu != byMenu && lastEvent != 0 && lastEvent == EventTime();

    /// <summary>Asked by a window for every key before it acts on it.</summary>
    public static bool FirstTime(Avalonia.Controls.Window w, KeyEventArgs e)
    {
        var key = (e.Key, e.KeyModifiers);
        if (!keys.Contains(key)) return true;
        if (Focused(w) is { } t)
        {
            // in a text field its own keys do what the Edit menu does; the others are still the menu's
            if (TextAct(key) is not { } act) return !Done(key, false);
            if (Mine(key, false)) act(t);
            return false;
        }
        return Mine(key, false);
    }

    static Action<ATextBox> TextAct((AKey, KeyModifiers) key) =>
        key == (AKey.Z, Cmd) ? t => t.Undo() : key == (AKey.Z, Cmd | KeyModifiers.Shift) ? t => t.Redo() : key == (AKey.X, Cmd) ? t => t.Cut() :
        key == (AKey.C, Cmd) ? t => t.Copy() : key == (AKey.V, Cmd) ? t => t.Paste() : key == (AKey.A, Cmd) ? t => t.SelectAll() : null;

    static NativeMenuItem Item(string text, KeyGesture g, Action a)
    {
        // menu texts start every word with a capital letter on a Mac: "Save As…", "Farklı Kaydet…"
        text = string.Join(' ', text.Split(' ').Select((t, n) => t.Length == 0 || n > 0 && t is "for" or "to" or "in" or "as" ? t : Loc.Upper(t[..1]) + t[1..]));
        var i = new NativeMenuItem(text) { Gesture = g };
        if (g != null) keys.Add((g.Key, g.KeyModifiers));
        i.Click += (_, _) => { if (g == null || Mine((g.Key, g.KeyModifiers), true)) a(); };
        return i;
    }
    static NativeMenuItem Sub(string text, params NativeMenuItemBase[] items) { var m = new NativeMenu(); foreach (var i in items) m.Add(i); return new NativeMenuItem(text) { Menu = m }; }
    static NativeMenuItemSeparator Sep() => new();

    // ---------- the app's own menu ----------

    public static void App(App app)
    {
        void With(Action<MainWindow> a) { if (Painter.App.Main is { } w) { w.BringToFront(); a(w); } }
        NativeMenu.SetMenu(app, new NativeMenu
        {
            Item(Loc.T("mac.menu.about"), null, MacNative.ShowAbout), Sep(),
            Item(Loc.T("mac.menu.settings"), G(AKey.OemComma), () => With(w => w.Menu(w.OpenSettings))),
            Item(Loc.T("mac.menu.updates"), null, () => With(w => _ = w.CheckForUpdates(true))),
        });
    }

    /// <summary>Avalonia adds Services, Hide, Hide Others, Show All and Quit to the same menu, always in English: named like the rest here.</summary>
    public static void Translate(Avalonia.Application app)
    {
        foreach (var i in NativeMenu.GetMenu(app).Items.OfType<NativeMenuItem>())
        {
            string key = i.Header switch { "Services" => "services", "Hide Others" => "hide_others", "Show All" => "show_all", "Quit" or "Quit Painter" => "quit", "Hide Painter" => "hide", _ => null };
            if (key == null) continue;
            if (key == "hide_others") i.Gesture = new KeyGesture(AKey.H, KeyModifiers.Meta | KeyModifiers.Alt); // Avalonia gives it ⌥⌘Q
            i.Header = Loc.T("mac.menu." + key);
        }
    }

    // ---------- File, Edit, View, Window ----------

    static ATextBox Focused(Avalonia.Controls.Window w) => w.FocusManager?.GetFocusedElement() as ATextBox;

    /// <summary>Edit commands: in a text field they mean its text, otherwise the picture.</summary>
    static NativeMenuItem Edit(Avalonia.Controls.Window w, bool more)
    {
        NativeMenuItem E(string key, KeyGesture g, Action<MainWindow> picture) => Item(Loc.T(key), g, () =>
        {
            if (Focused(w) is { } t) { if (g != null) TextAct((g.Key, g.KeyModifiers))?.Invoke(t); }
            else if (w is MainWindow m && picture != null) m.Menu(() => { if (!m.FilePageOpen) picture(m); });
        });
        var l = new List<NativeMenuItemBase>
        {
            E("top.undo", G(AKey.Z), m => m.MenuUndo(false)), E("top.redo", G(AKey.Z, KeyModifiers.Shift), m => m.MenuUndo(true)), Sep(),
            E("mac.menu.cut", G(AKey.X), m => m.MenuCut()), E("mac.menu.copy", G(AKey.C), m => m.MenuCopy()), E("mac.menu.paste", G(AKey.V), m => m.MenuPaste()),
        };
        if (more) l.Add(E("file.paste_as_new", null, m => m.MenuPasteNew()));
        l.Add(Sep()); l.Add(E("mac.menu.select_all", G(AKey.A), m => m.MenuSelect(0)));
        if (more) { l.Add(E("mac.menu.deselect", G(AKey.D), m => m.MenuSelect(1))); l.Add(E("mac.menu.invert", G(AKey.I, KeyModifiers.Shift), m => m.MenuSelect(2))); }
        return Sub(Loc.T("mac.menu.edit"), l.ToArray());
    }

    static NativeMenuItem Window_(Avalonia.Controls.Window w)
    {
        void Zoom() { if (w.CanResize && w.WindowState != WindowState.FullScreen) w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
        var min = Item(Loc.T("mac.menu.minimize"), G(AKey.M), () => w.WindowState = WindowState.Minimized);
        return w.CanResize ? Sub(Loc.T("mac.menu.window"), min, Item(Loc.T("mac.menu.zoom"), null, Zoom)) : Sub(Loc.T("mac.menu.window"), min);
    }

    public static void Window(MainWindow w)
    {
        NativeMenuItem I(string text, KeyGesture g, Action a) => Item(text, g, () => w.Menu(a));
        // these need the picture in sight
        NativeMenuItem V(string key, KeyGesture g, Action a) => I(Loc.T(key), g, () => { if (!w.FilePageOpen) a(); });
        NativeMenu.SetMenu(w, new NativeMenu
        {
            Sub(Loc.T("mac.menu.file"),
                I(Loc.T("file.new"), G(AKey.N), w.ShowNewDialog), I(Loc.T("file.open"), G(AKey.O), w.OpenDialog), Sep(),
                I(Loc.T("mac.menu.save"), G(AKey.S), () => _ = w.Save()), I(Loc.T("file.save_as"), G(AKey.S, KeyModifiers.Shift), () => _ = w.SaveAs()),
                I(Loc.T("file.quick_save"), G(AKey.E), () => _ = w.QuickSave()), I(Loc.T("file.other_format"), G(AKey.E, KeyModifiers.Shift), w.ExportDialog), Sep(),
                I(Loc.T("mac.resize"), null, w.ResizePictures), Sep(),
                Item(Loc.T("mac.menu.close"), G(AKey.W), w.Close)),
            Edit(w, true),
            Sub(Loc.T("mac.menu.view"),
                V("mac.menu.fit", G(AKey.D0), () => w.View.Fit()), V("mac.menu.actual", G(AKey.D1), w.MenuActualSize), V("mac.menu.zoom_in", G(AKey.OemPlus), () => w.View.ZoomStep(1)), V("mac.menu.zoom_out", G(AKey.OemMinus), () => w.View.ZoomStep(-1)), Sep(),
                V("mac.menu.view3d", null, w.Toggle3D)),
            Window_(w),
        });
    }

    /// <summary>For the small windows: close, the text commands, minimize.</summary>
    public static void Small(Avalonia.Controls.Window w)
    {
        NativeMenu.SetMenu(w, new NativeMenu { Sub(Loc.T("mac.menu.file"), Item(Loc.T("mac.menu.close"), G(AKey.W), w.Close)), Edit(w, false), Window_(w) });
        w.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!FirstTime(w, e)) { e.Handled = true; return; }
            if (e.KeyModifiers != Cmd) return;
            if (e.Key == AKey.W) { e.Handled = true; w.Close(); }
            else if (e.Key == AKey.M) { e.Handled = true; w.WindowState = WindowState.Minimized; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

#if LOCAL_TESTS
    /// <summary>Tests: every text in a menu, and a click on the item with this text.</summary>
    internal static IEnumerable<NativeMenuItem> All(NativeMenu m) => m.Items.OfType<NativeMenuItem>().SelectMany(i => i.Menu == null ? new[] { i } : new[] { i }.Concat(All(i.Menu)));
#endif
}
