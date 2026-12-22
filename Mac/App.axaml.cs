using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Painter;

public partial class App : Avalonia.Application
{
    static MainWindow main;
    public static MainWindow Main => main;
    /// <summary>The main window; before it exists (or in tests) any other open window.</summary>
    public static Avalonia.Controls.Window AnyWindow { get => field ?? main; set; }

    public override void Initialize()
    {
        // the Windows code asks for styles by key; here a key is a style class of App.axaml
        foreach (var k in new[] { "CatBtn", "TopBtn", "ToolTile", "RTool", "IconBtn", "SqBtn", "FlatBtn", "PrimaryBtn", "Chip", "Tile", "Switch", "MenuSep", "BackBtn", "Dialog", "Danger" }) Resources[k] = new System.Windows.Style(k);
        Theme.Changed += () => RequestedThemeVariant = Theme.Current.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Theme.Apply(Theme.Find(Settings.Load().Theme));
        AvaloniaXamlLoader.Load(this);
        // Avalonia looks for the app's own menu only once, right after this method; later it would show "About Avalonia"
        MacMenu.App(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            Dispatcher.UIThread.UnhandledException += (_, e) => { LogError(e.Exception); e.Handled = true; main?.Toast(Loc.F("app.error", e.Exception.Message), seconds: 5); };
            TaskScheduler.UnobservedTaskException += (_, e) => { LogError(e.Exception); e.SetObserved(); };
            // ⌘Q, Quit in the Dock, "quit app" and log-out all close the main window, and that asks about unsaved work (MainWindow.OnClosing)
            life.ShutdownMode = ShutdownMode.OnMainWindowClose;
            life.Exit += (_, _) => MacNative.EndWithin(5000);
            ModelStore.CleanPartials();
            life.MainWindow = CreateMain();
            MacMenu.Window(main);
            // pictures and projects opened from Finder ("Open with", double click, dropped on the Dock icon)
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime act)
                act.Activated += (_, e) => { if (e is FileActivatedEventArgs f) OpenFiles(f.Files.Select(x => x.TryGetLocalPath())); else if (e.Kind == ActivationKind.Reopen) main.BringToFront(); };
            if (life.Args?.Where(a => !a.StartsWith("--")).ToList() is { Count: > 0 } files) Dispatcher.UIThread.Post(() => OpenFiles(files), DispatcherPriority.Background);
        }
        Dispatcher.UIThread.Post(() => MacMenu.Translate(this)); // Avalonia has added its own items by now
        base.OnFrameworkInitializationCompleted();
    }

    public static MainWindow CreateMain() => main = new MainWindow();

    /// <summary>One file opens as the document; several pictures: the first opens, the others become layers on it.</summary>
    static async void OpenFiles(IEnumerable<string> paths)
    {
        var l = paths.Where(p => p != null && File.Exists(p)).ToList();
        if (l.Count == 0) return;
        main.BringToFront();
        await main.OpenFromFinder(l);
    }

    public static void LogError(Exception ex)
    {
        try { Directory.CreateDirectory(AppPaths.Local); File.AppendAllText(Path.Combine(AppPaths.Local, "error.log"), DateTime.Now + "  " + ex + "\n\n"); } catch { }
    }
}
