using System.Windows;
using SkiaSharp;

namespace Painter;

public partial class App : Application
{
    static Mutex instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if LOCAL_TESTS
        // on a desktop nobody sees the graphics card shows nothing: draw the window without it
        if (Environment.GetEnvironmentVariable("PAINTER_FRAMES") != null) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
#endif
        // installer: add / remove the Explorer right-click entries (no settings are created or migrated for this)
        if (e.Args.Contains("--unregister")) { ShellReg.Unregister(); Shutdown(); return; }
        // installer: close running copies gently (unsaved work goes to the recovery file)
        if (e.Args.Contains("--quit")) { AppQuit.QuitOthers(); Shutdown(); return; }
        if (e.Args.Contains("--register")) { Loc.Init(null); ShellReg.Register(); Shutdown(); return; }

        AppPaths.Migrate();
        var settings = Settings.Load();
        if (string.IsNullOrEmpty(settings.Language)) { settings.Language = Loc.SystemLanguage(); settings.SaveLanguage(); }
        Loc.Init(Environment.GetEnvironmentVariable("PAINTER_LANG") is string forced && forced.Length > 0 ? forced : settings.Language);
        // lets the installer see that Painter is running (Inno Setup AppMutex)
        instanceMutex = new Mutex(false, AppPaths.AppId);

#if LOCAL_TESTS
        if (TestCli.Handle(this, e.Args)) return;
#endif

        // right-click → "Resize with Painter": small batch resize window
        if (e.Args.Contains("--resize"))
        {
            var files = e.Args.Where(a => !a.StartsWith("--")).ToList();
            if (BatchInbox.HandOff(files)) { Shutdown(); return; }
            Theme.Apply(Theme.Find(settings.Theme));
            var rw = new ResizeWindow(files);
            var cts = new CancellationTokenSource();
            BatchInbox.Listen(more => rw.Dispatcher.BeginInvoke(() => { rw.AddFiles(more); if (rw.WindowState == WindowState.Minimized) rw.WindowState = WindowState.Normal; rw.Activate(); }), cts.Token);
            rw.Closed += (s, ev) => cts.Cancel();
            MainWindow = rw;
            rw.Show();
#if LOCAL_TESTS
            TestCli.AfterResizeWindow(rw);
#endif
            return;
        }

        string test = null, outDir = null, open = null;
        foreach (var a in e.Args)
        {
            if (a.StartsWith("--test=")) test = a[7..];
            else if (a.StartsWith("--out=")) outDir = a[6..].Trim('"');
            else if (!a.StartsWith("--")) open = a;
        }
#if !LOCAL_TESTS
        test = null;
#endif
        DispatcherUnhandledException += (s, ex) =>
        {
            try { Directory.CreateDirectory(AppPaths.Local); File.AppendAllText(Path.Combine(AppPaths.Local, "error.log"), DateTime.Now + "  " + ex.Exception + "\n\n"); } catch { }
            if (MainWindow is MainWindow mw && !mw.TestMode) { mw.Toast(Loc.F("app.error", ex.Exception.Message), seconds: 5); ex.Handled = true; }
        };
        if (test != null) Settings.NoSave = true;
        Theme.Apply(Theme.Find(test != null && Environment.GetEnvironmentVariable("PAINTER_THEME") is string tt ? tt : settings.Theme));
        ModelStore.CleanPartials();
        var w = new MainWindow();
        if (test != null) { w.TestMode = true; w.WindowState = WindowState.Normal; w.Width = 1440; w.Height = 900; w.Left = 20; w.Top = 20; }
#if LOCAL_TESTS
        // tests in the background: the window works outside the screen and never takes the keyboard
        if (test != null && Environment.GetEnvironmentVariable("PAINTER_OFFSCREEN") == "1") { w.Left = -6000; w.ShowActivated = false; w.ShowInTaskbar = false; }
#endif
        MainWindow = w;
#if LOCAL_TESTS
        HiddenInput.Attach(w);
#endif
        w.Show();
        if (open != null && File.Exists(open)) _ = w.OpenPath(open);
#if LOCAL_TESTS
        if (test != null) TestRunner.Run(w, test, outDir ?? Path.GetTempPath());
#endif
    }
}
