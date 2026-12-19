using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using SkiaSharp;

namespace Painter;

public partial class MainWindow
{
    // ======================= text =======================

    TextBox textBox; Layer textLayer; SKPoint textPos;
    public bool TextEditing => textBox != null;
    internal void TestType(string s) { if (textBox != null) textBox.Text = s; }

    TextInfo CurrentText(string text) => new(text, Settings.Font, Settings.FontSize, Color, Settings.Bold, Settings.Italic, Settings.Align);

    public void BeginTextEdit(Layer L, SKPoint pt)
    {
        CommitText();
        textLayer = L;
        if (L != null)
        {
            var t = L.Text;
            Settings.Font = t.Font; Settings.FontSize = t.Size; Settings.Bold = t.Bold; Settings.Italic = t.Italic; Settings.Align = t.Align;
            SetColor(t.Color);
            float pad = TextRender.Pad(t);
            textPos = L.Xf.MapPoint(new SKPoint(pad, pad));
            L.EditHidden = true;
            DocOps.SetActive(Doc, L);
            View.InvalidateAll();
            BuildOptions();
        }
        else textPos = pt;
        textBox = new TextBox
        {
            Text = L?.Text.Text ?? "", AcceptsReturn = true, AcceptsTab = false, MinWidth = 30,
            Template = (ControlTemplate)FindResource("TextEditTemplate"), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0)
        };
        StyleTextBox();
        FloatLayer.Children.Add(textBox);
        PlaceTextBox();
        textBox.LostKeyboardFocus += (s, e) => { if (e.NewFocus is not DependencyObject d || !IsInsidePanel(d)) CommitText(); };
        Dispatcher.BeginInvoke(() => { textBox?.Focus(); textBox?.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    bool IsInsidePanel(DependencyObject d)
    {
        while (d != null) { if (d == SidePanel || d == ColorArea) return true; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return false;
    }

    void StyleTextBox()
    {
        if (textBox == null) return;
        double scale = textLayer?.Scale ?? 1;
        textBox.FontFamily = new FontFamily(Settings.Font);
        textBox.FontSize = Math.Max(4, Settings.FontSize * scale * View.DipPerDoc);
        textBox.FontWeight = Settings.Bold ? FontWeights.Bold : FontWeights.Normal;
        textBox.FontStyle = Settings.Italic ? FontStyles.Italic : FontStyles.Normal;
        textBox.TextAlignment = Settings.Align == 1 ? TextAlignment.Center : Settings.Align == 2 ? TextAlignment.Right : TextAlignment.Left;
        textBox.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(Color.Red, Color.Green, Color.Blue));
        textBox.CaretBrush = textBox.Foreground;
    }

    void PlaceTextBox()
    {
        if (textBox == null) return;
        var dip = View.DocToDip(textPos);
        Canvas.SetLeft(textBox, dip.X - 2); Canvas.SetTop(textBox, dip.Y - 2);
        StyleTextBox();
    }

    public void CommitText()
    {
        if (textBox == null) return;
        var tb = textBox; textBox = null;
        FloatLayer.Children.Remove(tb);
        var L = textLayer; textLayer = null;
        if (L != null) L.EditHidden = false;
        var txt = tb.Text.TrimEnd();
        if (string.IsNullOrWhiteSpace(txt))
        {
            if (L != null) DocOps.Delete(Doc, L);
            View.InvalidateAll();
            return;
        }
        var info = CurrentText(txt);
        if (L != null && L.Text == info) { View.InvalidateAll(); return; }
        var bmp = TextRender.Render(info);
        float pad = TextRender.Pad(info);
        if (L == null)
        {
            var before = Doc.Capture();
            var nl = new Layer { Name = txt.Split('\n')[0].Trim() is var n && n.Length > 0 ? (n.Length > 24 ? n[..24] + "…" : n) : Loc.T("extra.text"), Bmp = bmp, Xf = DocOps.T(MathF.Round(textPos.X - pad), MathF.Round(textPos.Y - pad)), Text = info };
            Doc.Layers.Insert(Doc.ActiveIndex + 1, nl);
            Doc.Active = nl;
            DocOps.Commit(Doc, Loc.T("extra.text"), before);
        }
        else ReplaceText(L, info, Loc.T("extra.undo_edit_text"));
        View.Focus();
    }

    void ReplaceText(Layer L, TextInfo info, string name)
    {
        var before = Doc.Capture();
        float oldPad = TextRender.Pad(L.Text), newPad = TextRender.Pad(info);
        L.Bmp = TextRender.Render(info);
        L.Xf = DocOps.Mul(L.Xf, DocOps.T(oldPad - newPad, oldPad - newPad));
        L.Text = info; L.TouchAll();
        DocOps.Commit(Doc, name, before);
    }

    void CancelText()
    {
        if (textBox == null) return;
        FloatLayer.Children.Remove(textBox); textBox = null;
        if (textLayer != null) textLayer.EditHidden = false;
        textLayer = null;
    }

    /// <summary>When a text setting changes in the panel: apply it to the edit box if editing, otherwise to the selected text layer.</summary>
    void TextStyleChanged()
    {
        if (TextEditing) { StyleTextBox(); return; }
        var L = Doc.Active;
        if (L?.Text != null) ReplaceText(L, L.Text with { Font = Settings.Font, Size = Settings.FontSize, Bold = Settings.Bold, Italic = Settings.Italic, Align = Settings.Align, Color = Color }, Loc.T("extra.undo_text_style"));
    }

    // ======================= shapes =======================

    // ======================= collage =======================

    static readonly string[] CollageBgs = { "#FFFFFF", "#F4EDE2", "#1D1D1F", "#E7EEE8", "#FFE3E8", "#DCE6F7", "#FCBF49", "#2A9D8F" };

    DocState collageLiveBefore;
    readonly System.Windows.Threading.DispatcherTimer collageLiveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    /// <summary>Live change from a slider; becomes a single undo step once released.</summary>
    void CollageLive(Action<Collage> change)
    {
        if (Doc.Collage == null) return;
        if (collageLiveBefore == null)
        {
            collageLiveBefore = Doc.Capture();
            collageLiveTimer.Tick -= CollageLiveCommit; collageLiveTimer.Tick += CollageLiveCommit;
        }
        change(Doc.Collage);
        CollageOps.BakeAll(Doc);
        Doc.NotifyPixels(Doc.CanvasRect);
        View.Overlay.InvalidateVisual();
        collageLiveTimer.Stop(); collageLiveTimer.Start();
    }

    void CollageLiveCommit(object s, EventArgs e)
    {
        collageLiveTimer.Stop();
        if (collageLiveBefore == null) return;
        var b = collageLiveBefore; collageLiveBefore = null;
        Doc.Undo.Push(new StateStep(Loc.T("extra.undo_collage_setting"), b, Doc.Capture()));
        RefreshLayers();
    }

    async void ChooseTemplate(int t)
    {
        if (Doc.Collage != null)
        {
            CollageOps.Change(Doc, Loc.T("extra.undo_collage_template"), () => CollageOps.Relayout(Doc, t));
            TCollage.Sel = -1;
            return;
        }
        if (!Doc.Pristine && !await ConfirmDiscard()) { BuildOptions(); return; }
        int w = 2000, h = 2000;
        SetDoc(CollageOps.NewDoc(w, h, t));
        View.Fit();
        BuildOptions();
    }

    public void PickCollagePhotos(int startCell)
    {
        var dlg = new OpenFileDialog { Filter = ImageFilter, Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        FillCollage(dlg.FileNames, startCell);
    }

    void FillCollage(IEnumerable<string> files, int startCell)
    {
        var col = Doc.Collage;
        if (col == null) return;
        var bmps = new List<SKBitmap>();
        int room = col.Cells.Count, offered = 0;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var f in files)
            {
                offered++;
                if (bmps.Count >= room) continue; // no free cell: do not even load it
                SKBitmap b = null;
                try { b = FileIO.IsProject(f) ? Render.Flatten(FileIO.LoadProject(f)) : Pix.Load(f); } catch { }
                // photos are kept at a size that is enough for the collage, not at full camera resolution
                if (b != null) bmps.Add(CollageOps.FitSource(b, Doc.W, Doc.H));
            }
        }
        finally { Mouse.OverrideCursor = null; }
        if (bmps.Count == 0) { Toast(Loc.T("file.cant_open")); return; }
        CollageOps.Change(Doc, Loc.T("extra.undo_collage_photos"), () =>
        {
            var cells = Doc.Collage.Cells;
            var order = new List<int>();
            if (startCell >= 0) order.Add(startCell);
            for (int i = 0; i < cells.Count; i++) if (cells[i].Src == null && !order.Contains(i)) order.Add(i);
            if (startCell >= 0) for (int i = startCell + 1; i < cells.Count; i++) if (!order.Contains(i)) order.Add(i);
            for (int k = 0; k < bmps.Count && k < order.Count; k++)
            {
                var c = cells[order[k]];
                c.Src = bmps[k]; c.Zoom = 1; c.Pan = default; c.Rot = 0;
            }
        });
        int empty = Doc.Collage.Cells.Count(c => c.Src == null);
        if (offered > Doc.Collage.Cells.Count) Toast(Loc.F("extra.collage_full", Doc.Collage.Cells.Count));
    }

    /// <summary>Files dropped while the collage tool is active go into the cells.</summary>
    bool DropToCollage(List<string> files, Point dip)
    {
        if (View.Tool != TCollage || Doc.Collage == null) return false;
        var pt = View.DipToDoc(dip);
        int cell = -1;
        for (int i = 0; i < Doc.Collage.Cells.Count; i++) if (Doc.Collage.CellRect(Doc.W, Doc.H, Doc.Collage.Cells[i]).Contains(pt)) cell = i;
        FillCollage(files, cell);
        return true;
    }
}
