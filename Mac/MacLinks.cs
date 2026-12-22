using System.Text;

namespace Creaps.Updates;

/// <summary>Creaps Hub, feedback mail and the coffee button on the Mac (Windows: Core\CreapsLinks.cs).</summary>
public static class CreapsLinks
{
    public const string FeedbackAddress = "creapsgame@gmail.com";
    public static readonly bool CoffeeEnabled = false;
    public static readonly string CoffeeUrl = "";

    static string Hub => new[] { "/Applications/Creaps Hub.app", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "Creaps Hub.app") }.FirstOrDefault(Directory.Exists);
    public static bool HubInstalled => OperatingSystem.IsMacOS() && Hub != null;
    public static bool OpenHub() => Hub is string h && Painter.MacNative.Open(h);

    /// <summary>A mail draft with sections to fill in and the app / macOS version. Nothing personal is added.</summary>
    public static string FeedbackMailto(string app, string version, bool tr)
    {
        string line = "──────────────────────", os = "macOS " + Environment.OSVersion.Version.ToString(3) + " (" + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture + ")";
        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append("\r\n");
        if (tr)
        {
            L("Merhaba Creaps,"); L(); L(app + " hakkında yazıyorum."); L(); L("Konu:  [ Öneri  /  Hata  /  Soru  /  Diğer ]"); L(); L("Ne oldu ya da ne istiyorum:"); L(); L(); L();
            L("(Hataysa) nasıl tekrar oluyor:"); L("1. "); L("2. "); L("3. "); L(); L("Ekran görüntüsü varsa bu maile ekleyebilirsin."); L();
            L(line); L("Uygulama:  " + app + " " + version); L("Sistem:    " + os); L("Dil:       Türkçe"); L(line); L(); L("Teşekkürler!");
        }
        else
        {
            L("Hi Creaps,"); L(); L("I'm writing about " + app + "."); L(); L("Type:  [ Idea  /  Bug  /  Question  /  Other ]"); L(); L("What happened, or what I'd like:"); L(); L(); L();
            L("(If it's a bug) how to make it happen again:"); L("1. "); L("2. "); L("3. "); L(); L("Feel free to attach a screenshot."); L();
            L(line); L("App:       " + app + " " + version); L("System:    " + os); L("Language:  English"); L(line); L(); L("Thanks!");
        }
        return "mailto:" + FeedbackAddress + "?subject=" + Uri.EscapeDataString(app + " " + version + " (Mac) · " + (tr ? "Geri bildirim" : "Feedback")) + "&body=" + Uri.EscapeDataString(sb.ToString());
    }

    public static bool OpenUrl(string url) => Painter.MacNative.Open(url);
}
