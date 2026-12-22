using SkiaSharp;

namespace Painter;

/// <summary>How the image is placed in the box: Fit (aspect ratio kept, stays inside the box), Fill (fills the box, overflow is cropped),
/// Pad (fits inside the box, the empty space is filled with a color — "fit to square"), Stretch (aspect ratio not kept).</summary>
public enum FitMode { Fit, Fill, Pad, Stretch }

/// <summary>Batch resize settings. If Percent is given, W/H are ignored. If W or H is empty, the aspect ratio is kept.</summary>
public sealed record ResizeSpec
{
    public float? Percent { get; init; }
    public int? W { get; init; }
    public int? H { get; init; }
    public FitMode Mode { get; init; } = FitMode.Fit;
    public bool OnlyShrink { get; init; }
    /// <summary>"same", "jpg", "png", "webp"</summary>
    public string Format { get; init; } = "same";
    public int Quality { get; init; } = 90;
    public bool Overwrite { get; init; }
    /// <summary>Padding color in Pad mode (may be transparent; in JPG transparent becomes white).</summary>
    public SKColor Pad { get; init; } = SKColors.White;
}

public static class BatchResize
{
    public static readonly string[] Exts = { ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp", ".gif", ".tif", ".tiff" };

    /// <summary>The file's displayed size (EXIF orientation applied), read from the header without decoding.</summary>
    public static (int w, int h)? PeekSize(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec != null)
            {
                int w = codec.Info.Width, h = codec.Info.Height;
                bool swap = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
                return swap ? (h, w) : (w, h);
            }
        }
        catch { }
        try
        {
#if MAC
            return MacImages.Size(path);
#else
            using var fs = File.OpenRead(path);
            var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(fs, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None);
            var f = dec.Frames[0];
            return (f.PixelWidth, f.PixelHeight);
#endif
        }
        catch { return null; }
    }

    /// <summary>Result: canvas size (outW×outH) and the rectangle the image is drawn into on that canvas (dst; in Fill it overflows the canvas).</summary>
    public static (int outW, int outH, SKRect dst, bool unchanged) Plan(int sw, int sh, ResizeSpec s)
    {
        sw = Math.Max(1, sw); sh = Math.Max(1, sh);
        SKRect Full(float w, float h) => new(0, 0, w, h);
        if (s.Percent is float p)
        {
            if (s.OnlyShrink && p >= 1) return (sw, sh, Full(sw, sh), true);
            int w = Math.Max(1, (int)Math.Round(sw * p)), h = Math.Max(1, (int)Math.Round(sh * p));
            return (w, h, Full(w, h), w == sw && h == sh);
        }
        int? W = s.W is > 0 ? s.W : null, H = s.H is > 0 ? s.H : null;
        if (W == null && H == null) return (sw, sh, Full(sw, sh), true);
        if (W == null || H == null)
        {
            // one side only: aspect ratio kept
            float k = W != null ? W.Value / (float)sw : H.Value / (float)sh;
            if (s.OnlyShrink && k >= 1) return (sw, sh, Full(sw, sh), true);
            int w = Math.Max(1, (int)Math.Round(sw * k)), h = Math.Max(1, (int)Math.Round(sh * k));
            return (w, h, Full(w, h), w == sw && h == sh);
        }
        int bw = W.Value, bh = H.Value;
        switch (s.Mode)
        {
            case FitMode.Stretch:
            {
                if (s.OnlyShrink && sw <= bw && sh <= bh) return (sw, sh, Full(sw, sh), true);
                int w = s.OnlyShrink ? Math.Min(bw, sw) : bw, h = s.OnlyShrink ? Math.Min(bh, sh) : bh;
                return (w, h, Full(w, h), w == sw && h == sh);
            }
            case FitMode.Fill:
            {
                float k = Math.Max(bw / (float)sw, bh / (float)sh);
                int ow = bw, oh = bh;
                if (s.OnlyShrink && k > 1)
                {
                    // without enlarging: the largest centered crop with the box's aspect ratio (source is not upscaled, overflow is cropped)
                    float f = Math.Min(sw / (float)bw, sh / (float)bh);
                    ow = Math.Max(1, (int)Math.Round(bw * f)); oh = Math.Max(1, (int)Math.Round(bh * f));
                    k = Math.Max(ow / (float)sw, oh / (float)sh);
                }
                float dw = sw * k, dh = sh * k;
                var dst = SKRect.Create((ow - dw) / 2f, (oh - dh) / 2f, dw, dh);
                return (ow, oh, dst, ow == sw && oh == sh && Math.Abs(k - 1) < 1e-6);
            }
            case FitMode.Pad:
            {
                float k = Math.Min(bw / (float)sw, bh / (float)sh);
                if (s.OnlyShrink && k > 1) k = 1;
                float dw = MathF.Max(1, MathF.Round(sw * k)), dh = MathF.Max(1, MathF.Round(sh * k));
                var dst = SKRect.Create(MathF.Round((bw - dw) / 2f), MathF.Round((bh - dh) / 2f), dw, dh);
                return (bw, bh, dst, bw == sw && bh == sh);
            }
            default: // Fit
            {
                float k = Math.Min(bw / (float)sw, bh / (float)sh);
                if (s.OnlyShrink && k >= 1) return (sw, sh, Full(sw, sh), true);
                int w = Math.Max(1, (int)Math.Round(sw * k)), h = Math.Max(1, (int)Math.Round(sh * k));
                return (w, h, Full(w, h), w == sw && h == sh);
            }
        }
    }

    /// <summary>Output format (without dot: "jpg", "png", "webp").</summary>
    public static string OutFormat(string path, ResizeSpec s)
    {
        if (s.Format is "jpg" or "png" or "webp") return s.Format;
        var e = Path.GetExtension(path).ToLowerInvariant();
        return e is ".jpg" or ".jpeg" or ".jfif" ? "jpg" : e == ".webp" ? "webp" : "png"; // bmp/gif/tif → png
    }

    /// <summary>Output extension (if the format matches the source, the source's extension is kept: .jpeg, .JPG …).</summary>
    public static string OutExt(string path, string fmt)
    {
        var e = Path.GetExtension(path);
        var el = e.ToLowerInvariant();
        if (fmt == "jpg") return el is ".jpg" or ".jpeg" or ".jfif" ? e : ".jpg";
        if (fmt == "webp") return el == ".webp" ? e : ".webp";
        return el == ".png" ? e : ".png";
    }

    /// <summary>Resized image (the source is not changed).</summary>
    public static SKBitmap Apply(SKBitmap src, ResizeSpec s, bool opaqueOut)
    {
        var (ow, oh, dst, _) = Plan(src.Width, src.Height, s);
        var outB = new SKBitmap(new SKImageInfo(ow, oh, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var c = new SKCanvas(outB);
        var bg = s.Mode == FitMode.Pad && s.W is > 0 && s.H is > 0 && s.Percent == null ? s.Pad : SKColors.Transparent;
        if (opaqueOut && bg.Alpha < 255) bg = SKColors.White; // JPG has no transparency
        c.Clear(bg);
        using var img = SKImage.FromBitmap(src);
        // for large reductions halve step by step: together with High quality this avoids moiré/blurry results
        SKImage cur = img; bool own = false;
        // axes separately: in Stretch, when one axis shrinks a lot the other must not be needlessly shrunk and then enlarged
        float sx = dst.Width / src.Width, sy = dst.Height / src.Height;
        while ((sx < 0.5f && cur.Width > 2) || (sy < 0.5f && cur.Height > 2))
        {
            bool hx = sx < 0.5f && cur.Width > 2, hy = sy < 0.5f && cur.Height > 2;
            int hw = hx ? cur.Width / 2 : cur.Width, hh = hy ? cur.Height / 2 : cur.Height;
            var info = new SKImageInfo(hw, hh, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surf = SKSurface.Create(info);
            using (var p = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true, BlendMode = SKBlendMode.Src })
                surf.Canvas.DrawImage(cur, new SKRect(0, 0, cur.Width, cur.Height), new SKRect(0, 0, hw, hh), p);
            var next = surf.Snapshot();
            if (own) cur.Dispose();
            cur = next; own = true;
            if (hx) sx *= 2;
            if (hy) sy *= 2;
        }
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
            c.DrawImage(cur, new SKRect(0, 0, cur.Width, cur.Height), dst, p);
        if (own) cur.Dispose();
        c.Flush();
        return outB;
    }

    /// <summary>Resizes and writes one file; returns the path of the written file.</summary>
    public static string Process(string path, ResizeSpec s) => Process(path, s, out _);

    /// <summary>written: whether a file was written (false = size and format unchanged, the source was not touched; the returned path is the source itself).</summary>
    public static string Process(string path, ResizeSpec s, out bool written)
    {
        written = false;
        // the color profile (Adobe RGB, Display P3…) is converted to sRGB on load: output is untagged sRGB, colors don't shift
        using var src = Pix.LoadSrgb(path) ?? throw new InvalidOperationException(Loc.T("resize.err_open"));
        var fmt = OutFormat(path, s);
        var ext = OutExt(path, fmt);
        bool opaque = fmt == "jpg";
        var (ow, oh, _, unchanged) = Plan(src.Width, src.Height, s);
        bool sameExt = string.Equals(ext, Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);
        // size unchanged and no other format requested: no point writing a new file
        if (unchanged && (s.Format == "same" || sameExt)) return path;

        bool sameFile = s.Overwrite && sameExt, animated = false;
        if (sameFile)
        {
            // an animated image (WebP) is reduced to a single frame: don't overwrite the original, write a copy next to it
            try { using var c = SKCodec.Create(path); animated = c != null && c.FrameCount > 1; } catch { }
            if (animated) sameFile = false;
        }
        var attrs = FileAttributes.Normal;
        if (sameFile)
        {
            attrs = File.GetAttributes(path);
            if (attrs.HasFlag(FileAttributes.ReadOnly)) throw new IOException(Loc.T("resize.err_readonly"));
        }

        using var outB = Apply(src, s, opaque);
        using var img = SKImage.FromBitmap(outB);
        var ef = fmt == "jpg" ? SKEncodedImageFormat.Jpeg : fmt == "webp" ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Png;
        using var data = img.Encode(ef, Math.Clamp(s.Quality, 1, 100)) ?? throw new InvalidOperationException(Loc.T("resize.err_save"));
        var bytes = data.ToArray();
        // photo metadata (date taken, location, camera) is kept for JPG → JPG
        if (fmt == "jpg" && Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".jfif")
            bytes = Exif.CopyInto(path, bytes, ow, oh);

        string target;
        if (sameFile) target = path;
        else
        {
            var dir = Path.GetDirectoryName(path) ?? ".";
            var name = Path.GetFileNameWithoutExtension(path);
            bool copyName = !s.Overwrite || animated;
            target = copyName ? Path.Combine(dir, $"{name} ({ow}x{oh}){ext}") : Path.Combine(dir, name + ext);
            // no existing file (including the original) is overwritten
            for (int i = 2; File.Exists(target) || string.Equals(target, path, StringComparison.OrdinalIgnoreCase); i++)
                target = Path.Combine(dir, copyName ? $"{name} ({ow}x{oh}) {i}{ext}" : $"{name} ({i}){ext}");
        }
        // write to a temp file first, then move it into place: if interrupted, the original file is not corrupted
        var tmp = target + ".painter-tmp";
        File.WriteAllBytes(tmp, bytes);
        try { File.Move(tmp, target, overwrite: true); }
        catch { try { File.Delete(tmp); } catch { } throw; }
        if (sameFile) try { File.SetAttributes(target, attrs); } catch { } // keep attributes such as hidden
        written = true;
        return target;
    }
}
