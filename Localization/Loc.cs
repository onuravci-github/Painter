using System.Globalization;
using System.Reflection;
using System.Windows.Markup;

namespace Painter;

/// <summary>
/// Interface text in English and Turkish.
/// Strings live in Localization\Strings.en.txt / Strings.tr.txt (embedded): UTF-8, "key=value" per line,
/// "\n" = new line, lines starting with # are comments. Missing Turkish keys fall back to English, then to the key.
/// </summary>
public static class Loc
{
    public static readonly string[] Languages = { "en", "tr" };
    public static string Lang { get; private set; } = "en";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static bool IsTr => Lang == "tr";

    static Dictionary<string, string> en = new(), cur = new();
    static bool loaded;

    /// <summary>"en", "tr", or empty/null = Turkish if Windows is Turkish, otherwise English.</summary>
    public static void Init(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) lang = SystemLanguage();
        lang = lang == "tr" ? "tr" : "en";
        Lang = lang;
        Culture = CultureInfo.GetCultureInfo(lang == "tr" ? "tr-TR" : "en-US");
        en = Read("en");
        cur = lang == "en" ? en : Read(lang);
        loaded = true;
    }

    public static string SystemLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" || CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en";

    static Dictionary<string, string> Read(string lang)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Painter.Strings.Strings.{lang}.txt");
        if (s == null) return d;
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        string line;
        while ((line = r.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int i = line.IndexOf('=');
            if (i <= 0) continue;
            d[line[..i].Trim()] = line[(i + 1)..].Replace("\\n", "\n").Replace("\\t", "\t");
        }
        return d;
    }

    /// <summary>Text for a key in the current language.</summary>
    public static string T(string key)
    {
        if (!loaded) Init(null);
        if (cur.TryGetValue(key, out var v)) return v;
        if (en.TryGetValue(key, out v)) return v;
        return key;
    }

    /// <summary>Formatted text: string.Format with the current culture.</summary>
    public static string F(string key, params object[] args)
    {
        try { return string.Format(Culture, T(key), args); }
        catch (FormatException) { return T(key); }
    }

    /// <summary>Upper/lower case with the selected language's rules (Turkish dotted/dotless i).</summary>
    public static string Upper(string s) => s?.ToUpper(Culture);
    public static string Lower(string s) => s?.ToLower(Culture);

    /// <summary>All keys of a language file (tests).</summary>
    public static IReadOnlyDictionary<string, string> Table(string lang) => Read(lang);
}

/// <summary>XAML: Text="{l:T key}" (xmlns:l="clr-namespace:Painter").</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public string Key { get; set; }
    public TExtension() { }
    public TExtension(string key) { Key = key; }
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
