using System.Windows;
using System.Windows.Media.Animation;
using SkiaSharp;

namespace Painter;

public partial class MainWindow
{
    public readonly MagicTool TMagic = new();

    /// <summary>Small "working" indicator at the top (null = hide).</summary>
    public void Busy(string text)
    {
        if (text == null) { BusyBox.Visibility = Visibility.Collapsed; BusyDot.BeginAnimation(OpacityProperty, null); return; }
        BusyText.Text = text;
        BusyBox.Visibility = Visibility.Visible;
        BusyDot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(550)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }

    bool bgBusy;
    public bool BusyShown => BusyBox.Visibility == Visibility.Visible;

    /// <summary>Removes the active layer's background with AI (soft edges, undoable).</summary>
    public async void RemoveBackground()
    {
        if (bgBusy) return;
        if (Doc.Active?.Obj3D != null) { Toast(Loc.T("bg.object")); return; }
        if (!AI.HasBg)
        {
            bgBusy = true;
            bool ok;
            try { ok = await EnsureModels(ModelStore.Background, Loc.T("ai.bg_tool")); }
            finally { bgBusy = false; }
            if (!ok) return;
        }
        CommitText();
        var L = Doc.Active;
        var cb = L.ContentBounds();
        if (cb.IsEmpty) { Toast(Loc.T("bg.layer_empty")); return; }
        bgBusy = true;
        Busy(Loc.T("bg.busy"));
        try
        {
            var bmp = L.Bmp;
            using var src = Pix.Extract(bmp, cb);
            var (m, S) = await AI.BackgroundMaskAsync(src);
            if (L.Bmp != bmp || !Doc.Layers.Contains(L)) return;
            Doc.Undo.BeginGroup(Loc.T("ai.bg_tool"));
            try
            {
                if (L.IsBackground) DocOps.SetProp(Doc, "", () => L.IsBackground = false);
                var before = Pix.Extract(bmp, cb);
                await Task.Run(() => ApplyMask(bmp, cb, m, S));
                var after = Pix.Extract(bmp, cb);
                Doc.Undo.Push(new PixelsStep(Loc.T("ai.bg_tool"), L, bmp, cb, before, after));
                Doc.NotifyLayerPixels(L, cb);
            }
            finally { Doc.Undo.EndGroup(); }
            Toast(Loc.T("bg.done"));
        }
        catch (Exception ex) { Toast(Loc.F("bg.failed", ex.Message), seconds: 5); }
        finally { bgBusy = false; Busy(null); }
    }

    static unsafe void ApplyMask(SKBitmap bmp, SKRectI r, float[] m, int S)
    {
        IntPtr basePtr = bmp.GetPixels(); int rs = bmp.RowBytes;
        int w = r.Width, h = r.Height;
        Parallel.For(0, h, y =>
        {
            byte* row = (byte*)basePtr + (r.Top + y) * (long)rs + r.Left * 4;
            float fy = (y + 0.5f) * S / h - 0.5f;
            for (int x = 0; x < w; x++)
            {
                float a = AI.Sample(m, S, S, (x + 0.5f) * S / w - 0.5f, fy);
                a = Math.Clamp((a - 0.04f) / 0.92f, 0, 1);
                byte* p = row + x * 4;
                p[0] = (byte)(p[0] * a + 0.5f); p[1] = (byte)(p[1] * a + 0.5f); p[2] = (byte)(p[2] * a + 0.5f); p[3] = (byte)(p[3] * a + 0.5f);
            }
        });
    }
}
