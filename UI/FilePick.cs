#if MAC
using Avalonia.Platform.Storage;
#else
using Microsoft.Win32;
using System.Windows;
#endif

namespace Painter;

/// <summary>The system's open / save dialogs. Filters are written the Windows way: "Pictures|*.png;*.jpg|All files|*.*".</summary>
public static class FilePick
{
#if MAC
    /// <summary>A system dialog is up: the menu bar and Finder still work then, and must wait.</summary>
    public static bool IsOpen { get; private set; }

    static List<FilePickerFileType> Types(string filter)
    {
        var p = filter.Split('|');
        var l = new List<FilePickerFileType>();
        for (int i = 0; i + 1 < p.Length; i += 2)
        {
            // the pattern in brackets is a Windows habit; the Mac dialog shows only the name
            int b = p[i].IndexOf(" (*", StringComparison.Ordinal);
            l.Add(new FilePickerFileType(b > 0 ? p[i][..b] : p[i]) { Patterns = p[i + 1].Split(';') });
        }
        return l;
    }

    static async Task<IStorageFolder> Folder(Window w, string dir)
    {
        try { return string.IsNullOrEmpty(dir) || !Directory.Exists(dir) ? null : await w.StorageProvider.TryGetFolderFromPathAsync(dir); } catch { return null; }
    }

    public static async Task<string[]> Open(Window w, string filter, bool many)
    {
        if (IsOpen) return Array.Empty<string>();
        IReadOnlyList<IStorageFile> r;
        IsOpen = true;
        try { r = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = many, FileTypeFilter = Types(filter) }); }
        finally { IsOpen = false; }
        return r.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray();
    }

    /// <summary>The chosen path or null. The dialog asks before replacing a file.</summary>
    public static async Task<string> Save(Window w, string dir, string name, string filter, int filterIndex, string ext)
    {
        if (IsOpen) return null;
        var types = Types(filter);
        SaveFilePickerResult r;
        IsOpen = true;
        try { r = await w.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name, DefaultExtension = ext, FileTypeChoices = types, SuggestedFileType = types[Math.Clamp(filterIndex - 1, 0, types.Count - 1)],
            ShowOverwritePrompt = true, SuggestedStartLocation = await Folder(w, dir)
        }); }
        finally { IsOpen = false; }
        var path = r.File?.TryGetLocalPath();
        if (path == null) return null;
        var full = WithExtension(path, types, r.SelectedFileType, ext);
        // the dialog asked about the name it knew: a name completed here must not replace another file
        return full == path ? path : MainWindow.UniquePath(Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full), Path.GetExtension(full));
    }

    /// <summary>Adds the extension of the chosen file type when the typed name has none of the offered ones.</summary>
    internal static string WithExtension(string path, List<FilePickerFileType> types, FilePickerFileType chosen, string ext)
    {
        var have = Path.GetExtension(path).ToLowerInvariant();
        if (have.Length > 1 && types.Any(t => t.Patterns.Any(p => p == "*" + have || p == "*.*"))) return path;
        if (have == ".jpeg" && types.Any(t => t.Patterns.Contains("*.jpg"))) return path;
        return path + (chosen?.Patterns?.FirstOrDefault(p => p.StartsWith("*.") && p != "*.*")?[1..] ?? "." + ext);
    }

    public static void OpenFolder(string dir) => MacNative.Open(dir);
#else
    public static Task<string[]> Open(Window w, string filter, bool many)
    {
        var dlg = new OpenFileDialog { Filter = filter, Multiselect = many };
        return Task.FromResult(dlg.ShowDialog(w) == true ? dlg.FileNames : Array.Empty<string>());
    }

    /// <summary>The chosen path or null. The dialog asks before replacing a file.</summary>
    public static Task<string> Save(Window w, string dir, string name, string filter, int filterIndex, string ext)
    {
        var dlg = new SaveFileDialog { Filter = filter, FilterIndex = filterIndex, FileName = name, AddExtension = true, DefaultExt = ext, OverwritePrompt = true };
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        return Task.FromResult(dlg.ShowDialog(w) == true ? dlg.FileName : null);
    }

    public static void OpenFolder(string dir) => System.Diagnostics.Process.Start("explorer.exe", dir);
#endif
}
