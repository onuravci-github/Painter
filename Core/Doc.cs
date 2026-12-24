using SkiaSharp;

namespace Painter;

public sealed class Layer
{
    static int _ids;
    public readonly int Id = Interlocked.Increment(ref _ids);
    public string Name = Loc.T("doc.layer");
    public SKBitmap Bmp;
    /// <summary>Transform from layer pixels to document coordinates (move/resize/rotate are lossless).</summary>
    public SKMatrix Xf = SKMatrix.Identity;
    public float Opacity = 1f;
    public bool Visible = true;
    /// <summary>The background layer grows with the canvas; empty space is filled with BgColor.</summary>
    public bool IsBackground;
    /// <summary>Editable data if this is a text layer.</summary>
    public TextInfo Text;
    /// <summary>Data if this is a 3D object layer.</summary>
    public Obj3DInfo Obj3D;
    /// <summary>Data if this is a vector drawing layer (can be redrawn).</summary>
    public VecInfo Vec;
    /// <summary>Temporarily not drawn while the text is being edited.</summary>
    public bool EditHidden;
    /// <summary>If this is a temporary piece lifted from the selection and being moved: the layer it came from; it is put back there when done.</summary>
    public Layer FloatOf;
    /// <summary>Frame of the moved piece (in layer pixels), so the handles stay on the selection's frame.</summary>
    public SKRect? FloatBox;
    public SKColor BgColor = SKColors.White;
    public int Version;
    internal LevelCache Levels;

    SKRectI _cb; int _cbVer = -1; SKBitmap _cbBmp;

    public void Touch(SKRectI local) { Version++; Levels?.MarkDirty(local); }
    public void TouchAll() { Version++; Levels?.Reset(); }

    public SKRect LocalRect => new(0, 0, Bmp.Width, Bmp.Height);
    public SKRect DocBounds => Xf.MapRect(LocalRect);
    public float Scale => MathF.Sqrt(MathF.Abs(Xf.ScaleX * Xf.ScaleY - Xf.SkewX * Xf.SkewY));

    public SKRectI ContentBounds()
    {
        if (_cbVer != Version || _cbBmp != Bmp) { _cb = Pix.ContentBounds(Bmp); _cbVer = Version; _cbBmp = Bmp; }
        return _cb;
    }

    public SKRect ContentDocBounds()
    {
        var cb = ContentBounds();
        return cb.IsEmpty ? SKRect.Empty : Xf.MapRect(Pix.F(cb));
    }
}

public struct LayerState
{
    public Layer L; public SKBitmap Bmp; public SKMatrix Xf; public float Opacity; public bool Visible; public string Name; public bool IsBg; public SKColor Bg; public TextInfo Text; public Obj3DInfo Obj3D; public VecInfo Vec;
    public Layer FloatOf; public SKRect? FloatBox;
}

public sealed class DocState
{
    public int W, H;
    public LayerState[] Layers;
    public Layer Active;
    public SKPath Sel;
    public Collage Collage;
    public SKColor Paper;
    public bool Transparent;
}

public sealed class Doc
{
    public int W, H;
    public readonly List<Layer> Layers = new();
    public Layer Active;
    /// <summary>Selection (document coordinates); null = no selection.</summary>
    public SKPath Sel;
    /// <summary>Paper color of the canvas (beneath the layers); if Transparent there is no paper.</summary>
    public SKColor Paper = SKColors.White;
    public bool Transparent;
    /// <summary>Collage layout (null if none).</summary>
    public Collage Collage;
    public readonly UndoStack Undo;
    public string FilePath;
    public long SavedId;

    public event Action StructureChanged;
    public event Action<SKRect> PixelsChanged;
    public event Action SelectionChanged;

    public Doc(int w, int h) { W = w; H = h; Undo = new UndoStack(this); }

    public static Doc Blank(int w, int h, SKColor? bg)
    {
        // paper color is separate from the layer: "transparent canvas" only removes the paper, drawings stay
        var d = new Doc(w, h) { Paper = bg ?? SKColors.White, Transparent = bg == null };
        var L = new Layer { Name = Loc.F("doc.layer_n", 1), Bmp = Pix.New(w, h) };
        d.Layers.Add(L);
        d.Active = L;
        return d;
    }

    public SKRect CanvasRect => new(0, 0, W, H);
    /// <summary>The layer a brush draws on: the active one, or the topmost visible drawing layer if that is an object, text or shape.</summary>
    public static Layer PlainTarget(Doc d)
    {
        static bool Plain(Layer l) => l != null && l.Obj3D == null && l.Text == null && l.Vec == null;
        return Plain(d.Active) ? d.Active : d.Layers.LastOrDefault(l => Plain(l) && l.Visible);
    }
    public bool Dirty => Undo.CurrentId != SavedId;
    public int ActiveIndex => Layers.IndexOf(Active);
    public bool Pristine => Undo.CurrentId == 0 && !Undo.CanRedo && FilePath == null && Layers.Count == 1;

    public void NotifyStructure() => StructureChanged?.Invoke();
    public void NotifyPixels(SKRect docRect) => PixelsChanged?.Invoke(docRect);
    public void NotifyLayerPixels(Layer L, SKRectI local) { L.Touch(local); PixelsChanged?.Invoke(L.Xf.MapRect(Pix.F(local))); }
    public void NotifySelection() => SelectionChanged?.Invoke();
    public void NotifyAll() { StructureChanged?.Invoke(); PixelsChanged?.Invoke(new SKRect(-1e7f, -1e7f, 1e7f, 1e7f)); SelectionChanged?.Invoke(); }

    public DocState Capture() => new()
    {
        W = W, H = H, Active = Active, Sel = Sel == null ? null : new SKPath(Sel), Collage = Collage?.Clone(), Paper = Paper, Transparent = Transparent,
        Layers = Layers.Select(l => new LayerState { L = l, Bmp = l.Bmp, Xf = l.Xf, Opacity = l.Opacity, Visible = l.Visible, Name = l.Name, IsBg = l.IsBackground, Bg = l.BgColor, Text = l.Text, Obj3D = l.Obj3D, Vec = l.Vec, FloatOf = l.FloatOf, FloatBox = l.FloatBox }).ToArray()
    };

    public void Restore(DocState s)
    {
        W = s.W; H = s.H;
        Layers.Clear();
        foreach (var ls in s.Layers)
        {
            var l = ls.L;
            if (l.Bmp != ls.Bmp) { l.Bmp = ls.Bmp; l.TouchAll(); }
            l.Xf = ls.Xf; l.Opacity = ls.Opacity; l.Visible = ls.Visible; l.Name = ls.Name; l.IsBackground = ls.IsBg; l.BgColor = ls.Bg; l.Text = ls.Text; l.Obj3D = ls.Obj3D; l.Vec = ls.Vec;
            l.FloatOf = ls.FloatOf; l.FloatBox = ls.FloatBox;
            l.Version++;
            Layers.Add(l);
        }
        Active = Layers.Contains(s.Active) ? s.Active : Layers[^1];
        Sel = s.Sel == null ? null : new SKPath(s.Sel);
        Collage = s.Collage?.Clone();
        Paper = s.Paper; Transparent = s.Transparent;
        NotifyAll();
    }

    /// <summary>Releases all bitmaps held by the document (when the document closes).</summary>
    public void DisposeAll()
    {
        var set = new HashSet<SKBitmap>(Layers.Select(l => l.Bmp));
        if (Collage != null) foreach (var c in Collage.Cells) if (c.Src != null) set.Add(c.Src);
        foreach (var b in Undo.AllBitmaps()) set.Add(b);
        foreach (var l in Layers) { l.Levels?.Dispose(); }
        foreach (var b in set) b.Dispose();
        Undo.Clear();
    }
}
