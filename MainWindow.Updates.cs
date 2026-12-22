using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Creaps.Updates;

namespace Painter;

/// <summary>
/// Updates from GitHub Releases (the Creaps Installer downloads and installs them). Only for an installed copy:
/// a dev build (no CreapsSetup.exe next to the exe) never checks and hides the button.
/// Automatic check: a few seconds after start, at most once a day, setting "automatically" (on by default).
/// </summary>
public partial class MainWindow
{
    InstalledApp installed;
    bool updateChecking;

    /// <summary>True for an installed copy (the settings menu shows "Check for updates").</summary>
    public bool CanCheckUpdates => installed != null;
    public string AppVersion => installed?.Version ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.1";

    void InitUpdates()
    {
#if MAC
        installed = MacUpdate.Installed();
#else
        installed = UpdateCheck.FindInstalled(AppContext.BaseDirectory);
#endif
#if LOCAL_TESTS
        // tests point the check at a local fake GitHub server
        var api = Environment.GetEnvironmentVariable("CREAPS_GITHUB_API");
        if (!string.IsNullOrEmpty(api)) { UpdateCheck.ApiBase = api; UpdateCheck.DownloadBase = api; }
#endif
        if (installed == null || TestMode) return;
#if MAC
        if (MacUpdate.TakeFailed() is var (missed, why))
        {
            // not offered by itself again: it would only fail the same way
            LogUpdate("update to " + missed + " did not arrive: " + why);
            Settings.SkippedVersion = missed; Settings.Save();
            _ = OfferUpdatePage("mac.update.failed", why);
        }
#endif
        if (!UpdateCheck.ShouldCheckAutomatically(Settings.LastUpdateCheckUtc, Settings.CheckForUpdatesAutomatically)) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        t.Tick += async (s, e) => { t.Stop(); await CheckForUpdates(false); };
        t.Start();
    }

    /// <summary>manual = the "Check for updates" button: always checks and always answers.</summary>
    public async Task CheckForUpdates(bool manual)
    {
#if MAC
        if (installed == null && manual) { Toast(Loc.T("mac.update.move"), seconds: 6); return; }
#endif
        if (installed == null || updateChecking) return;
        updateChecking = true;
        UpdateInfo info;
        try
        {
            if (manual) Busy(Loc.T("update.checking"));
#if MAC
            info = await Task.Run(() => MacUpdate.CheckLatest(installed));
#else
            info = await Task.Run(() => UpdateCheck.CheckLatest(installed));
#endif
        }
        catch (Exception ex) { info = new UpdateInfo { Status = UpdateStatus.Failed, Message = ex.Message }; }
        finally { if (manual) Busy(null); updateChecking = false; }
        Settings.LastUpdateCheckUtc = DateTime.UtcNow;
        Settings.Save();
        LogUpdate($"{(manual ? "manual" : "auto")} check: {info.Status} {info.Version} {info.Message}");
        switch (info.Status)
        {
            case UpdateStatus.Available:
                if (manual || info.Version != Settings.SkippedVersion) ShowUpdateNotice(info, manual);
                break;
            case UpdateStatus.UpToDate:
                if (manual) Toast(Loc.F("update.up_to_date", AppVersion), seconds: 4);
                break;
            default:
                if (manual) Toast(Loc.T("update.failed"), seconds: 5);
                break;
        }
    }

    internal PaintNotice ShowUpdateNotice(UpdateInfo info, bool manual)
    {
        var d = new NoticeData
        {
            Title = Loc.F("update.ready_title", AppPaths.AppName, info.Version),
            Body = Loc.F("update.ready_body", AppVersion),
            Notes = CleanNotes(info.Notes(Loc.Lang)),
            ThumbIsIcon = true,
            Important = manual,
            Seconds = 30,
            Click = BringToFront,
            Actions =
            {
                (Loc.T("update.update"), () => StartUpdate(info), true),
                (Loc.T("update.later"), null, false),
                (Loc.T("update.skip"), () => { Settings.SkippedVersion = info.Version; Settings.Save(); }, false),
            }
        };
        var n = PaintNotice.Show(d, force: manual);
#if LOCAL_TESTS && !MAC
        // end-to-end test: PAINTER_UPDATE_TEST=<folder> saves the notice at 100% / 150%, makes the document dirty
        // (so --quit must write the recovery file) and presses "Update"
        if (n != null && Environment.GetEnvironmentVariable("PAINTER_UPDATE_TEST") is string dir && dir.Length > 0)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (s, e) =>
            {
                t.Stop(); n.Hold();
                Directory.CreateDirectory(dir);
                n.SaveImage(Path.Combine(dir, $"update-{Loc.Lang}-100.png"), 1.0);
                n.SaveImage(Path.Combine(dir, $"update-{Loc.Lang}-150.png"), 1.5);
                DocOps.AddLayer(Doc);
                LogUpdate("test: dirty=" + Doc.Dirty);
                if (Environment.GetEnvironmentVariable("PAINTER_UPDATE_ACCEPT") == "1") { n.Dismiss(); StartUpdate(info); }
            };
            t.Start();
        }
#endif
        return n;
    }

#if MAC
    /// <summary>Downloads with the "working" sign, then closes like the Windows updater does: unsaved work goes to the recovery file.</summary>
    async void StartUpdate(UpdateInfo info)
    {
        if (updateChecking) return;
        if (Resizing) { Toast(Loc.T("mac.update.resizing"), seconds: 5); return; }
        if (!MacUpdate.CanReplace(installed)) { await OfferUpdatePage("mac.update.norights", null); return; }
        updateChecking = true;
        LogUpdate("update to " + info.Version);
        Busy(Loc.F("mac.update.installing", info.Version));
        var why = await MacUpdate.Install(installed, info);
        while (Resizing) await Task.Delay(300); // started meanwhile: finish the pictures first (the swap waits up to 10 minutes)
        Busy(null); updateChecking = false;
        if (why == null) { QuitForInstaller(); return; }
        LogUpdate("update failed: " + why);
        await OfferUpdatePage("mac.update.failed", why);
    }

    async Task OfferUpdatePage(string text, string why)
    {
        while (ModalOpen) await Task.Delay(500);
        if (await Ask(Loc.T("mac.update.failed_title"), Loc.T(text) + (string.IsNullOrEmpty(why) ? "" : "\n\n" + why), Loc.T("mac.update.page"), Loc.T("update.later")) == 0) MacNative.Open(MacUpdate.Page);
    }
#else
    void StartUpdate(UpdateInfo info)
    {
        LogUpdate("update to " + info.Version);
        if (!UpdateCheck.LaunchUpdate(installed, info.Version, true)) Toast(Loc.T("update.failed"), seconds: 5);
    }
#endif

    /// <summary>Release notes as plain lines: no markdown headings, emphasis or link syntax.</summary>
    static string CleanNotes(string md)
    {
        if (string.IsNullOrWhiteSpace(md)) return null;
        var lines = md.Replace("\r", "").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("#"))
            .Select(l => Regex.Replace(l, @"^[-*+]\s+", "• "))
            .Select(l => Regex.Replace(l, @"\*\*|__|`", ""))
            .Select(l => Regex.Replace(l, @"\[([^\]]+)\]\([^)]+\)", "$1"));
        var text = string.Join("\n", lines);
        return text.Length > 600 ? text[..600].TrimEnd() + "…" : text;
    }

    static void LogUpdate(string line)
    {
        try { Directory.CreateDirectory(AppPaths.Local); File.AppendAllText(Path.Combine(AppPaths.Local, "update.log"), DateTime.Now.ToString("s") + "  " + line + Environment.NewLine); } catch { }
    }
}
