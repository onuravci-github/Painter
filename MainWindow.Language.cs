using System.Diagnostics;

namespace Painter;

public partial class MainWindow
{
    /// <summary>Language choice from the settings menu: saved, then the app offers to restart.</summary>
    public async void ChangeLanguage(string lang)
    {
        if (lang == Loc.Lang && lang == Settings.Language) return;
        Settings.Language = lang;
        Settings.SaveLanguage();
        // the question is shown in the newly chosen language
        Loc.Init(lang);
        // right-click menu labels follow the language too (only if Painter registered them before)
#if !MAC
        if (ShellReg.IsRegistered()) ShellReg.Register();
#endif
        string title = Loc.T("settings.restart_title"), msg = Loc.T("settings.restart_msg"), now = Loc.T("settings.restart_now"), later = Loc.T("settings.restart_later");
        int r = await Ask(title, msg, now, later);
        if (r != 0) return;
        if (!await ConfirmDiscard()) return;
#if MAC
        while (Resizing) await Task.Delay(300);
#endif
        try
        {
#if MAC
            MacNative.StartAgain();
#else
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
#endif
        }
        catch { }
        closingConfirmed = true;
        Close();
        if (IsVisible) closingConfirmed = false;
    }
}
