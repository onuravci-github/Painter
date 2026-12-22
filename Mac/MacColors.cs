namespace Painter;

/// <summary>
/// Contrast on the Mac (_Brand\MAC-UI.md): 4.5:1 for normal text, 3:1 for bold text and signs, measured on the surface it stands on.
/// The themes stay as they are; only a color that misses its value moves, no further than needed.
/// </summary>
static class MacColors
{
    public static Dictionary<string, string> Readable(Theme t)
    {
        var c = new Dictionary<string, string>(t.C);
        string far = t.Dark ? "#FFFFFF" : "#000000";
        c["Sub"] = Until(c["Sub"], far, 4.5, c["Panel"], c["Card"], c["Btn"], c["Tint"], c["Hover"], c["Sub2"]);
        c["AccentInk"] = Until(c["Accent"], far, 4.5, c["Tint"], c["Hover"]);   // accent-colored text on its own tint
        c["AccentBtn"] = Darker(c["Accent"], 4.5, c["OnAccent"]);               // under the white text of the main button
        c["Accent2"] = Darker(c["Accent2"], 3, c["OnAccent"]);                  // end of the gradient under bold white text
        return c;
    }

    static string Until(string from, string to, double ratio, params string[] on)
    {
        for (int i = 0; i <= 50; i++) { var m = Mix(from, to, i / 50.0); if (on.All(b => Contrast(m, b) >= ratio)) return m; }
        return to;
    }

    /// <summary>The same hue and strength, only darker (mixing with black would turn it grey).</summary>
    static string Darker(string from, double ratio, string text)
    {
        var h = Color.Parse(from).ToHsl();
        for (double l = h.L; l > 0; l -= 0.01) { var c = new Avalonia.Media.HslColor(1, h.H, h.S, l).ToRgb(); var m = $"#{c.R:X2}{c.G:X2}{c.B:X2}"; if (Contrast(text, m) >= ratio) return m; }
        return "#000000";
    }

    static string Mix(string a, string b, double t) { var (x, y) = (Color.Parse(a), Color.Parse(b)); byte M(byte p, byte q) => (byte)Math.Round(p + (q - p) * t); return $"#{M(x.R, y.R):X2}{M(x.G, y.G):X2}{M(x.B, y.B):X2}"; }

    public static double Contrast(string a, string b)
    {
        static double L(string h) { var c = Color.Parse(h); static double P(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); } return 0.2126 * P(c.R) + 0.7152 * P(c.G) + 0.0722 * P(c.B); }
        double p = L(a), q = L(b); return (Math.Max(p, q) + 0.05) / (Math.Min(p, q) + 0.05);
    }
}
