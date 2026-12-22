using System.Windows;
using System.Windows.Media;
using SkiaSharp;

namespace Painter;

/// <summary>App color themes. Colors are put into the Application resources under the key "C.Name" (DynamicResource).</summary>
public sealed class Theme
{
    public string Id;
    /// <summary>Shown name (settings menu), looked up in the current language.</summary>
    public string Name => Loc.T("theme." + Id);
    public bool Dark;
    public Dictionary<string, string> C = new();

    public static readonly Theme[] All =
    {
        // Paint 3D layout: dark top strip, frosted second row, light panel, neutral background in the middle
        new() { Id = "classic", C = new()
        {
            ["Top"] = "#262A33", ["TopInk"] = "#EEF0F4", ["TopHover"] = "#363B46", ["Sub2"] = "#F4F5F7",
            ["Bar"] = "#F4F5F7", ["Panel"] = "#ECEEF1", ["Area"] = "#C4C8CF", ["Ink"] = "#1E2128", ["Sub"] = "#5F6570",
            ["Line"] = "#D5D8DE", ["Hover"] = "#E1E4E9", ["Press"] = "#D3D7DE", ["Accent"] = "#3F5BF6", ["Accent2"] = "#7B4DF2", ["OnAccent"] = "#FFFFFF",
            ["Tint"] = "#DDE3FD", ["Field"] = "#FFFFFF", ["FieldLine"] = "#CBD0D8", ["Btn"] = "#E1E4E9", ["Track"] = "#C9CED6",
            ["Card"] = "#F7F8FA", ["Icon"] = "#2E333D", ["Thumb"] = "#FFFFFF"
        }},
        new() { Id = "night", Dark = true, C = new()
        {
            ["Top"] = "#14161B", ["TopInk"] = "#E7E9EE", ["TopHover"] = "#262A33", ["Sub2"] = "#262A33",
            ["Bar"] = "#262A33", ["Panel"] = "#21242C", ["Area"] = "#3A3E47", ["Ink"] = "#E7E9EE", ["Sub"] = "#959BA8",
            ["Line"] = "#343844", ["Hover"] = "#2F333D", ["Press"] = "#393E4A", ["Accent"] = "#6E8DFF", ["Accent2"] = "#A06BFF", ["OnAccent"] = "#FFFFFF",
            ["Tint"] = "#2E3959", ["Field"] = "#1A1D24", ["FieldLine"] = "#3A3F4C", ["Btn"] = "#2D313B", ["Track"] = "#3A3F4C",
            ["Card"] = "#2A2E38", ["Icon"] = "#C9CDD6", ["Thumb"] = "#E7E9EE"
        }},
        new() { Id = "sand", C = new()
        {
            ["Top"] = "#3A332B", ["TopInk"] = "#F6EFE4", ["TopHover"] = "#4B4237", ["Sub2"] = "#F6F0E7",
            ["Bar"] = "#F6F0E7", ["Panel"] = "#F1E9DD", ["Area"] = "#CFC3B2", ["Ink"] = "#2E2A25", ["Sub"] = "#7A6E60",
            ["Line"] = "#E0D3BF", ["Hover"] = "#E9DECD", ["Press"] = "#DFD1BB", ["Accent"] = "#C2603A", ["Accent2"] = "#E39A3B", ["OnAccent"] = "#FFFFFF",
            ["Tint"] = "#F2D6C6", ["Field"] = "#FFFCF7", ["FieldLine"] = "#D7C9B4", ["Btn"] = "#E9DECD", ["Track"] = "#DCCEB8",
            ["Card"] = "#FBF7F1", ["Icon"] = "#4A443C", ["Thumb"] = "#FFFFFF"
        }},
        new() { Id = "sage", C = new()
        {
            ["Top"] = "#26332C", ["TopInk"] = "#EAF2EC", ["TopHover"] = "#34443B", ["Sub2"] = "#EEF3EF",
            ["Bar"] = "#EEF3EF", ["Panel"] = "#E6EDE7", ["Area"] = "#BAC8BD", ["Ink"] = "#1F2A24", ["Sub"] = "#5D6E63",
            ["Line"] = "#CAD7CD", ["Hover"] = "#D7E2D9", ["Press"] = "#C9D6CC", ["Accent"] = "#2E7D5B", ["Accent2"] = "#3FA07A", ["OnAccent"] = "#FFFFFF",
            ["Tint"] = "#C9E3D5", ["Field"] = "#FAFCFA", ["FieldLine"] = "#C2D0C5", ["Btn"] = "#D7E2D9", ["Track"] = "#C5D3C9",
            ["Card"] = "#F5F8F5", ["Icon"] = "#34423A", ["Thumb"] = "#FFFFFF"
        }},
        new() { Id = "sky", C = new()
        {
            ["Top"] = "#222C3B", ["TopInk"] = "#EAF0F9", ["TopHover"] = "#313D50", ["Sub2"] = "#EDF1F7",
            ["Bar"] = "#EDF1F7", ["Panel"] = "#E5EAF3", ["Area"] = "#BCC6D6", ["Ink"] = "#1E2430", ["Sub"] = "#5C6578",
            ["Line"] = "#C9D1DF", ["Hover"] = "#D6DDE9", ["Press"] = "#C7D0DE", ["Accent"] = "#3A6ED6", ["Accent2"] = "#6A4FE0", ["OnAccent"] = "#FFFFFF",
            ["Tint"] = "#CCDAF4", ["Field"] = "#FAFBFD", ["FieldLine"] = "#C5CEDD", ["Btn"] = "#D6DDE9", ["Track"] = "#C3CDDC",
            ["Card"] = "#F6F8FB", ["Icon"] = "#333B4A", ["Thumb"] = "#FFFFFF"
        }},
    };

    public static Theme Current { get; private set; } = All[0];
    public static event Action Changed;

    /// <summary>Legacy (Ressam) theme ids, still found in old settings.</summary>
    static readonly Dictionary<string, string> LegacyIds = new() { ["klasik"] = "classic", ["gece"] = "night", ["kum"] = "sand", ["adacayi"] = "sage", ["gok"] = "sky" };

    /// <summary>Theme by id (old Turkish ids are accepted too); unknown ids give the first theme.</summary>
    public static Theme Find(string id)
    {
        if (id != null && LegacyIds.TryGetValue(id, out var nid)) id = nid;
        return All.FirstOrDefault(t => t.Id == id) ?? All[0];
    }

    public static void Apply(Theme t)
    {
        Current = t;
        var res = Application.Current.Resources;
#if MAC
        var colors = MacColors.Readable(t); // the same colors; a few move a little until text on them can be read
#else
        var colors = t.C;
#endif
        foreach (var (k, hex) in colors)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            res["C." + k] = b;
        }
        res["C.AccentGrad"] = U.Grad((Color)ColorConverter.ConvertFromString(colors["Accent"]), (Color)ColorConverter.ConvertFromString(colors.GetValueOrDefault("Accent2", colors["Accent"])), 35);
        Changed?.Invoke();
    }

    public SKColor Sk(string key) => SKColor.Parse(C[key]);
    public Brush B(string key) => (Brush)Application.Current.Resources["C." + key];
}
