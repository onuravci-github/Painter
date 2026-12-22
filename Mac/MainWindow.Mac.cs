using SkiaSharp;

namespace Painter;

/// <summary>What only the Mac window has: the menu bar's commands, files from Finder, picture resizing without the Explorer menu.</summary>
public partial class MainWindow
{
    TranslateTransform ToastShift => ToastBox.Shift;

    internal void OpenSettings() => ShowThemeMenu(TopRight);
    /// <summary>A question or a system dialog is up: menu bar commands and files from Finder have to wait.</summary>
    bool Blocked => ModalOpen || FilePick.IsOpen;
    /// <summary>Runs a menu bar command unless something else has to be answered first.</summary>
    internal void Menu(Action a) { if (!Blocked && IsVisible) a(); }
    internal void MenuUndo(bool redo) { if (redo) Doc.Undo.Redo(); else Doc.Undo.Undo(); AfterUndo(); }
    internal void MenuCopy() => CopySel();
    internal void MenuCut() => CutSel();
    internal void MenuPaste() => Paste();
    internal void MenuSelect(int what) { if (what == 0) DocOps.SelectAll(Doc); else if (what == 2) DocOps.InvertSelection(Doc); else { FloatOps.Commit(Doc); DocOps.Deselect(Doc); } }
    internal void MenuActualSize() => View.ZoomAt(new SKPoint(View.PixelWidth / 2f, View.PixelHeight / 2f), 1);

    /// <summary>Parts that are built once and would keep the old theme's colors: the zoom text and the thin lines.</summary>
    void ThemeLines()
    {
        zoomText.Foreground = U.Ink;
        foreach (var b in ZoomRow.Children.Concat(DrawRow.Children).OfType<Border>()) b.Background = U.Line;
    }

    /// <summary>
    /// The buttons of a question the Mac way: Cancel left, the action right; a third choice ("Don't Save") alone at the far left.
    /// The numbers stay the ones of the shared code: 0 = the action, last = cancel.
    /// </summary>
    StackPanel DialogRow(string[] buttons, Action<int> done, bool risky)
    {
        Button B(int i)
        {
            var b = U.Btn(buttons[i], null, () => done(i), i == 0);
            b.Style = U.S("Dialog"); if (i == 0 && risky) b.Style = U.S("Danger");
            b.Margin = new Thickness(8, 0, 0, 0);
            return b;
        }
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, ColumnDefinitions = new("Auto,*,Auto") };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 0) };
        if (buttons.Length > 1) right.Children.Add(B(buttons.Length - 1));
        right.Children.Add(B(0));
        Grid.SetColumn(right, 2); g.Children.Add(right);
        if (buttons.Length > 2) { var third = B(1); third.Margin = default; g.Children.Add(third); }
        return new StackPanel { Margin = new Thickness(0, 22, 0, 0), Children = { g } };
    }

    /// <summary>The window lies between the menu bar and the Dock, title bar included, also when the screen has become smaller since last time.</summary>
    void FitToScreen()
    {
        if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } s) return;
        const double Title = 28;
        double k = DesktopScaling, w = s.WorkingArea.Width / k, h = s.WorkingArea.Height / k - Title;
        if (w < 300 || h < 300) return;
        MinWidth = Math.Min(MinWidth, w); MinHeight = Math.Min(MinHeight, h);
        Width = Math.Min(Width, w); Height = Math.Min(Height, h);
        var a = s.WorkingArea; int pw = (int)(Width * k), ph = (int)((Height + Title) * k);
        Position = new Avalonia.PixelPoint(Math.Clamp(Position.X, a.X, Math.Max(a.X, a.Right - pw)), Math.Clamp(Position.Y, a.Y, Math.Max(a.Y, a.Bottom - ph)));
    }
    internal void MenuPasteNew() => PasteAsNew();

    internal async Task OpenFromFinder(List<string> files)
    {
        while (Blocked) await Task.Delay(200);
        if (!await OpenPath(files[0])) return;
        if (files.Count > 1) AddFilesAsLayers(files.Skip(1).Where(f => FileIO.IsImage(f) || FileIO.IsProject(f)), null);
    }
    /// <summary>Pictures are being resized: an update has to wait for them.</summary>
    bool Resizing => resizer is { Busy: true };

    ResizeWindow resizer;
    /// <summary>File → Resize pictures…: pick pictures, then the same small window the Explorer menu opens on Windows.</summary>
    internal async void ResizePictures()
    {
        var files = await FilePick.Open(this, ImageFilter, true);
        if (files.Length > 0) ShowResizer(files);
    }
    internal ResizeWindow ShowResizer(IEnumerable<string> files)
    {
        if (resizer != null) { resizer.AddFiles(files); resizer.Activate(); return resizer; }
        resizer = new ResizeWindow(files);
        resizer.Closed += (_, _) => resizer = null;
        resizer.Show(this);
        return resizer;
    }

#if LOCAL_TESTS
    internal bool TestModal => ModalOpen;
    /// <summary>The title of the open question.</summary>
    internal string TestQuestion => !ModalOpen ? null : Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(ModalHost).OfType<Avalonia.Controls.TextBlock>().FirstOrDefault()?.Text;
    /// <summary>Presses a button of the open question by its text.</summary>
    internal bool TestAnswer(string text) { var b = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(ModalHost).OfType<Button>().FirstOrDefault(x => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(x).OfType<Avalonia.Controls.TextBlock>().Any(t => t.Text == text)); b?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return b != null; }
    internal static string TestRecovery => FoundRecovery;
    internal void TestCloseModal() { if (cancelAsk != null) cancelAsk(); else CloseModal(); }
    internal bool TestClosing => closingConfirmed;
    internal Task<int> TestRisky() => AskRisky(Loc.T("file.replace_title"), Loc.F("file.replace_msg", "İstanbul.png", "~/Pictures"), Loc.T("file.replace"), Loc.T("file.save_copy"), Loc.T("common.cancel"));
    internal void TestFit() => FitToScreen();
    internal Task Close2() { DocOps.AddLayer(Doc); Close(); return Task.CompletedTask; }
    internal void TestMenuClose() => TestMenu?.Close();
    internal ContextMenu TestMenu;
    internal double ColumnWidth() => ((Grid)Content).ColumnDefinitions[1].Width.Value;
    internal void TestQuitForUpdate() => QuitForInstaller();
#endif
}
