using Avalonia.Controls;

namespace Painter;

/// <summary>The menu bar at the top of the screen. The shortcuts themselves are handled by the window (MainWindow.OnKeyDown).</summary>
static class MacMenu
{
    static NativeMenuItem I(string text, Action a) { var i = new NativeMenuItem(text); i.Click += (_, _) => a(); return i; }

    public static void App(App app) => NativeMenu.SetMenu(app, new NativeMenu
    {
        I(Loc.T("mac.menu.settings"), () => { Painter.App.Main?.BringToFront(); Painter.App.Main?.Menu(Painter.App.Main.OpenSettings); }),
        I(Loc.T("update.check_now"), () => { Painter.App.Main?.BringToFront(); _ = Painter.App.Main?.CheckForUpdates(true); })
    });

    public static void Window(MainWindow w)
    {
        NativeMenuItem I(string text, Action a) => MacMenu.I(text, () => w.Menu(a));
        NativeMenuItem Sub(string text, params NativeMenuItemBase[] items) { var m = new NativeMenu(); foreach (var i in items) m.Add(i); return new NativeMenuItem(text) { Menu = m }; }
        NativeMenuItemSeparator Sep() => new();

        var bar = new NativeMenu
        {
            Sub(Loc.T("mac.menu.file"), I(Loc.T("file.new"), w.ShowNewDialog), I(Loc.T("file.open"), w.OpenDialog), Sep(),
                I(Loc.T("file.save_project"), () => _ = w.Save()), I(Loc.T("file.save_as"), () => _ = w.SaveAs()), I(Loc.T("file.quick_save"), () => _ = w.QuickSave()), I(Loc.T("file.other_format"), w.ExportDialog), Sep(),
                I(Loc.T("mac.resize"), w.ResizePictures)),
            Sub(Loc.T("mac.menu.edit"), I(Loc.T("top.undo"), () => w.MenuUndo(false)), I(Loc.T("top.redo"), () => w.MenuUndo(true)), Sep(), I(Loc.T("mac.menu.copy"), w.MenuCopy), I(Loc.T("file.paste_as_new"), w.MenuPasteNew)),
            Sub(Loc.T("mac.menu.view"), I(Loc.T("mac.menu.fit"), () => w.View.Fit()), I(Loc.T("mac.menu.zoom_in"), () => w.View.ZoomStep(1)), I(Loc.T("mac.menu.zoom_out"), () => w.View.ZoomStep(-1)), I(Loc.T("mac.menu.view3d"), w.Toggle3D)),
        };
        NativeMenu.SetMenu(w, bar);
    }
}
