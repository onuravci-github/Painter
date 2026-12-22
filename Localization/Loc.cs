using System.Globalization;
using System.Reflection;
#if !MAC
using System.Windows.Markup;
#endif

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
        var d = ReadFile(lang, new Dictionary<string, string>(StringComparer.Ordinal));
#if MAC
        ReadFile("mac." + lang, d);
#endif
        return d;
    }

    static Dictionary<string, string> ReadFile(string name, Dictionary<string, string> d)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Painter.Strings.Strings.{name}.txt");
        if (s == null) return d;
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        string line;
        while ((line = r.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int i = line.IndexOf('=');
            if (i <= 0) continue;
            d[line[..i].Trim()] = Keys(line[(i + 1)..].Replace("\\n", "\n").Replace("\\t", "\t"));
        }
        return d;
    }

#if MAC
    /// <summary>Shortcuts in a text the way a Mac writes them: Ctrl+Shift+S → ⇧⌘S, Alt → ⌥.</summary>
    public static string Keys(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = s.Replace("(Delete)", "(⌫)").Replace("(Enter)", "(Return)");
        if (!(s.Contains("Ctrl") || s.Contains("Alt") || s.Contains("Shift"))) return s;
        static string R(string t, string p, string to) => System.Text.RegularExpressions.Regex.Replace(t, p, to);
        s = R(s, @"\bCtrl\+Shift\+(?=[A-Z0-9]\b)", "⇧⌘");
        s = R(s, @"\bCtrl\+(?=[A-Z0-9]\b)", "⌘");
        s = R(s, @"\bCtrl (?=[−+])", "⌘");
        s = R(s, @"\bCtrl\+", "⌘ + "); s = R(s, @"\bCtrl\b", "⌘");
        s = R(s, @"\bAlt\+", "⌥ + "); s = R(s, @"\bAlt\b(?!\S*[a-zçğıöşü])", "⌥");
        s = R(s, @"\bShift\+", "⇧ + "); return R(s, @"\bShift\b", "⇧");
    }
#else
    /// <summary>Shortcuts are written the Windows way; the Mac version turns them into its own signs.</summary>
    public static string Keys(string s) => s;
#endif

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
#if MAC
public sealed class TExtension
#else
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
#endif
{
    public string Key { get; set; }
    public TExtension() { }
    public TExtension(string key) { Key = key; }
#if MAC
    public object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
#else
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
#endif
}
