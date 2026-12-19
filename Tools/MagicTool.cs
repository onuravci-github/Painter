using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Painter;

/// <summary>
/// Magic selection (SAM 2.1): the image is encoded once; the object under the hovering mouse is highlighted instantly,
/// and on click that region is re-encoded up close to produce a sharp-edged selection.
/// Shift+click adds, Alt+click subtracts (refines by adding points to the same object).
/// </summary>
public sealed class MagicTool : Tool
{
    public override string Id => "magic";
    public override Cursor Cursor => busy ? Cursors.AppStarting : Cursors.Cross;
    public override bool HoverOverlay => true;
    /// <summary>0 new, 1 add, 2 subtract</summary>
    public int Op;

    AI.SamEmbedding emb, crop;
    long encodingKey = -1;
    bool decoding, pending, busy;
    SKPoint hoverPt;
    float[] hoverMask; SKRectI hoverRegion;
    WriteableBitmap preview;
    readonly List<(SKPoint p, bool pos)> pts = new();

    long DocKey()
    {
        long k = D.W * 73856093L ^ D.H * 19349663L ^ D.Layers.Count;
        foreach (var L in D.Layers) k = k * 31 + L.Id * 7 + L.Version * 13 + (L.Visible ? 1 : 0) + (long)(L.Opacity * 100) + L.Xf.GetHashCode();
        return k;
    }

    public override void Activate()
    {
        pts.Clear(); hoverMask = null;
        if (!AI.HasSam) { _ = GetModels(); return; }
        _ = EnsureEncoded();
    }

    /// <summary>First use: offer to download the SAM model, then prepare the image.</summary>
    async Task<bool> GetModels()
    {
        if (!await W.EnsureModels(ModelStore.Sam, Loc.T("ai.magic_tool"))) return false;
        if (V.Tool == this) _ = EnsureEncoded();
        return true;
    }

    public override void Deactivate() { hoverMask = null; W.Busy(null); }

    Task<bool> encodeTask;

    Task<bool> EnsureEncoded()
    {
        var key = DocKey();
        if (emb != null && emb.Key == key) return Task.FromResult(true);
        if (encodingKey == key && encodeTask != null) return encodeTask;
        encodingKey = key;
        return encodeTask = EncodeCore(key);
    }

    async Task<bool> EncodeCore(long key)
    {
        W.Busy(Loc.T("magic.preparing"));
        try
        {
            using var flat = Render.Flatten(D, SKColors.White);
            var e = await AI.EncodeAsync(flat, new SKRectI(0, 0, D.W, D.H), key);
            if (encodingKey == key) { emb = e; crop = null; }
        }
        catch (Exception ex) { W.Toast(Loc.F("magic.open_failed", ex.Message), seconds: 5); encodingKey = -1; return false; }
        finally { W.Busy(null); }
        if (pending) { pending = false; _ = HoverDecode(); }
        return emb?.Key == DocKey();
    }

    public override void Move(ToolInput p)
    {
        hoverPt = p.Doc;
        if (busy) return;
        bool inside = p.Doc.X >= 0 && p.Doc.Y >= 0 && p.Doc.X < D.W && p.Doc.Y < D.H;
        if (!inside) { if (hoverMask != null) { hoverMask = null; V.Overlay.InvalidateVisual(); } return; }
        if (!AI.HasSam) return;
        if (emb == null || emb.Key != DocKey()) { pending = true; _ = EnsureEncoded(); return; }
        if (decoding) { pending = true; return; }
        _ = HoverDecode();
    }

    async Task HoverDecode()
    {
        if (emb == null) return;
        decoding = true;
        try
        {
            var mods = Keyboard.Modifiers;
            var list = new List<(SKPoint, bool)>();
            if ((mods.HasFlag(ModifierKeys.Shift) || mods.HasFlag(ModifierKeys.Alt) || Op != 0) && pts.Count > 0) list.AddRange(pts);
            list.Add((hoverPt, !(mods.HasFlag(ModifierKeys.Alt) || Op == 2)));
            var m = await AI.DecodeAsync(emb, list);
            hoverMask = m; hoverRegion = emb.Region;
            BuildPreview(m);
            V.Overlay.InvalidateVisual();
        }
        catch { }
        finally { decoding = false; }
        if (pending) { pending = false; await HoverDecode(); }
    }

    unsafe void BuildPreview(float[] m)
    {
        preview ??= new WriteableBitmap(256, 256, 96, 96, PixelFormats.Pbgra32, null);
        var ac = (U.Accent as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
        preview.Lock();
        byte* p = (byte*)preview.BackBuffer; int st = preview.BackBufferStride;
        const byte A = 105;
        byte r = (byte)(ac.R * A / 255), g = (byte)(ac.G * A / 255), b = (byte)(ac.B * A / 255);
        for (int y = 0; y < 256; y++)
        {
            uint* row = (uint*)(p + y * st);
            for (int x = 0; x < 256; x++)
            {
                float v = m[y * 256 + x];
                if (v <= -1.5f) { row[x] = 0; continue; }
                float t = Math.Clamp((v + 1.5f) / 3f, 0, 1);
                byte a = (byte)(A * t);
                row[x] = (uint)(a << 24 | (byte)(r * t) << 16 | (byte)(g * t) << 8 | (byte)(b * t));
            }
        }
        preview.AddDirtyRect(new Int32Rect(0, 0, 256, 256));
        preview.Unlock();
    }

    public override void Overlay(DrawingContext dc)
    {
        if (hoverMask == null || preview == null || busy) return;
        var a = V.DocToDip(new SKPoint(hoverRegion.Left, hoverRegion.Top));
        var b = V.DocToDip(new SKPoint(hoverRegion.Right, hoverRegion.Bottom));
        dc.DrawImage(preview, new Rect(a, b));
    }

    public override async void Down(ToolInput p) => await ClickAsync(p.Doc, p.Shift, p.Alt);

    public async Task ClickAsync(SKPoint pt, bool shift, bool alt)
    {
        var p = new ToolInput { Doc = pt, Shift = shift, Alt = alt };
        if (busy) return;
        if (p.Doc.X < 0 || p.Doc.Y < 0 || p.Doc.X >= D.W || p.Doc.Y >= D.H) { DocOps.Deselect(D); pts.Clear(); return; }
        if (!AI.HasSam && !await GetModels()) return;
        if (!await EnsureEncoded()) { W.Toast(Loc.T("magic.prepare_failed")); return; }
        int op = p.Shift ? 1 : p.Alt ? 2 : Op;
        if (op == 0 || D.Sel == null || pts.Count == 0) pts.Clear();
        pts.Add((p.Doc, op != 2));
        busy = true; V.UpdateCursor(); hoverMask = null; V.Overlay.InvalidateVisual();
        try
        {
            var path = await SelectPath(pts);
            if (path != null) DocOps.SetSelection(D, path, 0, inside: true);
            else W.Toast(Loc.T("magic.nothing_here"));
        }
        catch (Exception ex) { W.Toast(Loc.F("magic.select_failed", ex.Message), seconds: 5); }
        finally { busy = false; V.UpdateCursor(); V.Overlay.InvalidateVisual(); }
        W.BuildOptions();
    }

    /// <summary>Decodes first on the whole image, then encodes the object's surroundings up close to produce a detailed mask.</summary>
    async Task<SKPath> SelectPath(List<(SKPoint p, bool pos)> points)
    {
        var low = await AI.DecodeAsync(emb, points);
        var box = MaskBox(low, emb.Region);
        if (box.IsEmpty) return null;
        foreach (var (pp, _) in points) box = SKRectI.Union(box, new SKRectI((int)pp.X, (int)pp.Y, (int)pp.X + 1, (int)pp.Y + 1));
        // take a wide margin around small objects so context is kept
        int pad = Math.Max(64, (int)(Math.Max(box.Width, box.Height) * 0.45f));
        var region = SKRectI.Inflate(box, pad, pad);
        int minSide = Math.Min(384, Math.Min(D.W, D.H));
        if (region.Width < minSide) region = SKRectI.Inflate(region, (minSide - region.Width + 1) / 2, 0);
        if (region.Height < minSide) region = SKRectI.Inflate(region, 0, (minSide - region.Height + 1) / 2);
        region = Pix.Clip(region, D.W, D.H);
        float[] fine = low; var fineRegion = emb.Region;
        bool worth = region.Width * region.Height < D.W * D.H * 0.6f && Math.Max(D.W, D.H) > 400;
        if (worth)
        {
            var key = DocKey() ^ ((long)region.Left << 40) ^ ((long)region.Top << 20) ^ region.Width ^ ((long)region.Height << 10);
            if (crop == null || crop.Key != key)
            {
                using var flat = Render.Flatten(D, SKColors.White);
                crop = await AI.EncodeAsync(flat, region, key);
            }
            var inside = points.Where(q => region.Contains((int)q.p.X, (int)q.p.Y)).ToList();
            if (inside.Count > 0) { fine = await AI.DecodeAsync(crop, inside); fineRegion = region; }
        }
        return await Task.Run(() => BuildPath(fine, fineRegion));
    }

    static SKRectI MaskBox(float[] m, SKRectI R)
    {
        int x0 = 256, y0 = 256, x1 = -1, y1 = -1;
        for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++)
            if (m[y * 256 + x] > 0) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        if (x1 < 0) return SKRectI.Empty;
        float sx = R.Width / 256f, sy = R.Height / 256f;
        return new SKRectI(R.Left + (int)(x0 * sx), R.Top + (int)(y0 * sy), R.Left + (int)Math.Ceiling((x1 + 1) * sx), R.Top + (int)Math.Ceiling((y1 + 1) * sy));
    }

    unsafe SKPath BuildPath(float[] m, SKRectI R)
    {
        using var mask = Pix.NewMask(D.W, D.H);
        byte* mp = (byte*)mask.GetPixels(); int rs = mask.RowBytes;
        float sx = 256f / R.Width, sy = 256f / R.Height;
        Parallel.For(R.Top, R.Bottom, y =>
        {
            byte* row = mp + y * (long)rs;
            float fy = (y + 0.5f - R.Top) * sy - 0.5f;
            for (int x = R.Left; x < R.Right; x++)
                if (AI.Sample(m, 256, 256, (x + 0.5f - R.Left) * sx - 0.5f, fy) > 0) row[x] = 255;
        });
        return Wand.MaskToPath(mask, R, 128, smooth: true);
    }

    public override bool Key(Key k, ModifierKeys m)
    {
        if (k == System.Windows.Input.Key.Escape) { pts.Clear(); hoverMask = null; DocOps.Deselect(D); V.Overlay.InvalidateVisual(); return true; }
        return false;
    }
}
