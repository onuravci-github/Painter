#if !MAC
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
#endif
using SkiaSharp;

namespace Painter;

/// <summary>Bitmap helpers: creating, copying regions, downscaling, loading, saving.</summary>
public static unsafe class Pix
{
    public static SKImageInfo Info(int w, int h) => new(Math.Max(1, w), Math.Max(1, h), SKColorType.Bgra8888, SKAlphaType.Premul);

    public static SKBitmap New(int w, int h, SKColor? fill = null)
    {
        var b = new SKBitmap(Info(w, h));
        b.Erase(fill ?? SKColors.Transparent);
        return b;
    }

    public static SKBitmap NewMask(int w, int h)
    {
        var b = new SKBitmap(new SKImageInfo(Math.Max(1, w), Math.Max(1, h), SKColorType.Alpha8, SKAlphaType.Premul));
        b.Erase(SKColors.Transparent);
        return b;
    }

    public static SKRectI Out(SKRect r) => new((int)MathF.Floor(r.Left), (int)MathF.Floor(r.Top), (int)MathF.Ceiling(r.Right), (int)MathF.Ceiling(r.Bottom));
    public static SKRect F(SKRectI r) => new(r.Left, r.Top, r.Right, r.Bottom);
    public static SKRectI Clip(SKRectI r, int w, int h) => SKRectI.Intersect(r, new SKRectI(0, 0, w, h));
    public static SKRectI Union(SKRectI a, SKRectI b) => a.IsEmpty ? b : b.IsEmpty ? a : SKRectI.Union(a, b);

    /// <summary>Copies region r of src to position (dx,dy) of dst (same pixel size).</summary>
    public static void Copy(SKBitmap src, SKRectI r, SKBitmap dst, int dx, int dy)
    {
        int bpp = src.BytesPerPixel;
        // clip
        if (r.Left < 0) { dx -= r.Left; r.Left = 0; }
        if (r.Top < 0) { dy -= r.Top; r.Top = 0; }
        if (dx < 0) { r.Left -= dx; dx = 0; }
        if (dy < 0) { r.Top -= dy; dy = 0; }
        int w = Math.Min(Math.Min(r.Right, src.Width) - r.Left, dst.Width - dx);
        int h = Math.Min(Math.Min(r.Bottom, src.Height) - r.Top, dst.Height - dy);
        if (w <= 0 || h <= 0) return;
        byte* sp = (byte*)src.GetPixels(); byte* dp = (byte*)dst.GetPixels();
        int ss = src.RowBytes, ds = dst.RowBytes;
        for (int y = 0; y < h; y++)
            Buffer.MemoryCopy(sp + (r.Top + y) * (long)ss + r.Left * bpp, dp + (dy + y) * (long)ds + dx * bpp, w * bpp, w * bpp);
    }

    public static SKBitmap Extract(SKBitmap src, SKRectI r)
    {
        var b = new SKBitmap(new SKImageInfo(Math.Max(1, r.Width), Math.Max(1, r.Height), src.ColorType, src.AlphaType));
        Copy(src, r, b, 0, 0);
        return b;
    }

    /// <summary>A8 masks: dst = max(dst, src) (within region r).</summary>
    public static void MaxInto(SKBitmap src, SKBitmap dst, SKRectI r)
    {
        r = Clip(r, dst.Width, dst.Height);
        if (r.IsEmpty) return;
        byte* sp = (byte*)src.GetPixels(); byte* dp = (byte*)dst.GetPixels();
        int ss = src.RowBytes, ds = dst.RowBytes;
        for (int y = r.Top; y < r.Bottom; y++)
        {
            byte* s = sp + y * (long)ss + r.Left; byte* d = dp + y * (long)ds + r.Left;
            for (int x = r.Width; x > 0; x--, s++, d++) if (*s > *d) *d = *s;
        }
    }

    /// <summary>Downscales by 2^k with a box average; updates region dr of dst.</summary>
    public static void Downsample(SKBitmap src, int k, SKBitmap dst, SKRectI dr)
    {
        dr = Clip(dr, dst.Width, dst.Height);
        if (dr.IsEmpty) return;
        int n = 1 << k, sw = src.Width, sh = src.Height;
        IntPtr spp = src.GetPixels(), dpp = dst.GetPixels();
        int ss = src.RowBytes, ds = dst.RowBytes;
        Parallel.For(dr.Top, dr.Bottom, y =>
        {
            byte* sp = (byte*)spp; byte* dp = (byte*)dpp;
            int y0 = y * n, y1 = Math.Min(sh, y0 + n);
            byte* drow = dp + y * (long)ds;
            for (int x = dr.Left; x < dr.Right; x++)
            {
                int x0 = x * n, x1 = Math.Min(sw, x0 + n);
                uint b = 0, g = 0, r = 0, a = 0;
                int cnt = (y1 - y0) * (x1 - x0);
                if (cnt <= 0) { *(uint*)(drow + x * 4) = 0; continue; }
                for (int yy = y0; yy < y1; yy++)
                {
                    byte* p = sp + yy * (long)ss + x0 * 4;
                    for (int xx = x0; xx < x1; xx++, p += 4) { b += p[0]; g += p[1]; r += p[2]; a += p[3]; }
                }
                byte* o = drow + x * 4;
                o[0] = (byte)(b / cnt); o[1] = (byte)(g / cnt); o[2] = (byte)(r / cnt); o[3] = (byte)(a / cnt);
            }
        });
    }

    /// <summary>Bounds of the non-transparent pixels (Empty if none).</summary>
    public static SKRectI ContentBounds(SKBitmap b)
    {
        int w = b.Width, h = b.Height, rs = b.RowBytes;
        byte* p = (byte*)b.GetPixels();
        int top = -1, bottom = -1;
        for (int y = 0; y < h && top < 0; y++) { byte* r = p + y * (long)rs + 3; for (int x = 0; x < w; x++) if (r[x * 4] != 0) { top = y; break; } }
        if (top < 0) return SKRectI.Empty;
        for (int y = h - 1; y >= top && bottom < 0; y--) { byte* r = p + y * (long)rs + 3; for (int x = 0; x < w; x++) if (r[x * 4] != 0) { bottom = y; break; } }
        int left = w, right = -1;
        for (int y = top; y <= bottom; y++)
        {
            byte* r = p + y * (long)rs + 3;
            for (int x = 0; x < left; x++) if (r[x * 4] != 0) { left = x; break; }
            for (int x = w - 1; x > right; x--) if (r[x * 4] != 0) { right = x; break; }
        }
        return new SKRectI(left, top, right + 1, bottom + 1);
    }

    public static byte AlphaAt(SKBitmap b, int x, int y)
    {
        if (x < 0 || y < 0 || x >= b.Width || y >= b.Height) return 0;
        return ((byte*)b.GetPixels())[y * (long)b.RowBytes + x * 4 + 3];
    }

    // ---------- loading ----------

    public static SKBitmap Load(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var b = Load(fs);
            if (b != null) return b;
        }
        catch { }
        try { return LoadWic(path); } catch { return null; }
    }

    public static SKBitmap Load(Stream s)
    {
        Stream src = s;
        if (!s.CanSeek) { var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0; src = ms; }
        long pos = src.Position;
        using (var codec = SKCodec.Create(src))
        {
            if (codec != null)
            {
                var info = Info(codec.Info.Width, codec.Info.Height);
                var bmp = new SKBitmap(info);
                var res = codec.GetPixels(info, bmp.GetPixels());
                if (res == SKCodecResult.Success || res == SKCodecResult.IncompleteInput)
                    return Orient(bmp, codec.EncodedOrigin);
                bmp.Dispose();
            }
        }
        try
        {
            src.Position = pos;
#if MAC
            return MacImages.Load(src);
#else
            var dec = BitmapDecoder.Create(src, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return FromBitmapSource(dec.Frames[0]);
#endif
        }
        catch { return null; }
    }

    /// <summary>Like Load, but converts an embedded color profile (Adobe RGB, Display P3…) to sRGB (batch resize output is written without a profile).</summary>
    public static SKBitmap LoadSrgb(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec != null)
            {
                var info = Info(codec.Info.Width, codec.Info.Height).WithColorSpace(SKColorSpace.CreateSrgb());
                var bmp = new SKBitmap(info);
                var res = codec.GetPixels(info, bmp.GetPixels());
                if (res == SKCodecResult.Success || res == SKCodecResult.IncompleteInput)
                    return Orient(bmp, codec.EncodedOrigin);
                bmp.Dispose();
            }
        }
        catch { }
        return Load(path);
    }

    static SKBitmap LoadWic(string path)
    {
#if MAC
        return MacImages.Load(path);
#else
        using var fs = File.OpenRead(path);
        var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return FromBitmapSource(dec.Frames[0]);
#endif
    }

    /// <summary>Applies the EXIF orientation of phone photos.</summary>
    static SKBitmap Orient(SKBitmap b, SKEncodedOrigin o)
    {
        if (o == SKEncodedOrigin.TopLeft || o == 0) return b;
        float w = b.Width, h = b.Height;
        bool swap = o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        SKMatrix m = o switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        var nb = New(swap ? b.Height : b.Width, swap ? b.Width : b.Height);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint { BlendMode = SKBlendMode.Src })
        {
            c.SetMatrix(m);
            c.DrawBitmap(b, 0, 0, p);
        }
        b.Dispose();
        return nb;
    }

#if MAC
    public static SKBitmap FromBitmapSource(BitmapSource s) => MacImages.FromScreen(s);
    public static BitmapSource ToBitmapSource(SKBitmap b) => MacImages.ToScreen(b);
#else
    public static SKBitmap FromBitmapSource(BitmapSource s)
    {
        var conv = new FormatConvertedBitmap(s, PixelFormats.Pbgra32, null, 0);
        var bmp = New(conv.PixelWidth, conv.PixelHeight);
        conv.CopyPixels(Int32Rect.Empty, bmp.GetPixels(), bmp.RowBytes * bmp.Height, bmp.RowBytes);
        return bmp;
    }

    public static BitmapSource ToBitmapSource(SKBitmap b)
    {
        var bs = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Pbgra32, null, b.GetPixels(), b.RowBytes * b.Height, b.RowBytes);
        bs.Freeze();
        return bs;
    }
#endif

    /// <summary>Makes an image whose alpha is all 0 (a DIB from the clipboard) opaque.</summary>
    public static void FixZeroAlpha(SKBitmap b)
    {
        byte* p = (byte*)b.GetPixels();
        int rs = b.RowBytes;
        for (int y = 0; y < b.Height; y++) { byte* r = p + y * (long)rs; for (int x = 0; x < b.Width; x++) if (r[x * 4 + 3] != 0) return; }
        for (int y = 0; y < b.Height; y++) { byte* r = p + y * (long)rs; for (int x = 0; x < b.Width; x++) r[x * 4 + 3] = 255; }
    }

    // ---------- saving ----------

    public static void SavePng(SKBitmap b, Stream s, int zlib = 4)
    {
        using var pm = b.PeekPixels();
        using var ws = new SKManagedWStream(s);
        pm.Encode(ws, new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, zlib));
    }

    public static void Save(SKBitmap b, string path, int quality = 92)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        using var fs = File.Create(path);
        using var pm = b.PeekPixels();
        using var ws = new SKManagedWStream(fs);
        switch (ext)
        {
            case ".jpg": case ".jpeg": case ".jfif":
                pm.Encode(ws, new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore));
                break;
            case ".webp":
                pm.Encode(ws, new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality));
                break;
            case ".bmp":
                ws.Dispose();
#if MAC
                MacImages.SaveBmp(b, fs);
#else
                var enc = new BmpBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(ToBitmapSource(b)));
                enc.Save(fs);
#endif
                break;
            default:
                pm.Encode(ws, new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, 6));
                break;
        }
    }
}
