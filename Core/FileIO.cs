using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
#if !MAC
using System.Windows;
#endif
using SkiaSharp;

namespace Painter;

/// <summary>document.json of a project file (.painter).</summary>
public sealed class ProjectMeta
{
    /// <summary>3D objects are drawn from their shape; the picture stored with them is only for older versions (since 0.0.6).</summary>
    public bool LiveObjects;
    public int Version = 2, Width, Height, Active;
    public string Paper;
    public bool Transparent;
    public List<LayerMeta> Layers = new();
    /// <summary>Collage layout (null: not a collage, or a file from an older version).</summary>
    public CollageMeta Collage;
}

/// <summary>One layer in document.json; File is the layer's PNG inside the zip.</summary>
public sealed class LayerMeta
{
    public string Name, File, BgColor;
    public bool Visible = true, Background;
    public float Opacity = 1;
    public float[] Xf;
    public string Text, TextFont, TextColor;
    public float TextSize;
    public bool Bold, Italic;
    public int Align;
    public string Obj3D, Vec;
}

#pragma warning disable CS0649 // filled in by the JSON reader
/// <summary>belge.json of old .resim files (Ressam). Read only.</summary>
sealed class LegacyProjectMeta
{
    // legacy (Ressam) field names
    [JsonPropertyName("surum")] public int Version = 1;
    [JsonPropertyName("w")] public int Width;
    [JsonPropertyName("h")] public int Height;
    [JsonPropertyName("aktif")] public int Active;
    [JsonPropertyName("kagit")] public string Paper;
    [JsonPropertyName("saydam")] public bool Transparent;
    [JsonPropertyName("katmanlar")] public List<LegacyLayerMeta> Layers = new();

    public ProjectMeta ToCurrent() => new()
    {
        Version = Version, Width = Width, Height = Height, Active = Active, Paper = Paper, Transparent = Transparent,
        Layers = (Layers ?? new()).Select(l => l.ToCurrent()).ToList()
    };
}

sealed class LegacyLayerMeta
{
    // legacy (Ressam) field names
    [JsonPropertyName("ad")] public string Name;
    [JsonPropertyName("dosya")] public string File;
    [JsonPropertyName("bg")] public string BgColor;
    [JsonPropertyName("gorunur")] public bool Visible = true;
    [JsonPropertyName("arkaplan")] public bool Background;
    [JsonPropertyName("opaklik")] public float Opacity = 1;
    [JsonPropertyName("xf")] public float[] Xf;
    [JsonPropertyName("yazi")] public string Text;
    [JsonPropertyName("yaziFont")] public string TextFont;
    [JsonPropertyName("yaziRenk")] public string TextColor;
    [JsonPropertyName("yaziBoyut")] public float TextSize;
    [JsonPropertyName("kalin")] public bool Bold;
    [JsonPropertyName("egik")] public bool Italic;
    [JsonPropertyName("hiza")] public int Align;
    [JsonPropertyName("obj3d")] public string Obj3D;
    [JsonPropertyName("vec")] public string Vec;

    public LayerMeta ToCurrent() => new()
    {
        Name = Name, File = File, BgColor = BgColor, Visible = Visible, Background = Background, Opacity = Opacity, Xf = Xf,
        Text = Text, TextFont = TextFont, TextColor = TextColor, TextSize = TextSize, Bold = Bold, Italic = Italic, Align = Align,
        Obj3D = Obj3D, Vec = Vec
    };
}
#pragma warning restore CS0649

public static class FileIO
{
    public static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif" };
    /// <summary>Extension of new project files.</summary>
    public const string ProjectExt = ".painter";
    /// <summary>Project files of the old Turkish-only versions (Ressam); still opened, never written by Save As.</summary>
    public const string LegacyProjectExt = ".resim";
    public static readonly string[] ProjectExts = { ProjectExt, LegacyProjectExt };

    static readonly JsonSerializerOptions JO = new() { IncludeFields = true, WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    static readonly JsonSerializerOptions LegacyJO = new() { IncludeFields = true };

    const string DocEntry = "document.json", PreviewEntry = "preview.png";
    static string LayerEntry(int i) => $"layer_{i}.png";
    // legacy (Ressam) zip entry names
    const string LegacyDocEntry = "belge.json", LegacyPreviewEntry = "onizleme.png";

    /// <summary>A project file: .painter, or an old .resim.</summary>
    public static bool IsProject(string p) => ProjectExts.Contains(Path.GetExtension(p ?? "").ToLowerInvariant());
    public static bool IsImage(string p) => ImageExts.Contains(Path.GetExtension(p).ToLowerInvariant());

    public static Doc Open(string path)
    {
        if (IsProject(path)) { var r = LoadProject(path); r.FilePath = path; return r; }
        var bmp = Pix.Load(path) ?? throw new Exception(Loc.T("fileio.open_failed"));
        var d = new Doc(bmp.Width, bmp.Height);
        var L = new Layer { Name = Loc.T("doc.background"), Bmp = bmp, IsBackground = true, BgColor = SKColors.White };
        d.Layers.Add(L); d.Active = L; d.FilePath = path;
        return d;
    }

    // ---------- project file (zip: document.json + one PNG per layer + preview.png) ----------

    public sealed class Snapshot
    {
        public int W, H, Active;
        public SKColor Paper; public bool Transparent;
        public List<(Layer meta, SKBitmap bmp)> Layers = new();
        public SKBitmap Preview;
        public Collage Collage; public int[] CollageLayers;
        public bool OwnsBitmaps;
        public void Dispose() { if (OwnsBitmaps) { foreach (var l in Layers) l.bmp.Dispose(); CollageFile.DisposeCopies(Collage); } Preview?.Dispose(); }
    }

    public static Snapshot Snap(Doc d, bool copy)
    {
        var s = new Snapshot { W = d.W, H = d.H, Active = d.ActiveIndex, OwnsBitmaps = copy, Paper = d.Paper, Transparent = d.Transparent };
        foreach (var L in d.Layers)
        {
            var m = new Layer { Name = L.Name, Xf = L.Xf, Opacity = L.Opacity, Visible = L.Visible, IsBackground = L.IsBackground, BgColor = L.BgColor, Text = L.Text, Obj3D = L.Obj3D, Vec = L.Vec };
            s.Layers.Add((m, copy ? L.Bmp.Copy() : L.Bmp));
        }
        (s.Collage, s.CollageLayers) = CollageFile.Snap(d, copy);
        s.Preview = Render.DocThumb(d, 512);
        return s;
    }

    /// <summary>Writes the project in the current format (whatever the file's extension is).</summary>
    public static void SaveProject(Snapshot s, string path)
    {
        var meta = new ProjectMeta { LiveObjects = true, Width = s.W, Height = s.H, Active = s.Active, Paper = s.Paper.ToString(), Transparent = s.Transparent };
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            for (int i = 0; i < s.Layers.Count; i++)
            {
                var (L, bmp) = s.Layers[i];
                var x = L.Xf;
                meta.Layers.Add(new LayerMeta
                {
                    Name = L.Name, File = LayerEntry(i), Visible = L.Visible, Opacity = L.Opacity, Background = L.IsBackground,
                    BgColor = L.BgColor.ToString(),
                    Xf = new[] { x.ScaleX, x.SkewX, x.TransX, x.SkewY, x.ScaleY, x.TransY, x.Persp0, x.Persp1, x.Persp2 },
                    Text = L.Text?.Text, TextFont = L.Text?.Font, TextSize = L.Text?.Size ?? 0, TextColor = L.Text?.Color.ToString(),
                    Bold = L.Text?.Bold ?? false, Italic = L.Text?.Italic ?? false, Align = L.Text?.Align ?? 0,
                    Obj3D = MetaJson.Save(L.Obj3D), Vec = MetaJson.Save(L.Vec)
                });
                var e = zip.CreateEntry(LayerEntry(i), CompressionLevel.NoCompression);
                using var es = e.Open();
                Pix.SavePng(bmp, es, 3);
            }
            if (s.Preview != null)
            {
                var e = zip.CreateEntry(PreviewEntry, CompressionLevel.NoCompression);
                using var es = e.Open();
                Pix.SavePng(s.Preview, es, 6);
            }
            meta.Collage = CollageFile.Write(s.Collage, s.CollageLayers, zip);
            var je = zip.CreateEntry(DocEntry, CompressionLevel.Optimal);
            using (var js = je.Open()) JsonSerializer.Serialize(js, meta, JO);
        }
        File.Move(tmp, path, true);
    }

    /// <summary>Reads a project: the current format, or an old Ressam .resim (belge.json with Turkish field names).</summary>
    public static Doc LoadProject(string path)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        ProjectMeta meta;
        if (zip.GetEntry(DocEntry) is ZipArchiveEntry de)
            using (var js = de.Open()) meta = JsonSerializer.Deserialize<ProjectMeta>(js, JO);
        else
            using (var js = (zip.GetEntry(LegacyDocEntry) ?? throw new InvalidDataException(Loc.T("fileio.open_failed"))).Open())
                meta = JsonSerializer.Deserialize<LegacyProjectMeta>(js, LegacyJO).ToCurrent();
        var d = new Doc(meta.Width, meta.Height) { Paper = SKColor.TryParse(meta.Paper ?? "", out var pc) ? pc : SKColors.White, Transparent = meta.Transparent };
        foreach (var lm in meta.Layers ?? new())
        {
            SKBitmap bmp = null;
            if (lm.File != null && zip.GetEntry(lm.File) is ZipArchiveEntry le)
                using (var es = le.Open())
                {
                    var ms = new MemoryStream(); es.CopyTo(ms); ms.Position = 0;
                    bmp = Pix.Load(ms);
                }
            bmp ??= Pix.New(meta.Width, meta.Height);
            var x = lm.Xf;
            var L = new Layer
            {
                Name = lm.Name, Bmp = bmp, Visible = lm.Visible, Opacity = lm.Opacity, IsBackground = lm.Background,
                BgColor = SKColor.TryParse(lm.BgColor ?? "", out var c) ? c : SKColors.White,
                Xf = x is { Length: 9 } ? new SKMatrix(x[0], x[1], x[2], x[3], x[4], x[5], x[6], x[7], x[8]) : SKMatrix.Identity
            };
            L.Obj3D = MetaJson.LoadObj(lm.Obj3D); L.Vec = MetaJson.LoadVec(lm.Vec);
            if (lm.Text != null)
                L.Text = new TextInfo(lm.Text, lm.TextFont ?? "Segoe UI", lm.TextSize > 0 ? lm.TextSize : 64,
                    SKColor.TryParse(lm.TextColor ?? "", out var tc) ? tc : SKColors.Black, lm.Bold, lm.Italic, lm.Align);
            d.Layers.Add(L);
        }
        if (d.Layers.Count == 0) d.Layers.Add(new Layer { Name = Loc.F("doc.layer_n", 1), Bmp = Pix.New(d.W, d.H) });
        d.Active = d.Layers[Math.Clamp(meta.Active, 0, d.Layers.Count - 1)];
        CollageFile.Read(meta.Collage, zip, d);
        DocScene.AfterLoad(d, meta.LiveObjects);
        return d;
    }

    /// <summary>The small picture stored in a project file (preview.png, or onizleme.png in old files).</summary>
    public static SKBitmap ReadPreview(string path)
    {
        try
        {
            if (!IsProject(path)) return null;
            using var fs = File.OpenRead(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var e = zip.GetEntry(PreviewEntry) ?? zip.GetEntry(LegacyPreviewEntry);
            if (e == null) return null;
            using var es = e.Open();
            var ms = new MemoryStream(); es.CopyTo(ms); ms.Position = 0;
            return Pix.Load(ms);
        }
        catch { return null; }
    }

    // ---------- export ----------

    public static void Export(Doc d, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        bool opaque = ext is ".jpg" or ".jpeg" or ".jfif" or ".bmp";
        using var bmp = Render.Flatten(d, opaque ? SKColors.White : null);
        var tmp = path + ".tmp" + ext;
        Pix.Save(bmp, tmp, 93);
        File.Move(tmp, path, true);
    }

    // ---------- clipboard ----------

#if MAC
    public static void CopyToClipboard(SKBitmap b) => MacClipboard.Copy(b);
    public static Task<List<(SKBitmap bmp, string name)>> FromClipboardAsync() => MacClipboard.Paste();
#else
    public static Task<List<(SKBitmap bmp, string name)>> FromClipboardAsync() => Task.FromResult(FromClipboard());

    public static void CopyToClipboard(SKBitmap b)
    {
        var data = new DataObject();
        var ms = new MemoryStream();
        Pix.SavePng(b, ms, 1);
        ms.Position = 0;
        data.SetData("PNG", ms, false);
        using (var flat = Pix.New(b.Width, b.Height, SKColors.White))
        {
            using (var c = new SKCanvas(flat)) c.DrawBitmap(b, 0, 0);
            data.SetImage(Pix.ToBitmapSource(flat));
        }
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(data, true); return; }
            catch { Thread.Sleep(40); }
        }
    }

    public static List<(SKBitmap bmp, string name)> FromClipboard()
    {
        var list = new List<(SKBitmap, string)>();
        try
        {
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream ms)
            {
                var b = Pix.Load(ms);
                if (b != null) { list.Add((b, Loc.T("fileio.pasted"))); return list; }
            }
            if (Clipboard.ContainsFileDropList())
            {
                foreach (string f in Clipboard.GetFileDropList())
                    if (IsImage(f) || IsProject(f))
                    {
                        var b = IsProject(f) ? Render.Flatten(LoadProject(f)) : Pix.Load(f);
                        if (b != null) list.Add((b, Path.GetFileNameWithoutExtension(f)));
                    }
                if (list.Count > 0) return list;
            }
            if (Clipboard.ContainsImage())
            {
                var src = Clipboard.GetImage();
                if (src != null)
                {
                    var b = Pix.FromBitmapSource(src);
                    Pix.FixZeroAlpha(b);
                    list.Add((b, Loc.T("fileio.pasted")));
                }
            }
        }
        catch { }
        return list;
    }
#endif
}
