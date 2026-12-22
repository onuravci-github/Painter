using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using SkiaSharp;

namespace Painter;

/// <summary>What Windows' own codecs do for Pix: formats Skia can't read (HEIC, TIFF, AVIF…) through macOS' ImageIO, BMP writing, screen bitmaps.</summary>
static unsafe class MacImages
{
    // ---------- screen bitmaps ----------

    public static BitmapSource ToScreen(SKBitmap b) => new(PixelFormat.Bgra8888, AlphaFormat.Premul, b.GetPixels(), new PixelSize(b.Width, b.Height), new Vector(96, 96), b.RowBytes);

    public static SKBitmap FromScreen(BitmapSource s)
    {
        // through PNG: Avalonia bitmaps may have any pixel order
        using var ms = new MemoryStream();
#pragma warning disable CS0618
        s.Save(ms);
#pragma warning restore CS0618
        ms.Position = 0;
        return Pix.Load(ms);
    }

    // ---------- BMP ----------

    /// <summary>32-bit BMP, bottom row first (the pixels are already flattened on white).</summary>
    public static void SaveBmp(SKBitmap b, Stream s)
    {
        int row = b.Width * 4, size = row * b.Height;
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, true);
        w.Write((byte)'B'); w.Write((byte)'M'); w.Write(54 + size); w.Write(0); w.Write(54);
        w.Write(40); w.Write(b.Width); w.Write(b.Height); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(size); w.Write(3780); w.Write(3780); w.Write(0); w.Write(0);
        byte* p = (byte*)b.GetPixels();
        for (int y = b.Height - 1; y >= 0; y--) w.Write(new ReadOnlySpan<byte>(p + y * (long)b.RowBytes, row));
    }

    // ---------- ImageIO ----------

    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", IO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    [DllImport(CF)] static extern IntPtr CFDataCreate(IntPtr alloc, byte[] bytes, nint length);
    [DllImport(CF)] static extern void CFRelease(IntPtr o);
    [DllImport(CF)] static extern IntPtr CFDictionaryCreateMutable(IntPtr alloc, nint cap, IntPtr keyCb, IntPtr valueCb);
    [DllImport(CF)] static extern void CFDictionarySetValue(IntPtr d, IntPtr k, IntPtr v);
    [DllImport(CF)] static extern IntPtr CFDictionaryGetValue(IntPtr d, IntPtr k);
    [DllImport(CF)] static extern IntPtr CFNumberCreate(IntPtr alloc, nint type, int* value);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CFNumberGetValue(IntPtr n, nint type, int* value);
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateWithData(IntPtr data, IntPtr options);
    [DllImport(IO)] static extern IntPtr CGImageSourceCopyPropertiesAtIndex(IntPtr src, nint index, IntPtr options);
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateThumbnailAtIndex(IntPtr src, nint index, IntPtr options);
    [DllImport(CG)] static extern nint CGImageGetWidth(IntPtr img);
    [DllImport(CG)] static extern nint CGImageGetHeight(IntPtr img);
    [DllImport(CG)] static extern void CGImageRelease(IntPtr img);
    [DllImport(CG)] static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport(CG)] static extern void CGColorSpaceRelease(IntPtr cs);
    [DllImport(CG)] static extern IntPtr CGBitmapContextCreate(IntPtr data, nint w, nint h, nint bits, nint rowBytes, IntPtr space, uint info);
    [DllImport(CG)] static extern void CGContextDrawImage(IntPtr c, CGRect r, IntPtr img);
    [DllImport(CG)] static extern void CGContextRelease(IntPtr c);
    [StructLayout(LayoutKind.Sequential)] struct CGRect { public double X, Y, W, H; }

    static IntPtr Const(string lib, string name) => *(IntPtr*)NativeLibrary.GetExport(NativeLibrary.Load(lib), name);
    static IntPtr Address(string lib, string name) => NativeLibrary.GetExport(NativeLibrary.Load(lib), name);

    public static SKBitmap Load(string path) => OperatingSystem.IsMacOS() ? Decode(File.ReadAllBytes(path)) : null;
    public static SKBitmap Load(Stream s)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        using var ms = new MemoryStream(); s.CopyTo(ms); return Decode(ms.ToArray());
    }

    static (int w, int h, bool swap) Header(IntPtr src)
    {
        var p = CGImageSourceCopyPropertiesAtIndex(src, 0, IntPtr.Zero);
        if (p == IntPtr.Zero) return default;
        int Int(string key) { int v = 0; var n = CFDictionaryGetValue(p, Const(IO, key)); if (n != IntPtr.Zero) CFNumberGetValue(n, 3 /* SInt32 */, &v); return v; }
        try { return (Int("kCGImagePropertyPixelWidth"), Int("kCGImagePropertyPixelHeight"), Int("kCGImagePropertyOrientation") >= 5); }
        finally { CFRelease(p); }
    }

    /// <summary>Displayed size, from the header.</summary>
    public static (int w, int h)? Size(string path)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var bytes = File.ReadAllBytes(path);
        IntPtr data = CFDataCreate(IntPtr.Zero, bytes, bytes.Length), src = IntPtr.Zero;
        try
        {
            src = CGImageSourceCreateWithData(data, IntPtr.Zero);
            if (src == IntPtr.Zero) return null;
            var (w, h, swap) = Header(src);
            return w <= 0 || h <= 0 ? null : swap ? (h, w) : (w, h);
        }
        finally { if (src != IntPtr.Zero) CFRelease(src); CFRelease(data); }
    }

    /// <summary>The whole picture, turned upright, in sRGB.</summary>
    static SKBitmap Decode(byte[] bytes)
    {
        IntPtr data = CFDataCreate(IntPtr.Zero, bytes, bytes.Length), src = IntPtr.Zero, opt = IntPtr.Zero, num = IntPtr.Zero, img = IntPtr.Zero, cs = IntPtr.Zero, ctx = IntPtr.Zero;
        try
        {
            src = CGImageSourceCreateWithData(data, IntPtr.Zero);
            if (src == IntPtr.Zero) return null;
            var (w, h, _) = Header(src);
            if (w <= 0 || h <= 0) return null;
            // a "thumbnail" as large as the picture: the only call that also applies the orientation
            int max = Math.Max(w, h); num = CFNumberCreate(IntPtr.Zero, 3, &max);
            opt = CFDictionaryCreateMutable(IntPtr.Zero, 0, Address(CF, "kCFTypeDictionaryKeyCallBacks"), Address(CF, "kCFTypeDictionaryValueCallBacks"));
            var yes = Const(CF, "kCFBooleanTrue");
            CFDictionarySetValue(opt, Const(IO, "kCGImageSourceCreateThumbnailFromImageAlways"), yes);
            CFDictionarySetValue(opt, Const(IO, "kCGImageSourceCreateThumbnailWithTransform"), yes);
            CFDictionarySetValue(opt, Const(IO, "kCGImageSourceThumbnailMaxPixelSize"), num);
            img = CGImageSourceCreateThumbnailAtIndex(src, 0, opt);
            if (img == IntPtr.Zero) return null;
            int iw = (int)CGImageGetWidth(img), ih = (int)CGImageGetHeight(img);
            var b = Pix.New(iw, ih);
            cs = CGColorSpaceCreateWithName(Const(CG, "kCGColorSpaceSRGB"));
            ctx = CGBitmapContextCreate(b.GetPixels(), iw, ih, 8, b.RowBytes, cs, 2 /* premultiplied first */ | 2 << 12 /* 32-bit little endian = BGRA */);
            if (ctx == IntPtr.Zero) { b.Dispose(); return null; }
            CGContextDrawImage(ctx, new CGRect { W = iw, H = ih }, img);
            return b;
        }
        finally
        {
            if (ctx != IntPtr.Zero) CGContextRelease(ctx);
            if (cs != IntPtr.Zero) CGColorSpaceRelease(cs);
            if (img != IntPtr.Zero) CGImageRelease(img);
            if (opt != IntPtr.Zero) CFRelease(opt);
            if (num != IntPtr.Zero) CFRelease(num);
            if (src != IntPtr.Zero) CFRelease(src);
            CFRelease(data);
        }
    }
}
