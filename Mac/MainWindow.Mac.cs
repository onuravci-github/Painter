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
    internal Task Close2() { DocOps.AddLayer(Doc); Close(); return Task.CompletedTask; }
    internal void TestMenuClose() => TestMenu?.Close();
    internal ContextMenu TestMenu;
    internal double ColumnWidth() => ((Grid)Content).ColumnDefinitions[1].Width.Value;
    internal void TestQuitForUpdate() => QuitForInstaller();
#endif
}
