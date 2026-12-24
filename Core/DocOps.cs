using SkiaSharp;

namespace Painter;

/// <summary>All undoable operations on a document.</summary>
public static unsafe class DocOps
{
    public static SKMatrix T(float x, float y) => SKMatrix.CreateTranslation(x, y);
    public static SKMatrix Mul(SKMatrix a, SKMatrix b) => SKMatrix.Concat(a, b); // b first, then a

    public static void Commit(Doc d, string name, DocState before)
    {
        d.Undo.Push(new StateStep(name, before, d.Capture()));
        d.NotifyAll();
    }

    /// <summary>Enlarges the layer bitmap if it doesn't cover the given document area (undoable).</summary>
    public static void EnsureCovers(Doc d, Layer L, SKRect docArea)
    {
        if (!L.Xf.TryInvert(out var inv)) return;
        var need = Pix.Out(inv.MapRect(docArea));
        var cur = new SKRectI(0, 0, L.Bmp.Width, L.Bmp.Height);
        if (cur.Contains(need)) return;
        var nr = SKRectI.Union(cur, need);
        if (nr.Width > 16384 || nr.Height > 16384) nr = SKRectI.Intersect(nr, SKRectI.Inflate(cur, 8192 - cur.Width / 2, 8192 - cur.Height / 2));
        if (nr == cur) return;
        var before = d.Capture();
        var nb = Pix.New(nr.Width, nr.Height);
        Pix.Copy(L.Bmp, cur, nb, -nr.Left, -nr.Top);
        L.Bmp = nb;
        L.Xf = Mul(L.Xf, T(nr.Left, nr.Top));
        L.TouchAll();
        d.Undo.Push(new StateStep("", before, d.Capture()));
    }

    /// <summary>Undoable pixel operation that draws on the active layer in document coordinates.</summary>
    public static bool PixelEdit(Doc d, Layer L, SKRect docArea, string name, Action<SKCanvas> draw)
    {
        docArea = SKRect.Intersect(docArea, d.CanvasRect);
        if (docArea.IsEmpty || L == null || L.Obj3D != null) return false; // a 3D object is no picture
        d.Undo.BeginGroup(name);
        try
        {
            EnsureCovers(d, L, docArea);
            if (!L.Xf.TryInvert(out var inv)) return false;
            var lr = Pix.Clip(SKRectI.Inflate(Pix.Out(inv.MapRect(docArea)), 2, 2), L.Bmp.Width, L.Bmp.Height);
            if (lr.IsEmpty) return false;
            var before = Pix.Extract(L.Bmp, lr);
            using (var c = new SKCanvas(L.Bmp))
            {
                c.ClipRect(Pix.F(lr));
                c.SetMatrix(inv);
                draw(c);
            }
            var after = Pix.Extract(L.Bmp, lr);
            d.Undo.Push(new PixelsStep(name, L, L.Bmp, lr, before, after));
            d.NotifyLayerPixels(L, lr);
            return true;
        }
        finally { d.Undo.EndGroup(); }
    }

    // ================= layers =================

    /// <summary>"Layer N" that isn't used yet; skip: layers that don't count (e.g. one about to be removed).</summary>
    public static string NextName(Doc d, int skip = 0)
    {
        int n = Math.Max(1, d.Layers.Count + 1 - skip);
        while (d.Layers.Any(l => l.Name == Loc.F("doc.layer_n", n))) n++;
        return Loc.F("doc.layer_n", n);
    }

    public static Layer AddLayer(Doc d, string name = null, SKBitmap bmp = null, SKMatrix? xf = null, string undoName = null)
    {
        undoName ??= Loc.T("undo.new_layer");
        var before = d.Capture();
        var L = new Layer { Name = name ?? NextName(d), Bmp = bmp ?? Pix.New(d.W, d.H), Xf = xf ?? SKMatrix.Identity };
        d.Layers.Insert(DocScene.IndexForFlat(d), L);
        d.Active = L;
        Commit(d, undoName, before);
        return L;
    }

    /// <summary>Adds an image as a new layer; scales it down to fit if it's larger than the canvas.</summary>
    public static Layer AddImage(Doc d, SKBitmap bmp, string name, SKPoint? center = null)
    {
        float s = Math.Min(1f, Math.Min(d.W / (float)bmp.Width, d.H / (float)bmp.Height));
        var c = center ?? new SKPoint(d.W / 2f, d.H / 2f);
        var xf = Mul(T(c.X - bmp.Width * s / 2, c.Y - bmp.Height * s / 2), SKMatrix.CreateScale(s, s));
        if (s == 1f) xf = T(MathF.Round(c.X - bmp.Width / 2f), MathF.Round(c.Y - bmp.Height / 2f));
        return AddLayer(d, name, bmp, xf, Loc.T("undo.add_image"));
    }

    public static void Duplicate(Doc d)
    {
        var s = d.Active;
        var before = d.Capture();
        var L = new Layer { Name = Loc.F("doc.copy_name", s.Name), Bmp = s.Bmp.Copy(), Xf = s.Xf, Opacity = s.Opacity, Visible = s.Visible, Text = s.Text, Obj3D = s.Obj3D, Vec = s.Vec };
        d.Layers.Insert(d.ActiveIndex + 1, L);
        if (L.Obj3D != null) Beside(L);
        d.Active = L;
        Commit(d, Loc.T("undo.duplicate_layer"), before);
    }

    public static bool Delete(Doc d, Layer L = null)
    {
        L ??= d.Active;
        if (d.Layers.Count <= 1) return false;
        var before = d.Capture();
        int i = d.Layers.IndexOf(L);
        d.Layers.RemoveAt(i);
        if (d.Active == L) d.Active = d.Layers[Math.Max(0, i - 1)];
        Commit(d, Loc.T("undo.delete_layer"), before);
        return true;
    }

    public static void MoveLayer(Doc d, Layer L, int newIndex)
    {
        int i = d.Layers.IndexOf(L);
        newIndex = Math.Clamp(newIndex, 0, d.Layers.Count - 1);
        if (i == newIndex || i < 0) return;
        var before = d.Capture();
        d.Layers.RemoveAt(i);
        d.Layers.Insert(newIndex, L);
        Commit(d, Loc.T("undo.layer_order"), before);
    }

    /// <summary>Puts the layers into the given order (bottom to top); a single undo step.</summary>
    public static bool Reorder(Doc d, IReadOnlyList<Layer> order, string name = null)
    {
        name ??= Loc.T("undo.layer_order");
        if (order.Count != d.Layers.Count || order.SequenceEqual(d.Layers) || order.Any(l => !d.Layers.Contains(l))) return false;
        var before = d.Capture();
        d.Layers.Clear();
        d.Layers.AddRange(order);
        Commit(d, name, before);
        return true;
    }

    /// <summary>Deletes several layers in one step; at least one layer must remain.</summary>
    public static bool DeleteLayers(Doc d, IEnumerable<Layer> layers)
    {
        var set = layers.Where(d.Layers.Contains).ToHashSet();
        if (set.Count == 0 || set.Count >= d.Layers.Count) return false;
        var before = d.Capture();
        int lowest = d.Layers.FindIndex(set.Contains);
        bool activeGone = set.Contains(d.Active);
        d.Layers.RemoveAll(set.Contains);
        if (activeGone) d.Active = d.Layers[Math.Clamp(lowest - 1, 0, d.Layers.Count - 1)];
        Commit(d, set.Count == 1 ? Loc.T("undo.delete_layer") : Loc.F("undo.delete_layers", set.Count), before);
        return true;
    }

    /// <summary>Duplicates layers (each copy right above its source); returns the copies bottom to top.</summary>
    public static List<Layer> DuplicateLayers(Doc d, IEnumerable<Layer> layers)
    {
        var src = d.Layers.Where(layers.Contains).ToList();
        var copies = new List<Layer>();
        if (src.Count == 0) return copies;
        var before = d.Capture();
        Layer newActive = null;
        foreach (var s in src)
        {
            var L = new Layer { Name = Loc.F("doc.copy_name", s.Name), Bmp = s.Bmp.Copy(), Xf = s.Xf, Opacity = s.Opacity, Visible = s.Visible, Text = s.Text, Obj3D = s.Obj3D, Vec = s.Vec };
            d.Layers.Insert(d.Layers.IndexOf(s) + 1, L); if (L.Obj3D != null) Beside(L);
            copies.Add(L);
            if (s == d.Active) newActive = L;
        }
        d.Active = newActive ?? copies[^1];
        Commit(d, copies.Count == 1 ? Loc.T("undo.duplicate_layer") : Loc.F("undo.duplicate_layers", copies.Count), before);
        return copies;
    }

    /// <summary>A second object in the very same place could not be seen: it stands a little beside the first.</summary>
    public static void Beside(Layer L) { float k = DocScene.Radius(L) * 0.35f; L.Xf = Mul(T(k, k), L.Xf); L.Obj3D = L.Obj3D with { Z = L.Obj3D.Z + k }; }

    /// <summary>
    /// Merges the selected layers into one layer (in order). Hidden layers are not merged and stay in place;
    /// if all are hidden they are merged anyway and the result stays hidden. The result takes the place of the topmost selected layer;
    /// if the selection is contiguous from the very bottom and the bottom one is the background, the result stays a background.
    /// </summary>
    public static Layer MergeLayers(Doc d, IEnumerable<Layer> layers)
    {
        var m = d.Layers.Where(l => layers.Contains(l) && l.Obj3D == null).ToList(); // 3D objects stay objects
        bool allHidden = m.Count > 0 && m.All(l => !l.Visible);
        if (!allHidden) m = m.Where(l => l.Visible).ToList();
        if (m.Count < 2) return null;
        var before = d.Capture();
        var lo = m[0];
        bool contig = d.Layers.IndexOf(m[^1]) - d.Layers.IndexOf(lo) == m.Count - 1;
        bool keepBg = lo.IsBackground && contig && d.Layers.IndexOf(lo) == 0;
        var target = keepBg ? lo : m[^1];
        SKRectI r;
        if (m.Any(l => l.IsBackground)) r = new SKRectI(0, 0, d.W, d.H);
        else
        {
            var u = SKRect.Empty;
            foreach (var L in m)
            {
                var b = L.ContentDocBounds();
                if (b.IsEmpty) continue;
                u = u.IsEmpty ? b : SKRect.Union(u, b);
            }
            if (u.IsEmpty) u = d.CanvasRect;
            r = Pix.Out(u);
        }
        var nb = Pix.New(r.Width, r.Height);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint())
        {
            c.Clear(SKColors.Transparent);
            var mx = T(-r.Left, -r.Top);
            foreach (var L in m) Render.DrawLayer(c, L, mx, 1, false, p, L.Opacity, true);
        }
        target.Bmp = nb; target.Xf = T(r.Left, r.Top); target.Opacity = 1; target.Visible = !allHidden;
        target.IsBackground = keepBg;
        target.Text = null; target.Obj3D = null; target.Vec = null;
        target.TouchAll();
        d.Layers.RemoveAll(l => l != target && m.Contains(l));
        d.Active = target;
        Commit(d, Loc.F("undo.merge_layers", m.Count), before);
        return target;
    }

    public static void SetActive(Doc d, Layer L)
    {
        if (d.Active == L) return;
        d.Active = L;
        d.NotifyStructure();
    }

    public static void SetProp(Doc d, string name, Action change)
    {
        var before = d.Capture();
        change();
        Commit(d, name, before);
    }

    public static bool MergeDown(Doc d)
    {
        int i = d.ActiveIndex;
        if (i <= 0) return false;
        var up = d.Layers[i]; var lo = d.Layers[i - 1];
        if (up.Obj3D != null || lo.Obj3D != null) return false; // 3D objects stay objects
        var before = d.Capture();
        SKRectI r;
        if (lo.IsBackground) r = new SKRectI(0, 0, d.W, d.H);
        else
        {
            var a = lo.ContentDocBounds(); var b = up.Visible ? up.ContentDocBounds() : SKRect.Empty;
            var u = a.IsEmpty ? b : b.IsEmpty ? a : SKRect.Union(a, b);
            if (u.IsEmpty) u = d.CanvasRect;
            r = Pix.Out(u);
        }
        var nb = Pix.New(r.Width, r.Height, lo.IsBackground ? lo.BgColor : null);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint())
        {
            var m = T(-r.Left, -r.Top);
            if (lo.IsBackground) { c.Clear(SKColors.Transparent); }
            Render.DrawLayer(c, lo, m, 1, false, p, lo.Opacity, true);
            if (up.Visible) Render.DrawLayer(c, up, m, 1, false, p, up.Opacity);
        }
        lo.Bmp = nb; lo.Xf = T(r.Left, r.Top); lo.Opacity = 1; lo.Visible = true;
        lo.Text = null; lo.Obj3D = null; lo.Vec = null; lo.TouchAll();
        d.Layers.RemoveAt(i);
        d.Active = lo;
        Commit(d, Loc.T("undo.merge_down"), before);
        return true;
    }

    public static void FlattenAll(Doc d)
    {
        var before = d.Capture();
        // the 3D objects stay as they are, above the flattened picture
        var objs = d.Layers.Where(l => l.Obj3D != null).ToList(); d.Layers.RemoveAll(l => l.Obj3D != null); if (d.Layers.Count == 0) { d.Restore(before); return; }
        var bmp = Render.Flatten(d);
        var bgL = d.Layers.FirstOrDefault(l => l.IsBackground);
        var L = new Layer { Name = Loc.T("doc.background"), Bmp = bmp, IsBackground = bgL != null, BgColor = bgL?.BgColor ?? SKColors.White };
        d.Layers.Clear(); d.Layers.Add(L); d.Layers.AddRange(objs); d.Active = L;
        Commit(d, Loc.T("undo.flatten"), before);
    }

    static SKPoint ContentCenter(Layer L)
    {
        if (L.Obj3D != null) return new SKPoint(L.Obj3D.Size / 2f, L.Obj3D.Size / 2f);
        var cb = L.ContentBounds();
        var r = cb.IsEmpty ? L.LocalRect : Pix.F(cb);
        return new SKPoint(r.MidX, r.MidY);
    }

    public static void FlipLayer(Doc d, bool horizontal)
    {
        var L = d.Active; var c = ContentCenter(L);
        SetProp(d, horizontal ? Loc.T("undo.flip_h") : Loc.T("undo.flip_v"), () =>
            XfKeepVector(d, L, Mul(L.Xf, SKMatrix.CreateScale(horizontal ? -1 : 1, horizontal ? 1 : -1, c.X, c.Y))));
    }

    public static void RotateLayer(Doc d, float deg)
    {
        var L = d.Active; var c = ContentCenter(L);
        SetProp(d, Loc.T("undo.rotate"), () => XfKeepVector(d, L, Mul(L.Xf, SKMatrix.CreateRotationDegrees(deg, c.X, c.Y))));
    }

    /// <summary>Sets the layer transform; a vector layer is redrawn from its transformed points instead, so it stays editable
    /// (if the change can be expressed that way).</summary>
    static void XfKeepVector(Doc d, Layer L, SKMatrix nx)
    {
        var v = VectorTool.Live(L);
        if (v != null && L.Xf.TryInvert(out var inv) && VectorTool.Transform(v, Mul(nx, inv)) is VecInfo nv) { VectorTool.Redraw(d, L, nv, L.Bmp); return; }
        L.Xf = nx;
    }

    public static void CenterLayer(Doc d)
    {
        var L = d.Active; var b = L.ContentDocBounds();
        if (b.IsEmpty) return;
        SetProp(d, Loc.T("undo.center"), () => L.Xf = Mul(T(d.W / 2f - b.MidX, d.H / 2f - b.MidY), L.Xf));
    }

    public static void FitLayer(Doc d, bool fill)
    {
        var L = d.Active; var b = L.ContentDocBounds();
        if (b.IsEmpty) return;
        float s = fill ? Math.Max(d.W / b.Width, d.H / b.Height) : Math.Min(d.W / b.Width, d.H / b.Height);
        SetProp(d, Loc.T("undo.fit_canvas"), () =>
            XfKeepVector(d, L, Mul(T(d.W / 2f, d.H / 2f), Mul(SKMatrix.CreateScale(s, s), Mul(T(-b.MidX, -b.MidY), L.Xf)))));
    }

    public static void ResetLayer(Doc d)
    {
        var L = d.Active;
        var b = L.ContentDocBounds();
        SetProp(d, Loc.T("undo.reset_transform"), () =>
        {
            // a rotated shape: back to upright (it stays editable)
            if (VectorTool.Live(L) is VecInfo v && v.Rot != 0) { VectorTool.Redraw(d, L, v with { Rot = 0 }, L.Bmp); return; }
            var cb = L.ContentBounds(); var lr = cb.IsEmpty ? L.LocalRect : Pix.F(cb);
            L.Xf = T(MathF.Round(b.MidX - lr.MidX), MathF.Round(b.MidY - lr.MidY));
        });
    }

    // ================= canvas =================

    static void RebakeBackground(Layer L, int w, int h)
    {
        var nb = Pix.New(w, h, L.BgColor);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint())
            Render.DrawLayer(c, L, SKMatrix.Identity, 1, false, p, 1f, true);
        L.Bmp = nb; L.Xf = SKMatrix.Identity; L.TouchAll();
    }

    /// <summary>"Bakes" the layer onto the document grid (applies the transform to the pixels).</summary>
    static void Bake(Layer L)
    {
        var cb = L.ContentBounds();
        if (cb.IsEmpty) { L.Bmp = Pix.New(1, 1); L.Xf = SKMatrix.Identity; L.TouchAll(); return; }
        var r = Pix.Out(L.Xf.MapRect(Pix.F(cb)));
        if (r.Width > 16384 || r.Height > 16384) return;
        var nb = Pix.New(r.Width, r.Height);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint())
            Render.DrawLayer(c, L, T(-r.Left, -r.Top), 1, false, p, 1f, true);
        L.Bmp = nb; L.Xf = T(r.Left, r.Top); L.TouchAll();
    }

    /// <summary>Changes the canvas size; (ox,oy) is the content's offset on the new canvas (negative when cropping).</summary>
    public static void ResizeCanvas(Doc d, int w, int h, float ox, float oy, string name)
    {
        w = Math.Clamp(w, 1, 30000); h = Math.Clamp(h, 1, 30000);
        if (w == d.W && h == d.H && ox == 0 && oy == 0) return;
        var before = d.Capture();
        ApplyCanvasMatrix(d, T(ox, oy), w, h);
        Commit(d, name, before);
    }

    static void ApplyCanvasMatrix(Doc d, SKMatrix m, int w, int h, bool bake = false)
    {
        foreach (var L in d.Layers)
        {
            L.Xf = Mul(m, L.Xf);
            // resizing the picture resizes the 3D scene with it
            if (L.Obj3D != null && !float.IsNaN(L.Obj3D.Z)) { float k = MathF.Sqrt(MathF.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY)); if (MathF.Abs(k - 1) > 1e-4f) L.Obj3D = L.Obj3D with { Z = L.Obj3D.Z * k }; }
            if (L.IsBackground) RebakeBackground(L, w, h);
            else if (bake && L.Obj3D == null) Bake(L); // (an object is drawn from its shape: nothing to bake)
        }
        if (d.Sel != null) { var s = new SKPath(d.Sel); s.Transform(m); d.Sel = s; }
        d.W = w; d.H = h;
        d.Collage = null;
        if (d.Sel != null)
        {
            var cp = new SKPath(); cp.AddRect(d.CanvasRect);
            d.Sel = d.Sel.Op(cp, SKPathOp.Intersect);
            if (d.Sel != null && d.Sel.Bounds.IsEmpty) d.Sel = null;
        }
    }

    /// <summary>Scales the image to a new size (all layers).</summary>
    public static void Resample(Doc d, int w, int h)
    {
        w = Math.Clamp(w, 1, 30000); h = Math.Clamp(h, 1, 30000);
        if (w == d.W && h == d.H) return;
        var before = d.Capture();
        ApplyCanvasMatrix(d, SKMatrix.CreateScale(w / (float)d.W, h / (float)d.H), w, h, bake: true);
        Commit(d, Loc.T("undo.resize_image"), before);
    }

    public static void RotateCanvas(Doc d, bool cw)
    {
        var before = d.Capture();
        var m = cw ? new SKMatrix(0, -1, d.H, 1, 0, 0, 0, 0, 1) : new SKMatrix(0, 1, 0, -1, 0, d.W, 0, 0, 1);
        ApplyCanvasMatrix(d, m, d.H, d.W);
        Commit(d, Loc.T("undo.rotate_canvas"), before);
    }

    public static void FlipCanvas(Doc d, bool horizontal)
    {
        var before = d.Capture();
        var m = horizontal ? new SKMatrix(-1, 0, d.W, 0, 1, 0, 0, 0, 1) : new SKMatrix(1, 0, 0, 0, -1, d.H, 0, 0, 1);
        ApplyCanvasMatrix(d, m, d.W, d.H);
        Commit(d, horizontal ? Loc.T("undo.flip_canvas_h") : Loc.T("undo.flip_canvas_v"), before);
    }

    /// <summary>Crops the canvas to the visible content (drops empty edges).</summary>
    public static bool TrimToContent(Doc d)
    {
        SKRect u = SKRect.Empty;
        using (var flat = Render.Flatten(d))
        {
            // if the background is a solid color, count it as "empty" too
            var bg = d.Layers.FirstOrDefault(l => l.IsBackground && l.Visible);
            SKRectI cb;
            if (bg != null || !d.Transparent) cb = BoundsDifferentFrom(flat, flat.GetPixel(0, 0));
            else cb = Pix.ContentBounds(flat);
            if (cb.IsEmpty) return false;
            u = Pix.F(cb);
        }
        var r = Pix.Out(u);
        if (r.Left == 0 && r.Top == 0 && r.Width == d.W && r.Height == d.H) return false;
        ResizeCanvas(d, r.Width, r.Height, -r.Left, -r.Top, Loc.T("undo.trim_edges"));
        return true;
    }

    static SKRectI BoundsDifferentFrom(SKBitmap b, SKColor c)
    {
        int w = b.Width, h = b.Height, rs = b.RowBytes;
        byte* p = (byte*)b.GetPixels();
        uint key = *(uint*)p;
        int l = w, t = h, r = -1, bo = -1;
        for (int y = 0; y < h; y++)
        {
            uint* row = (uint*)(p + y * (long)rs);
            for (int x = 0; x < w; x++)
            {
                uint v = row[x];
                if (v == key) continue;
                int dd = Math.Max(Math.Max(Math.Abs((int)(v & 255) - (int)(key & 255)), Math.Abs((int)((v >> 8) & 255) - (int)((key >> 8) & 255))),
                                  Math.Max(Math.Abs((int)((v >> 16) & 255) - (int)((key >> 16) & 255)), Math.Abs((int)(v >> 24) - (int)(key >> 24))));
                if (dd < 6) continue;
                if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; if (y > bo) bo = y;
            }
        }
        return r < 0 ? SKRectI.Empty : new SKRectI(l, t, r + 1, bo + 1);
    }

    // ================= selection =================

    public static SKPath Ellipse(SKRect r)
    {
        const float k = 0.5522848f;
        float cx = r.MidX, cy = r.MidY, rx = r.Width / 2, ry = r.Height / 2;
        var p = new SKPath();
        p.MoveTo(cx + rx, cy);
        p.CubicTo(cx + rx, cy + ry * k, cx + rx * k, cy + ry, cx, cy + ry);
        p.CubicTo(cx - rx * k, cy + ry, cx - rx, cy + ry * k, cx - rx, cy);
        p.CubicTo(cx - rx, cy - ry * k, cx - rx * k, cy - ry, cx, cy - ry);
        p.CubicTo(cx + rx * k, cy - ry, cx + rx, cy - ry * k, cx + rx, cy);
        p.Close();
        return p;
    }

    /// <summary>op: 0 new, 1 add, 2 subtract.</summary>
    public static void SetSelection(Doc d, SKPath p, int op, bool inside = false)
    {
        var before = d.Capture();
        var cp = new SKPath(); cp.AddRect(d.CanvasRect);
        SKPath res;
        var clipped = p == null ? null : inside ? p : (p.Op(cp, SKPathOp.Intersect) ?? p);
        if (op == 0 || d.Sel == null) res = op == 2 ? d.Sel : clipped;
        else res = clipped == null ? d.Sel : d.Sel.Op(clipped, op == 1 ? SKPathOp.Union : SKPathOp.Difference);
        if (res != null && (res.IsEmpty || res.Bounds.Width < 0.5f || res.Bounds.Height < 0.5f)) res = null;
        d.Sel = res;
        d.Undo.Push(new StateStep(res == null ? Loc.T("undo.deselect") : Loc.T("undo.selection"), before, d.Capture()));
        d.NotifySelection();
    }

    public static void SelectAll(Doc d) { var p = new SKPath(); p.AddRect(d.CanvasRect); SetSelection(d, p, 0); }
    public static void Deselect(Doc d) { if (d.Sel != null) SetSelection(d, null, 0); }

    public static void InvertSelection(Doc d)
    {
        var cp = new SKPath(); cp.AddRect(d.CanvasRect);
        var inv = d.Sel == null ? cp : cp.Op(d.Sel, SKPathOp.Difference);
        SetSelection(d, inv, 0);
    }

    /// <summary>The selected part of the active layer (all of it if there is no selection) — with its position in document coordinates.</summary>
    public static SKBitmap CopySelection(Doc d, out SKPointI origin)
    {
        origin = default;
        var L = d.Active;
        SKRect b = d.Sel != null ? d.Sel.Bounds : L.ContentDocBounds();
        b = SKRect.Intersect(b, d.CanvasRect);
        if (b.IsEmpty) return null;
        var r = Pix.Out(b);
        var bmp = Pix.New(r.Width, r.Height);
        using (var c = new SKCanvas(bmp))
        using (var p = new SKPaint())
        {
            c.Translate(-r.Left, -r.Top);
            if (d.Sel != null) c.ClipPath(d.Sel, SKClipOperation.Intersect, true);
            Render.DrawLayer(c, L, SKMatrix.Identity, 1, false, p, 1f, true);
        }
        var cb = Pix.ContentBounds(bmp);
        if (cb.IsEmpty) { bmp.Dispose(); return null; }
        if (cb.Width != bmp.Width || cb.Height != bmp.Height)
        {
            var t = Pix.Extract(bmp, cb); bmp.Dispose(); bmp = t;
            r = new SKRectI(r.Left + cb.Left, r.Top + cb.Top, r.Left + cb.Right, r.Top + cb.Bottom);
        }
        origin = new SKPointI(r.Left, r.Top);
        return bmp;
    }

    public static bool DeleteSelection(Doc d, string name = null)
    {
        name ??= Loc.T("undo.delete");
        if (d.Sel == null) return false;
        var L = d.Active?.Obj3D != null ? Doc.PlainTarget(d) : d.Active; var sel = d.Sel; if (L == null) return false; // an object is not cut
        return PixelEdit(d, L, sel.Bounds, name, c =>
        {
            using var p = L.IsBackground
                ? new SKPaint { Color = L.BgColor, IsAntialias = true, BlendMode = SKBlendMode.Src }
                : new SKPaint { Color = SKColors.Black, IsAntialias = true, BlendMode = SKBlendMode.DstOut };
            c.DrawPath(sel, p);
        });
    }

    /// <summary>Copies the selection into a new layer (Ctrl+J). If cut=true, deletes it from the source.</summary>
    public static Layer SelectionToLayer(Doc d, bool cut, string name, Action<Layer> setup = null)
    {
        var bmp = CopySelection(d, out var o);
        if (bmp == null) return null;
        d.Undo.BeginGroup(name);
        try
        {
            if (cut) DeleteSelection(d, name);
            var before = d.Capture();
            var L = new Layer { Name = cut ? Loc.T("doc.cut_piece") : Loc.T("doc.selection_copy"), Bmp = bmp, Xf = T(o.X, o.Y) };
            d.Layers.Insert(DocScene.IndexForFlat(d), L);
            d.Active = L;
            d.Sel = null;
            setup?.Invoke(L);
            d.Undo.Push(new StateStep(name, before, d.Capture()));
            d.NotifyAll();
            return L;
        }
        finally { d.Undo.EndGroup(); }
    }

    public static void CropToSelection(Doc d)
    {
        if (d.Sel == null) return;
        var r = Pix.Out(SKRect.Intersect(d.Sel.Bounds, d.CanvasRect));
        if (r.IsEmpty) return;
        d.Undo.BeginGroup(Loc.T("undo.crop_to_selection"));
        d.Sel = null;
        ResizeCanvas(d, r.Width, r.Height, -r.Left, -r.Top, Loc.T("undo.crop_to_selection"));
        d.Undo.EndGroup();
        d.NotifyAll();
    }

    /// <summary>
    /// Topmost layer at the point clicked with the move tool: a pixel drawn there (alpha), the box of a text layer
    /// or the frame of a moved piece. Hidden layers and the background don't count. r: extra radius (document px) for thin lines.
    /// </summary>
    public static Layer PickLayer(Doc d, SKPoint pt, int r = 0)
    {
        for (int i = d.Layers.Count - 1; i >= 0; i--)
        {
            var L = d.Layers[i];
            if (!L.Visible || L.IsBackground || L.EditHidden || L.Bmp == null || L.Opacity <= 0.02f) continue;
            if (L.Obj3D != null) { if (DocScene.Pick(d, pt) is Layer ob) return ob; while (i > 0 && d.Layers[i - 1].Obj3D != null) i--; continue; }
            if (!L.Xf.TryInvert(out var inv)) continue;
            var q = inv.MapPoint(pt);
            if (L.Text != null) { if (L.LocalRect.Contains(q)) return L; continue; }
            if (L.FloatOf != null && L.FloatBox is SKRect fb) { if (fb.Contains(q)) return L; continue; }
            int cx = (int)MathF.Floor(q.X), cy = (int)MathF.Floor(q.Y);
            int rr = L.Vec != null && VecRender.IsLine(L.Vec.Kind) ? Math.Max(0, (int)MathF.Ceiling(r / Math.Max(1e-3f, L.Scale))) : 0;
            if (cx < -rr || cy < -rr || cx >= L.Bmp.Width + rr || cy >= L.Bmp.Height + rr) continue;
            for (int y = cy - rr; y <= cy + rr; y++)
                for (int x = cx - rr; x <= cx + rr; x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= rr * rr && Pix.AlphaAt(L.Bmp, x, y) > 20) return L;
        }
        return null;
    }

    // ================= objects onto the selected layer =================

    /// <summary>Can a finished shape/line/text be drawn into this layer's pixels? (Visible, plain raster: not text/3D/vector,
    /// not a moved piece, not a collage cell.)</summary>
    public static bool CanTakeDrawing(Doc d, Layer t) =>
        t != null && d.Layers.Contains(t) && t.Visible && !t.EditHidden && t.Bmp != null && t.Text == null && t.Obj3D == null && t.Vec == null
        && t.FloatOf == null && (d.Collage == null || !d.Collage.Cells.Any(c => c.L == t));

    /// <summary>Draws layer src into the pixels of target (enlarging target if needed; the background stays canvas-sized),
    /// removes src and makes target active. No undo is recorded here.</summary>
    public static bool MergeInto(Doc d, Layer src, Layer target)
    {
        if (!target.Xf.TryInvert(out var inv)) return false;
        var m = Mul(inv, src.Xf); // src pixel → target pixel
        var cur = new SKRectI(0, 0, target.Bmp.Width, target.Bmp.Height);
        var need = Pix.Out(m.MapRect(src.LocalRect));
        var nr = target.IsBackground ? cur : SKRectI.Union(cur, need);
        if (nr.Width > 16384 || nr.Height > 16384) nr = SKRectI.Intersect(nr, SKRectI.Inflate(cur, 8192 - cur.Width / 2, 8192 - cur.Height / 2));
        var nb = Pix.New(nr.Width, nr.Height);
        Pix.Copy(target.Bmp, cur, nb, -nr.Left, -nr.Top);
        using (var c = new SKCanvas(nb))
        using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium, Color = SKColors.White.WithAlpha((byte)Math.Clamp(src.Opacity * 255, 0, 255)) })
        {
            // in a collage, objects drawn onto a layer stay inside the cells (not on the frame/gaps)
            if (d.Collage != null && CollageOps.DrawClip(d) is SKPath clip)
            {
                c.SetMatrix(Mul(T(-nr.Left, -nr.Top), inv));
                c.ClipPath(clip, SKClipOperation.Intersect, true);
                if (!ReferenceEquals(clip, d.Sel)) clip.Dispose();
            }
            c.SetMatrix(Mul(T(-nr.Left, -nr.Top), m));
            c.DrawBitmap(src.Bmp, 0, 0, p);
        }
        target.Bmp = nb;
        target.Xf = Mul(target.Xf, T(nr.Left, nr.Top));
        target.TouchAll();
        d.Layers.Remove(src);
        d.Active = target;
        return true;
    }

    // ================= fill =================

    public static bool Fill(Doc d, SKPoint pt, SKColor color, float tolerance, bool sampleAll)
    {
        int sx = (int)MathF.Floor(pt.X), sy = (int)MathF.Floor(pt.Y);
        if (sx < 0 || sy < 0 || sx >= d.W || sy >= d.H) return false;
        var sel = CollageOps.DrawClip(d); // the selection; in a collage also only the cells
        if (sel != null && !sel.Contains(pt.X, pt.Y)) return false;
        using var src = sampleAll ? Render.Flatten(d) : Render.Flatten(d, null, d.Active);
        using var mask = FloodMask(src, sx, sy, (int)(Math.Clamp(tolerance, 0, 1) * 255), out var bounds);
        if (bounds.IsEmpty) return false;
        return PixelEdit(d, d.Active, Pix.F(SKRectI.Inflate(bounds, 1, 1)), Loc.T("undo.fill"), c =>
        {
            if (sel != null) c.ClipPath(sel, SKClipOperation.Intersect, true);
            using var p = new SKPaint { Color = color, FilterQuality = SKFilterQuality.Low };
            c.DrawBitmap(mask, 0, 0, p);
        });
    }

    static int Dist(uint a, uint b)
    {
        int d0 = Math.Abs((int)(a & 255) - (int)(b & 255));
        int d1 = Math.Abs((int)((a >> 8) & 255) - (int)((b >> 8) & 255));
        int d2 = Math.Abs((int)((a >> 16) & 255) - (int)((b >> 16) & 255));
        int d3 = Math.Abs((int)(a >> 24) - (int)(b >> 24));
        return Math.Max(Math.Max(d0, d1), Math.Max(d2, d3));
    }

    /// <summary>Flood fill: similar pixels get 255, pixels on the border get a soft edge.</summary>
    internal static SKBitmap FloodMask(SKBitmap src, int sx, int sy, int tol, out SKRectI bounds)
    {
        int w = src.Width, h = src.Height, rs = src.RowBytes;
        byte* sp = (byte*)src.GetPixels();
        var mask = Pix.NewMask(w, h);
        byte* mp = (byte*)mask.GetPixels(); int ms = mask.RowBytes;
        uint seed = *(uint*)(sp + sy * (long)rs + sx * 4);
        int minX = sx, maxX = sx, minY = sy, maxY = sy;
        var stack = new Stack<(int, int)>();
        stack.Push((sx, sy));
        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            uint* row = (uint*)(sp + y * (long)rs); byte* mrow = mp + y * (long)ms;
            if (mrow[x] != 0 || Dist(row[x], seed) > tol) continue;
            int l = x, r = x;
            while (l > 0 && mrow[l - 1] == 0 && Dist(row[l - 1], seed) <= tol) l--;
            while (r < w - 1 && mrow[r + 1] == 0 && Dist(row[r + 1], seed) <= tol) r++;
            for (int i = l; i <= r; i++) mrow[i] = 255;
            if (l < minX) minX = l; if (r > maxX) maxX = r; if (y < minY) minY = y; if (y > maxY) maxY = y;
            for (int dy = -1; dy <= 1; dy += 2)
            {
                int ny = y + dy;
                if (ny < 0 || ny >= h) continue;
                uint* nrow = (uint*)(sp + ny * (long)rs); byte* nm = mp + ny * (long)ms;
                bool inRun = false;
                for (int i = l; i <= r; i++)
                {
                    bool ok = nm[i] == 0 && Dist(nrow[i], seed) <= tol;
                    if (ok && !inRun) { stack.Push((i, ny)); inRun = true; }
                    else if (!ok) inRun = false;
                }
            }
        }
        // soft edge: pixels next to the fill get partial coverage based on similarity
        int x0 = Math.Max(0, minX - 1), x1 = Math.Min(w - 1, maxX + 1), y0 = Math.Max(0, minY - 1), y1 = Math.Min(h - 1, maxY + 1);
        float span = Math.Max(1, 255 - tol);
        for (int y = y0; y <= y1; y++)
        {
            byte* mrow = mp + y * (long)ms; uint* row = (uint*)(sp + y * (long)rs);
            for (int x = x0; x <= x1; x++)
            {
                if (mrow[x] != 0) continue;
                bool nb = (x > 0 && mrow[x - 1] == 255) || (x < w - 1 && mrow[x + 1] == 255)
                       || (y > 0 && mp[(y - 1) * (long)ms + x] == 255) || (y < h - 1 && mp[(y + 1) * (long)ms + x] == 255);
                if (!nb) continue;
                float cov = 1f - (Dist(row[x], seed) - tol) / span;
                if (cov > 0) mrow[x] = (byte)Math.Clamp((int)(cov * 254), 1, 254);
            }
        }
        bounds = new SKRectI(x0, y0, x1 + 1, y1 + 1);
        return mask;
    }
}

/// <summary>
/// A shape/line/text that goes onto the selected layer (Settings.ObjectsOnNewLayer off): while it is being created/edited it is a
/// temporary editable layer above the target; when finished it is drawn into the target's pixels. If nothing else was recorded
/// in between, its whole history (create + edits + merge) becomes a single undo step.
/// </summary>
public sealed class PendingObject
{
    public Doc D;           // document (null: nothing pending)
    public Layer L;         // the temporary object layer (null until it exists)
    public Layer Target;    // the layer that was selected when it was started
    DocState before;        // state before the object was started
    long baseId;            // undo id before the object was started
    readonly HashSet<long> ids = new();

    public bool Waiting => D != null;
    public bool Is(Layer l) => D != null && l != null && L == l;

    public void Begin(Doc d, Layer target, DocState stateBefore)
    {
        D = d; Target = target; before = stateBefore; baseId = d.Undo.CurrentId; L = null; ids.Clear();
    }

    /// <summary>The undo step just recorded belongs to the object.</summary>
    public void Track() { if (D != null && D.Undo.CurrentId != 0) ids.Add(D.Undo.CurrentId); }

    public void Reset() { D = null; L = null; Target = null; before = null; ids.Clear(); }

    /// <summary>
    /// Draws the object into its target (or a new plain layer if the target can't take it) and records the undo step.
    /// own: also counts recorded steps with this name as the object's own. Returns the message to show (or null).
    /// </summary>
    public string Finish(string name, Func<string, bool> own = null)
    {
        var d = D; var l = L; var tgt = Target; var b0 = before; long bid = baseId; var mine = new HashSet<long>(ids);
        Reset();
        if (d == null || l == null || !d.Layers.Contains(l)) return null;
        bool exists = tgt != null && tgt != l && d.Layers.Contains(tgt);
        bool ok = exists && DocOps.CanTakeDrawing(d, tgt);
        string msg = !exists || ok ? null : !tgt.Visible ? Loc.F("b.obj_layer_hidden", tgt.Name) : Loc.F("b.obj_layer_cant", tgt.Name);
        var stateBefore = d.Capture();
        if (!ok)
        {
            tgt = new Layer { Name = DocOps.NextName(d, 1), Bmp = Pix.New(d.W, d.H) };
            d.Layers.Insert(d.Layers.IndexOf(l), tgt);
        }
        if (!DocOps.MergeInto(d, l, tgt)) { d.Restore(stateBefore); return null; }
        var after = d.Capture();
        var tail = d.Undo.StepsAfter(bid);
        bool collapse = b0 != null && tail.Count > 0 && tail.All(s => mine.Contains(s.Id) || (own != null && own(s.Name)));
        if (collapse) d.Undo.ReplaceAfter(bid, new StateStep(name, b0, after));
        else d.Undo.Push(new StateStep(Loc.T("b.undo_merge_object"), stateBefore, after));
        d.NotifyAll();
        return msg;
    }
}
