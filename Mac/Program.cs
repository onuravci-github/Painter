using Avalonia;

namespace Painter;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var settings = Settings.Load();
        if (string.IsNullOrEmpty(settings.Language)) { settings.Language = Loc.SystemLanguage(); settings.SaveLanguage(); }
        Loc.Init(Environment.GetEnvironmentVariable("PAINTER_LANG") is string forced && forced.Length > 0 ? forced : settings.Language);
#if LOCAL_TESTS
        if (MacTests.TryRun(args, out int code)) return code;
#endif
        return Build().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect();
}
