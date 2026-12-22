using System.Windows;
using System.Windows.Media.Imaging;

namespace Painter;

/// <summary>
/// When something finishes (save, export, AI model download): if Painter is in front, a short in-app toast;
/// if the user is elsewhere (another app, Painter minimized), Painter's own desktop notice (PaintNotice).
/// </summary>
public partial class MainWindow
{
    /// <summary>Tests: always use the desktop notice.</summary>
    public bool ForceDesktopNotice;

    bool InFront => IsActive && WindowState != WindowState.Minimized && !ForceDesktopNotice;

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    BitmapSource DocThumb()
    {
        try { using var b = Painter.Render.DocThumb(Doc, 220); return PaintNotice.ThumbOf(b, 220); }
        catch { return null; }
    }

    /// <summary>Tests: the text of the last "saved" notice (toast or desktop notice).</summary>
    public string LastSavedMessage;

    /// <summary>A picture or project file was written. The notice names the file and the folder it went to.</summary>
    internal PaintNotice NotifySaved(string path, bool project, BitmapSource thumb = null, int w = 0, int h = 0)
    {
        thumb ??= DocThumb();
        string name = System.IO.Path.GetFileName(path);
        string folder = U.ShowPath(System.IO.Path.GetDirectoryName(path)) ?? "";
        if (InFront)
        {
            LastSavedMessage = Loc.F("file.saved_in", name, folder);
            Toast(LastSavedMessage, Loc.T("notice.show_folder"), () => PaintNotice.ShowInFolder(path), 6, thumb);
            return null;
        }
        long len = 0;
        try { len = new FileInfo(path).Length; } catch { }
        // the desktop notice is narrow: the folder is shown by its last part ("…\Pictures\Trips"); the toast shows it whole
        var body = name + "\n" + Loc.F("notice.in_folder", ShortFolder(folder, 34));
        LastSavedMessage = Loc.T(project ? "notice.saved" : "notice.exported") + "\n" + body;
        return PaintNotice.Show(new NoticeData
        {
            Title = Loc.T(project ? "notice.saved" : "notice.exported"),
            Body = body,
            Detail = Loc.F("notice.detail", w > 0 ? w : Doc.W, h > 0 ? h : Doc.H, PaintNotice.SizeText(len)),
            Thumb = thumb,
            Click = BringToFront,
            Actions =
            {
                (Loc.T("notice.open"), () => PaintNotice.OpenFile(path), true),
                (Loc.T("notice.show_folder"), () => PaintNotice.ShowInFolder(path), false),
            }
        });
    }

    static string ShortFolder(string folder, int max)
    {
        if (folder.Length <= max) return folder;
        var parts = folder.Split(System.IO.Path.DirectorySeparatorChar);
        string tail = parts[^1];
        for (int i = parts.Length - 2; i > 0 && tail.Length + parts[i].Length + 1 <= max - 2; i--) tail = parts[i] + System.IO.Path.DirectorySeparatorChar + tail;
        return "…" + System.IO.Path.DirectorySeparatorChar + tail;
    }

    /// <summary>An AI model finished downloading.</summary>
    internal PaintNotice NotifyModelsReady(string toolName, long bytes)
    {
        if (InFront) { Toast(Loc.T("models.ready")); return null; }
        return PaintNotice.Show(new NoticeData
        {
            Title = Loc.T("notice.model_title"),
            Body = Loc.F("notice.model_body", toolName),
            Detail = Loc.F("notice.model_detail", PaintNotice.SizeText(bytes)),
            ThumbIsIcon = true,
            Click = BringToFront,
            Actions = { (Loc.T("notice.back"), BringToFront, true) }
        });
    }
}
