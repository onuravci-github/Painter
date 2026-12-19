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
        try { using var b = Render.DocThumb(Doc, 220); return PaintNotice.ThumbOf(b, 220); }
        catch { return null; }
    }

    /// <summary>A picture or project file was written.</summary>
    internal PaintNotice NotifySaved(string path, bool project, BitmapSource thumb = null, int w = 0, int h = 0)
    {
        thumb ??= DocThumb();
        string name = System.IO.Path.GetFileName(path);
        if (InFront)
        {
            Toast(Loc.F("file.saved", name), Loc.T("file.open_folder"), () => PaintNotice.ShowInFolder(path), 4, thumb);
            return null;
        }
        long len = 0;
        try { len = new FileInfo(path).Length; } catch { }
        return PaintNotice.Show(new NoticeData
        {
            Title = Loc.T(project ? "notice.saved" : "notice.exported"),
            Body = name,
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
