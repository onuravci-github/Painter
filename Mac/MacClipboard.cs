using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace Painter;

/// <summary>Pictures on the clipboard: copied with transparency; pasted from other apps, screenshots or files copied in Finder.</summary>
static class MacClipboard
{
    static IClipboard Board => App.AnyWindow?.Clipboard;

    public static async void Copy(SKBitmap b)
    {
        var bmp = Pix.ToBitmapSource(b); // before the caller disposes the pixels
        try { if (Board is { } c) await c.SetBitmapAsync(bmp); } catch (Exception e) { App.LogError(e); }
    }

    public static async Task<List<(SKBitmap bmp, string name)>> Paste()
    {
        var list = new List<(SKBitmap, string)>();
        try
        {
            if (Board is not { } c) return list;
            // files first: Finder also puts the file's icon on the clipboard as a picture
            foreach (var f in await c.TryGetFilesAsync() ?? Array.Empty<IStorageItem>())
            {
                var p = f.TryGetLocalPath();
                if (p == null || !FileIO.IsImage(p) && !FileIO.IsProject(p)) continue;
                var b = FileIO.IsProject(p) ? Render.Flatten(FileIO.LoadProject(p)) : Pix.Load(p);
                if (b != null) list.Add((b, Path.GetFileNameWithoutExtension(p)));
            }
            if (list.Count > 0) return list;
            using var pic = await c.TryGetBitmapAsync();
            if (pic != null) { var b = Pix.FromBitmapSource(pic); if (b != null) { Pix.FixZeroAlpha(b); list.Add((b, Loc.T("fileio.pasted"))); } }
        }
        catch (Exception e) { App.LogError(e); }
        return list;
    }
}
