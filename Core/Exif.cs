namespace Painter;

/// <summary>
/// Keeps photo metadata (EXIF: capture date, location, camera) when resizing JPG → JPG.
/// The source's APP1 "Exif" segment is copied into the new JPG; orientation is set to 1 since the pixels are already rotated,
/// the pixel size is updated, the color space is written as sRGB, and the link to the old thumbnail (IFD1) is cut.
/// If the segment is unreadable/corrupt no EXIF is added at all (better no metadata than a wrong orientation).
/// </summary>
public static class Exif
{
    public static byte[] CopyInto(string srcPath, byte[] jpg, int w, int h)
    {
        try
        {
            if (jpg.Length < 4 || jpg[0] != 0xFF || jpg[1] != 0xD8) return jpg;
            var seg = ReadSegment(srcPath);
            if (seg == null || !Patch(seg, w, h)) return jpg;
            // after JFIF (APP0) if present, otherwise right after SOI
            int at = 2;
            if (jpg[2] == 0xFF && jpg[3] == 0xE0) at = 4 + (jpg[4] << 8 | jpg[5]);
            if (at > jpg.Length) return jpg;
            var res = new byte[jpg.Length + seg.Length];
            Buffer.BlockCopy(jpg, 0, res, 0, at);
            Buffer.BlockCopy(seg, 0, res, at, seg.Length);
            Buffer.BlockCopy(jpg, at, res, at + seg.Length, jpg.Length - at);
            return res;
        }
        catch { return jpg; }
    }

    /// <summary>The source JPG's APP1 Exif segment (FF E1 length "Exif\0\0" …), or null.</summary>
    static byte[] ReadSegment(string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        if (br.ReadByte() != 0xFF || br.ReadByte() != 0xD8) return null;
        while (fs.Position < fs.Length - 4)
        {
            if (br.ReadByte() != 0xFF) return null;
            int m = br.ReadByte();
            while (m == 0xFF) m = br.ReadByte();
            if (m == 0xDA || m == 0xD9) return null; // image data started
            if (m is >= 0xD0 and <= 0xD7 || m == 0x01) continue;
            int len = br.ReadByte() << 8 | br.ReadByte();
            if (len < 2) return null;
            if (m == 0xE1 && len >= 8)
            {
                var body = br.ReadBytes(len - 2);
                if (body.Length == len - 2 && body[0] == 'E' && body[1] == 'x' && body[2] == 'i' && body[3] == 'f' && body[4] == 0 && body[5] == 0)
                {
                    var seg = new byte[len + 2];
                    seg[0] = 0xFF; seg[1] = 0xE1; seg[2] = (byte)(len >> 8); seg[3] = (byte)len;
                    Buffer.BlockCopy(body, 0, seg, 4, body.Length);
                    return seg;
                }
            }
            else fs.Position += len - 2;
        }
        return null;
    }

    /// <summary>Patches the TIFF header in place. False if the structure isn't understood.</summary>
    static bool Patch(byte[] seg, int w, int h)
    {
        const int T = 10; // FF E1 LL LL "Exif\0\0" → TIFF header
        if (seg.Length < T + 8) return false;
        bool le = seg[T] == 'I' && seg[T + 1] == 'I';
        if (!le && !(seg[T] == 'M' && seg[T + 1] == 'M')) return false;
        int U16(int o) => le ? seg[o] | seg[o + 1] << 8 : seg[o] << 8 | seg[o + 1];
        int U32(int o) => le ? seg[o] | seg[o + 1] << 8 | seg[o + 2] << 16 | seg[o + 3] << 24 : seg[o] << 24 | seg[o + 1] << 16 | seg[o + 2] << 8 | seg[o + 3];
        void W16(int o, int v) { if (le) { seg[o] = (byte)v; seg[o + 1] = (byte)(v >> 8); } else { seg[o] = (byte)(v >> 8); seg[o + 1] = (byte)v; } }
        void W32(int o, int v) { if (le) { seg[o] = (byte)v; seg[o + 1] = (byte)(v >> 8); seg[o + 2] = (byte)(v >> 16); seg[o + 3] = (byte)(v >> 24); } else { seg[o] = (byte)(v >> 24); seg[o + 1] = (byte)(v >> 16); seg[o + 2] = (byte)(v >> 8); seg[o + 3] = (byte)v; } }
        if (U16(T + 2) != 42) return false;

        // entries of an IFD; for each entry (tag, type, offset of the entry's value field)
        IEnumerable<(int tag, int type, int val)> Entries(int ifd)
        {
            int p = T + ifd;
            if (ifd <= 0 || p + 2 > seg.Length) throw new InvalidDataException();
            int n = U16(p);
            if (p + 2 + n * 12 + 4 > seg.Length) throw new InvalidDataException();
            for (int i = 0; i < n; i++) { int e = p + 2 + i * 12; yield return (U16(e), U16(e + 2), e + 8); }
        }
        void SetNum(int type, int val, int v) { if (type == 3) W16(val, v); else if (type == 4) W32(val, v); }

        int ifd0 = U32(T + 4), exifIfd = 0;
        foreach (var (tag, type, val) in Entries(ifd0))
        {
            if (tag == 0x0112 && type == 3) W16(val, 1);          // orientation: pixels are already rotated
            else if (tag == 0x0112) return false;                 // unexpected type: don't leave it with a wrong orientation
            else if (tag == 0x8769) exifIfd = U32(val);
        }
        // IFD1 after IFD0 (embedded thumbnail) shows the old image: cut the link
        int n0 = U16(T + ifd0);
        W32(T + ifd0 + 2 + n0 * 12, 0);
        if (exifIfd > 0)
            foreach (var (tag, type, val) in Entries(exifIfd))
            {
                if (tag == 0xA002) SetNum(type, val, w);           // pixel width
                else if (tag == 0xA003) SetNum(type, val, h);      // pixel height
                else if (tag == 0xA001 && type == 3) W16(val, 1);  // color space: sRGB (output was converted to sRGB)
            }
        return true;
    }
}
