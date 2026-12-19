using SkiaSharp;

namespace Painter;

public abstract class UndoStep
{
    public long Id;
    public string Name;
    public abstract void Undo(Doc d);
    public abstract void Redo(Doc d);
    public virtual long Bytes => 0;
    public virtual IEnumerable<SKBitmap> Bitmaps() { yield break; }
}

/// <summary>Changes to the layer list/properties/canvas size/selection (bitmaps are held by reference).</summary>
public sealed class StateStep : UndoStep
{
    readonly DocState A, B; readonly long bytes;
    public StateStep(string name, DocState a, DocState b)
    {
        Name = name; A = a; B = b;
        var inB = new HashSet<SKBitmap>(b.Layers.Select(l => l.Bmp));
        bytes = a.Layers.Where(l => !inB.Contains(l.Bmp)).Select(l => (long)l.Bmp.ByteCount).Sum();
    }
    public override void Undo(Doc d) => d.Restore(A);
    public override void Redo(Doc d) => d.Restore(B);
    public override long Bytes => bytes;
    public override IEnumerable<SKBitmap> Bitmaps() => A.Layers.Select(l => l.Bmp).Concat(B.Layers.Select(l => l.Bmp))
        .Concat(Srcs(A)).Concat(Srcs(B));
    static IEnumerable<SKBitmap> Srcs(DocState s) => s.Collage == null ? Enumerable.Empty<SKBitmap>() : s.Collage.Cells.Where(c => c.Src != null).Select(c => c.Src);
}

/// <summary>Pixel change in a rectangular region of a layer bitmap.</summary>
public sealed class PixelsStep : UndoStep
{
    readonly Layer L; readonly SKBitmap Bmp, Before, After; readonly SKRectI R;
    public PixelsStep(string name, Layer l, SKBitmap bmp, SKRectI r, SKBitmap before, SKBitmap after)
    { Name = name; L = l; Bmp = bmp; R = r; Before = before; After = after; }
    void Put(Doc d, SKBitmap src)
    {
        Pix.Copy(src, new SKRectI(0, 0, src.Width, src.Height), Bmp, R.Left, R.Top);
        if (L.Bmp == Bmp) d.NotifyLayerPixels(L, R);
    }
    public override void Undo(Doc d) => Put(d, Before);
    public override void Redo(Doc d) => Put(d, After);
    public override long Bytes => Before.ByteCount + After.ByteCount;
    public override IEnumerable<SKBitmap> Bitmaps() { yield return Before; yield return After; yield return Bmp; }
}

public sealed class Compound : UndoStep
{
    readonly List<UndoStep> S;
    public Compound(string name, List<UndoStep> s) { Name = name; S = s; }
    public override void Undo(Doc d) { for (int i = S.Count - 1; i >= 0; i--) S[i].Undo(d); }
    public override void Redo(Doc d) { foreach (var s in S) s.Redo(d); }
    public override long Bytes => S.Sum(s => s.Bytes);
    public override IEnumerable<SKBitmap> Bitmaps() => S.SelectMany(s => s.Bitmaps());
}

public sealed class UndoStack
{
    readonly Doc d;
    readonly List<UndoStep> undo = new(), redo = new();
    long seq;
    List<UndoStep> group; string groupName; int depth;
    const int MaxSteps = 100;
    const long MaxBytes = 1_600_000_000;

    public event Action Changed;
    public UndoStack(Doc doc) { d = doc; }

    public long CurrentId => undo.Count > 0 ? undo[^1].Id : 0;
    public bool CanUndo => undo.Count > 0 && depth == 0;
    public bool CanRedo => redo.Count > 0 && depth == 0;
    public string UndoName => undo.Count > 0 ? undo[^1].Name : null;
    public string RedoName => redo.Count > 0 ? redo[^1].Name : null;

    public void BeginGroup(string name)
    {
        if (depth++ == 0) { group = new List<UndoStep>(); groupName = name; }
    }

    public void EndGroup()
    {
        if (depth == 0) return;
        if (--depth > 0) return;
        var g = group; group = null;
        if (g.Count == 1) { g[0].Name = groupName ?? g[0].Name; PushCore(g[0]); }
        else if (g.Count > 1) PushCore(new Compound(groupName, g));
    }

    public void Push(UndoStep s)
    {
        if (depth > 0) group.Add(s); else PushCore(s);
    }

    void PushCore(UndoStep s)
    {
        s.Id = ++seq;
        undo.Add(s);
        if (redo.Count > 0) { var dropped = redo.ToList(); redo.Clear(); Release(dropped); }
        long total = undo.Sum(x => x.Bytes);
        while (undo.Count > 1 && (undo.Count > MaxSteps || total > MaxBytes))
        {
            var first = undo[0]; undo.RemoveAt(0); total -= first.Bytes;
            Release(new[] { first });
        }
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        var s = undo[^1]; undo.RemoveAt(undo.Count - 1);
        s.Undo(d); redo.Add(s);
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var s = redo[^1]; redo.RemoveAt(redo.Count - 1);
        s.Redo(d); undo.Add(s);
        Changed?.Invoke();
    }

    void Release(IEnumerable<UndoStep> dropped)
    {
        var cand = new HashSet<SKBitmap>(dropped.SelectMany(s => s.Bitmaps()));
        if (cand.Count == 0) return;
        foreach (var l in d.Layers) cand.Remove(l.Bmp);
        if (d.Collage != null) foreach (var c in d.Collage.Cells) if (c.Src != null) cand.Remove(c.Src);
        foreach (var s in undo) foreach (var b in s.Bitmaps()) cand.Remove(b);
        foreach (var s in redo) foreach (var b in s.Bitmaps()) cand.Remove(b);
        foreach (var b in cand) b.Dispose();
    }

    /// <summary>Recorded (undoable) steps after the step with the given id (oldest first).</summary>
    public List<UndoStep> StepsAfter(long id) => undo.Where(s => s.Id > id).ToList();

    /// <summary>Replaces all undoable steps after the given id with a single step (without applying anything to the document).</summary>
    public void ReplaceAfter(long id, UndoStep s)
    {
        if (depth > 0) { Push(s); return; }
        var removed = undo.Where(x => x.Id > id).ToList();
        undo.RemoveAll(x => x.Id > id);
        PushCore(s);
        Release(removed);
    }

    public IEnumerable<SKBitmap> AllBitmaps() => undo.Concat(redo).SelectMany(s => s.Bitmaps());
    public void Clear() { undo.Clear(); redo.Clear(); }
}
