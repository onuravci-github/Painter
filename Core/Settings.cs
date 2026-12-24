using System.Text.Json;

namespace Painter;

public sealed class Settings
{
    public List<string> Recent = new();
    public Dictionary<string, float> Sizes = new();
    public Dictionary<string, float> Opacities = new();
    public string Color = "#FF1D1D1F";
    public string Color2 = "#FFFFFFFF";
    public List<string> Custom = new();
    public string Brush = nameof(BrushKind.Brush);
#if MAC
    public double WinX = double.NaN, WinY = double.NaN, WinW = 1280, WinH = 800;
    public bool WinMax = false;
#else
    public double WinX = double.NaN, WinY = double.NaN, WinW = 1440, WinH = 900;
    public bool WinMax = true;
#endif
    public float FillTol = 0.25f;
    public bool FillAll = true;
    public bool Resample = true;
    /// <summary>3D view: distance between the spread-out layers (0: all of them on the canvas).</summary>
    public float LayerGap3D = 0f;
    public int NewW = 1920, NewH = 1080;
    public string NewBg = "white";
    public string Theme = "night";
    public float WandTol = 0.2f;
    public bool WandAll = true;
    public string Font = TextRender.Fonts[0];
    public float FontSize = 64;
    public bool Bold, Italic;
    public int Align;
    public string Shape = nameof(ShapeKind.Rectangle);
    public bool ShapeFill = true;
    public bool ShapeStroke = false;
    public bool Magnet = true;
#if MAC
    public double UiScale = 1; // Mac screens are given in larger points already
#else
    public double UiScale = 1.15;
#endif
    public float LightX = Obj3DInfo.DefLX, LightY = Obj3DInfo.DefLY;
    public bool Grid = false;
    public int GridSize = 50;
    public float ShapeWidth = 8;
    // batch resize panel (last used values)
    public bool RzPercentMode = false;
    public float RzPercent = 50;
    public int RzW = 1920, RzH = 0;
    public int RzFit = 0;
    public bool RzShrink = true;
    public string RzFormat = "same";
    public int RzQuality = 90;
    public bool RzOverwrite = false;
    public string RzPad = "#FFFFFFFF";

    /// <summary>Interface language: "en" or "tr" (empty = follow Windows on first start).</summary>
    public string Language = "";
    /// <summary>Desktop notifications when something finishes while Painter is in the background.</summary>
    public bool Notifications = true;
    /// <summary>New shapes, lines and 3D objects go on a layer of their own (false = onto the selected layer).</summary>
    public bool ObjectsOnNewLayer = false;
    /// <summary>Daily check for a new version (installed copies only).</summary>
    public bool CheckForUpdatesAutomatically = true;
    public DateTime LastUpdateCheckUtc = DateTime.MinValue;
    /// <summary>"Skip this version" in the update notice.</summary>
    public string SkippedVersion = "";
    /// <summary>Folder and format of the last picture export (Save PNG/JPG…, Quick save).</summary>
    public string LastExportDir = "";
    public string LastExportExt = ".png";

    public static string Dir => AppPaths.Data;
    public static string RecoveryDir => AppPaths.Recovery;
    static string FilePath => AppPaths.SettingsFile;
    static readonly JsonSerializerOptions JO = new() { IncludeFields = true, WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    public static bool NoSave;

    public static Settings Load()
    {
        AppPaths.Migrate();
        return ReadDisk() ?? new Settings();
    }

    /// <summary>settings.json as on disk (legacy values mapped to the current ones), or null.</summary>
    static Settings ReadDisk()
    {
        try { if (File.Exists(FilePath) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), JO) is Settings s) { s.MigrateLegacy(); return s; } }
        catch { }
        return null;
    }

    // ---------- legacy (Ressam) values: the Turkish-only versions stored Turkish names ----------

    /// <summary>Legacy BrushKind names (also the keys of Sizes / Opacities).</summary>
    static readonly Dictionary<string, string> LegacyBrush = new()
    {
        ["Kalem"] = "Pencil", ["Firca"] = "Brush", ["Isaret"] = "Marker", ["Sprey"] = "Airbrush", ["Silgi"] = "Eraser",
        ["Kaligrafi"] = "Ink", ["Yagli"] = "WetPaint", ["Sulu"] = "Watercolor",
        // Painter up to 0.0.4
        ["Spray"] = "Airbrush", ["Calligraphy"] = "Ink", ["Oil"] = "WetPaint",
    };
    /// <summary>Legacy ShapeKind names.</summary>
    static readonly Dictionary<string, string> LegacyShape = new()
    {
        ["Dikdortgen"] = "Rectangle", ["Elips"] = "Ellipse", ["Ucgen"] = "Triangle", ["Yildiz"] = "Star", ["Cizgi"] = "Line", ["Ok"] = "Arrow",
    };
    /// <summary>Legacy new-image background values.</summary>
    static readonly Dictionary<string, string> LegacyNewBg = new() { ["beyaz"] = "white", ["seffaf"] = "transparent", ["siyah"] = "black" };
    /// <summary>Legacy batch resize output format ("same as the source").</summary>
    static readonly Dictionary<string, string> LegacyRzFormat = new() { ["ayni"] = "same" };

    static string Map(Dictionary<string, string> legacy, string v) => v != null && legacy.TryGetValue(v, out var n) ? n : v;

    static Dictionary<string, float> MapKeys(Dictionary<string, float> d)
    {
        if (d == null) return new();
        var r = new Dictionary<string, float>();
        foreach (var (k, v) in d) if (!legacy(k)) r[k] = v;
        foreach (var (k, v) in d) if (legacy(k)) r.TryAdd(LegacyBrush[k], v);   // a new-style key wins over its legacy twin
        return r;
        static bool legacy(string k) => LegacyBrush.ContainsKey(k);
    }

    /// <summary>Maps values written by the old Turkish-only versions to the current English ones.</summary>
    void MigrateLegacy()
    {
        Brush = Map(LegacyBrush, Brush);
        Sizes = MapKeys(Sizes);
        Opacities = MapKeys(Opacities);
        Shape = Map(LegacyShape, Shape);
        Theme = Painter.Theme.Find(Theme).Id;
        NewBg = Map(LegacyNewBg, NewBg);
        RzFormat = Map(LegacyRzFormat, RzFormat);
        Recent ??= new(); Custom ??= new();
    }

    /// <summary>Editor save: the resize window's (separate process) Rz* values stay as on disk.</summary>
    public void Save()
    {
        if (NoSave) return;
        if (ReadDisk() is Settings disk) CopyRz(disk, this);
        Write();
    }

    /// <summary>Resize window save: only the Rz* values are written; the editor's settings stay as on disk.</summary>
    public void SaveRz()
    {
        if (NoSave) return;
        var cur = Load();
        CopyRz(this, cur);
        cur.Write();
    }

    /// <summary>Saves only the language choice (other settings stay as on disk).</summary>
    public void SaveLanguage()
    {
        if (NoSave) return;
        var cur = Load();
        cur.Language = Language;
        cur.Write();
    }

    void Write()
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JO)); } catch { }
    }

    static void CopyRz(Settings a, Settings b)
    {
        b.RzPercentMode = a.RzPercentMode; b.RzPercent = a.RzPercent; b.RzW = a.RzW; b.RzH = a.RzH; b.RzFit = a.RzFit;
        b.RzShrink = a.RzShrink; b.RzFormat = a.RzFormat; b.RzQuality = a.RzQuality; b.RzOverwrite = a.RzOverwrite; b.RzPad = a.RzPad;
    }

    public float Size(BrushKind k) => Sizes.TryGetValue(k.ToString(), out var v) ? v : BrushDefs.DefSize(k);
    public float Opacity(BrushKind k) => Opacities.TryGetValue(k.ToString(), out var v) ? v : BrushDefs.DefOpacity(k);

    public void AddRecent(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, path);
        if (Recent.Count > 16) Recent.RemoveRange(16, Recent.Count - 16);
        Save();
    }
}
