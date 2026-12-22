#if LOCAL_TESTS
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;

namespace Painter;

/// <summary>
/// --menutest=folder   Mac only, needs a desktop: the real app with its real menu bar. Key presses go through macOS (the queue of NSApplication), as if typed.
/// Every part runs in a program of its own with its own limit, so a part that hangs is named and the others still give their results.
/// Uses the clipboard; meant for the build Mac. Elsewhere the parts that need no macOS run without a screen, to try the test itself and the questions.
/// </summary>
static partial class MacTests
{
    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [StructLayout(LayoutKind.Sequential)] struct NSPoint { public double X, Y; }
    [DllImport(ObjC)] static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Msg(IntPtr o, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Msg(IntPtr o, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr MsgStr(IntPtr o, IntPtr sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr MsgKey(IntPtr cls, IntPtr sel, nuint type, NSPoint at, nuint flags, double time, nint window, IntPtr ctx, IntPtr chars, IntPtr bare, [MarshalAs(UnmanagedType.I1)] bool repeat, ushort code);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern void Post(IntPtr app, IntPtr sel, IntPtr ev, [MarshalAs(UnmanagedType.I1)] bool atStart);
    static IntPtr S(string s) => sel_registerName(s);
    static IntPtr NSApp => Msg(objc_getClass("NSApplication"), S("sharedApplication"));

    /// <summary>One key press as the keyboard sends it: down and up, with ⌘ (and ⇧, then the letter is a capital). Key codes are places on the keyboard (US layout).</summary>
    static void Press(string letter, ushort code, bool shift = false, bool wait = true)
    {
        if (!RealMac)
        {
            if (letter == "q") { if (wait) Life.TryShutdown(); else Dispatcher.UIThread.Post(() => Life.TryShutdown()); }
            else App.Main.KeyPress(letter == "," ? Key.OemComma : Enum.Parse<Key>(letter, true), RawInputModifiers.Control | (shift ? RawInputModifiers.Shift : 0), PhysicalKey.None, null);
            if (wait) Run(0.35); return;
        }
        var win = (nint)Msg(Msg(NSApp, S("keyWindow")), S("windowNumber")); var str = MsgStr(objc_getClass("NSString"), S("stringWithUTF8String:"), shift ? letter.ToUpperInvariant() : letter);
        nuint flags = 1u << 20 | (shift ? 1u << 17 : 0);
        foreach (nuint type in new nuint[] { 10, 11 })
            Post(NSApp, S("postEvent:atStart:"), MsgKey(objc_getClass("NSEvent"), S("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"), type, default, flags, Environment.TickCount64 / 1000.0, win, IntPtr.Zero, str, str, false, code), false);
        if (wait) Run(0.35);
    }
    static void Run(double seconds) { var f = new DispatcherFrame(); Avalonia.Threading.DispatcherTimer.RunOnce(() => f.Continue = false, TimeSpan.FromSeconds(seconds)); Dispatcher.UIThread.PushFrame(f); }

    /// <summary>A check that may take a moment: passes as soon as it is true, fails after its limit and says how long it waited.</summary>
    static bool Until(string name, Func<bool> ok, Func<object> info = null, double limit = 6)
    {
        Console.WriteLine("....  " + name); var t = System.Diagnostics.Stopwatch.StartNew();
        while (!ok() && t.Elapsed.TotalSeconds < limit) Run(0.1);
        bool good = ok(); Check(name, good, good ? info?.Invoke() : $"waited {t.Elapsed.TotalSeconds:0.0} s; {info?.Invoke()}"); return good;
    }

    static readonly bool RealMac = OperatingSystem.IsMacOS();
    static ClassicDesktopStyleApplicationLifetime Life => Application.Current.ApplicationLifetime as ClassicDesktopStyleApplicationLifetime;

    // parts: name, limit in seconds, whether the app has to leave by itself at the end
    static readonly (string name, int limit, bool leaves)[] Parts = { ("bar", 60, false), ("keys", 70, false), ("minimize", 50, false), ("close", 50, false), ("quit", 60, false), ("logout", 50, false), ("dont-save", 50, true), ("save", 50, true), ("clean", 40, true), ("about", 40, false), ("full-screen", 60, false) };

    static void MenuTest(string dir)
    {
        Directory.CreateDirectory(dir); dir = Path.GetFullPath(dir);
        foreach (var (name, limit, leaves) in Parts)
        {
            if (!RealMac && (name is "bar" or "minimize" or "about" or "full-screen")) { Console.WriteLine("----  only on a Mac: " + name); continue; }
            Console.WriteLine("== " + name);
            var data = Path.Combine(AppPaths.Data, "part-" + name); Directory.CreateDirectory(data);
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, new[] { "--menupart=" + name + "," + dir }) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.Environment["CREAPS_DATA_DIR"] = data; psi.Environment["PAINTER_LANG"] = Loc.Lang;
            var lines = new List<string>(); bool left = false;
            using var p = System.Diagnostics.Process.Start(psi);
            void Line(string l) { if (l == null) return; lock (lines) { lines.Add(l); if (l.StartsWith("LEAVES")) left = true; if (!l.StartsWith("....") && !l.StartsWith("LEAVES") && l != "DONE" && !l.EndsWith(" failed")) Console.WriteLine(l); } }
            p.OutputDataReceived += (_, e) => Line(e.Data); p.ErrorDataReceived += (_, e) => Line(e.Data); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            bool ended = p.WaitForExit(limit * 1000); if (ended) p.WaitForExit(); else { p.Kill(true); p.WaitForExit(5000); }
            lock (lines)
            {
                pass += lines.Count(l => l.StartsWith("PASS")); fail += lines.Count(l => l.StartsWith("FAIL"));
                if (!ended) Check(name + ": finishes", false, $"stuck after {limit} s at: {lines.LastOrDefault(l => l.StartsWith("....") || l.StartsWith("LEAVES")) ?? "the start"}");
                else if (leaves) Check(name + ": the app ends by itself", left && p.ExitCode == 0, left ? "exit code " + p.ExitCode : "it ended too early");
                else if (!lines.Any(l => l == "DONE")) Check(name + ": the app was still there at the end", false, "it ended after: " + (lines.LastOrDefault(l => l.StartsWith("....")) ?? "the start"));
            }
            if (name is "dont-save" or "save" or "clean") Check(name + ": nothing is offered at the next start", !File.Exists(Path.Combine(data, "local", "Recovery", "recovery.painter")));
        }
    }

    static void MenuPart(string what)
    {
        int c = what.IndexOf(','); string part = what[..c], dir = what[(c + 1)..];
        void Screen(string name) { if (!RealMac) return; using var p = System.Diagnostics.Process.Start("/usr/sbin/screencapture", new[] { "-x", Path.Combine(dir, "menu-" + name + ".png") }); if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch { } Console.WriteLine("NOTE  no picture " + name); } }
        var build = RealMac ? Program.Build() : AppBuilder.Configure<App>().WithPainterFont().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        build.AfterSetup(_ => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            bool stay = true;
            try
            {
                var w = App.Main; w.Activate(); if (RealMac) Msg(NSApp, S("activateIgnoringOtherApps:"), 1);
                Until("the window is in front", InFront, () => w.IsActive, 12); w.View.Focus(); Run(0.3);
                stay = MenuSteps(part, w, dir, Screen);
            }
            catch (Exception x) { Check("no exception", false, x); }
            if (!stay) return; // the app leaves by itself: the parent waits for that
            Console.WriteLine("DONE"); Console.Out.Flush(); Environment.Exit(0);
        }, TimeSpan.FromSeconds(2.5))).StartWithClassicDesktopLifetime(Array.Empty<string>());
        pass = fail = 0; // the parent counts the lines
    }
    static bool InFront() => App.Main.IsActive && (!RealMac || Msg(NSApp, S("keyWindow")) != IntPtr.Zero);

    /// <summary>False: from here on the app has to end by itself.</summary>
    static bool MenuSteps(string part, MainWindow w, string dir, Action<string> screen)
    {
        void Dirty() { DocOps.AddLayer(w.Doc); Run(0.2); Check("there is unsaved work", w.Doc.Dirty); }
        bool Asked() => w.TestModal && w.TestQuestion == Loc.T("main.save_changes_title");
        void Keeps(string how, Action act)
        {
            int layers = w.Doc.Layers.Count; act();
            Until(how + " with unsaved work asks", Asked, () => $"visible {w.IsVisible}, a question {w.TestModal}, active {w.IsActive}"); Check(how + ": the window and the work stay", w.IsVisible && w.Doc.Dirty && w.Doc.Layers.Count == layers);
            Until(how + ": the work is in the recovery file too", () => MainWindow.TestRecovery != null);
        }
        void Cancel(string how) { Check(how + ": Cancel is there", w.TestAnswer(Loc.T("common.cancel"))); Run(0.4); Check(how + ": after Cancel everything is as before", w.IsVisible && !w.TestModal && w.Doc.Dirty); }
        void Terminate() => Dispatcher.UIThread.Post(() => { if (RealMac) Msg(NSApp, S("terminate:"), IntPtr.Zero); else Life.TryShutdown(); }); // what the Dock and "quit app" send
        switch (part)
        {
            case "bar":
                var wa = w.Screens.ScreenFromWindow(w).WorkingArea; Check("the window fits between menu bar and Dock", w.Position.Y >= wa.Y && w.Position.Y + w.FrameSize.GetValueOrDefault().Height * w.DesktopScaling <= wa.Bottom + 1 && w.Width <= wa.Width, $"{w.Position} {w.FrameSize} in {wa}");
                Check("the menu bar is macOS' own", NativeMenu.GetIsNativeMenuExported(w));
                var app = MacMenu.All(NativeMenu.GetMenu(Application.Current)).Select(i => i.Header).Where(h => h != "-").ToList();
                Check("app menu: all in one language", app.SequenceEqual(new[] { "about", "settings", "updates", "services", "hide", "hide_others", "show_all", "quit" }.Select(k => Loc.T("mac.menu." + k))), string.Join(" | ", app));
                // what macOS itself shows
                var bar = Msg(NSApp, S("mainMenu")); var titles = Enumerable.Range(0, (int)Msg(bar, S("numberOfItems"))).Select(i => Marshal.PtrToStringUTF8(Msg(Msg(Msg(bar, S("itemAtIndex:"), i), S("title")), S("UTF8String")))).ToList();
                Check("menu bar: File, Edit, View, Window", new[] { "file", "edit", "view", "window" }.All(k => titles.Contains(Loc.T("mac.menu." + k))), string.Join(" | ", titles));
                screen("1-window"); break;
            case "keys":
                for (int i = 0; i < 3; i++) DocOps.AddLayer(w.Doc); int n = w.Doc.Layers.Count; Run(0.3); object Count() => $"{n} -> {w.Doc.Layers.Count}";
                Press("z", 6); Until("⌘Z undoes", () => w.Doc.Layers.Count < n, Count); Run(0.5); Check("  one step only", w.Doc.Layers.Count == n - 1, Count());
                Press("z", 6, true); Until("⇧⌘Z redoes that step", () => w.Doc.Layers.Count == n, Count);
                Press("n", 45); Until("⌘N opens the new picture question", () => w.TestModal); var f = w.ModalHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                if (f != null)
                {
                    var set = w.Clipboard.SetTextAsync("7"); Until("the clipboard takes the text", () => set.IsCompleted); f.Focus(); f.Text = "5"; Run(0.3); object Text() => f.Text;
                    Press("a", 0); Press("v", 9); Until("⌘A and ⌘V in a field: selected and pasted", () => f.Text == "7", Text); Run(0.4); Press("v", 9); Until("⌘V again pastes", () => f.Text != "7", Text); Run(0.4); Check("  once, not twice", f.Text == "77", f.Text);
                    Press("a", 0); Press("x", 7); Until("⌘X in a field cuts", () => f.Text == "", Text); screen("2-new"); w.TestCloseModal(); Run(0.3);
                }
                Press(",", 43); Until("⌘, opens the settings", () => w.TestMenu?.IsOpen == true); screen("3-settings"); w.TestMenuClose(); break;
            case "minimize":
                Press("m", 46); Until("⌘M minimizes", () => w.WindowState == WindowState.Minimized, () => w.WindowState); Run(1);
                w.BringToFront(); Until("a click in the Dock brings it back", () => w.WindowState == WindowState.Normal && InFront(), () => $"{w.WindowState} active {w.IsActive}", 10); w.View.Focus(); Run(0.5);
                int had = w.Doc.Layers.Count; DocOps.AddLayer(w.Doc); DocOps.AddLayer(w.Doc); Press("z", 6); Until("the keys still work afterwards", () => w.Doc.Layers.Count == had + 1, () => $"{had} -> {w.Doc.Layers.Count}"); Keeps("⌘W afterwards", () => Press("w", 13)); Cancel("⌘W afterwards"); break;
            case "close":
                Dirty(); Keeps("⌘W", () => Press("w", 13)); screen("4-unsaved"); Cancel("⌘W"); Keeps("⌘W a second time", () => Press("w", 13)); Cancel("⌘W a second time"); break;
            case "quit":
                Dirty(); Keeps("⌘Q", () => Press("q", 12)); Cancel("⌘Q"); Keeps("Quit from the Dock or another app", Terminate); Cancel("Quit from the Dock or another app");
                // a question that is already open must neither block quitting nor lead past it
                w.ShowNewDialog(); Run(0.3); Keeps("Quit while another question is open", Terminate); Cancel("Quit while another question is open"); break;
            case "logout":
                Dirty(); var life = Life; var end = new ShutdownRequestedEventArgs(); typeof(ShutdownRequestedEventArgs).GetProperty("IsOSShutdown")?.SetValue(end, true);
                Keeps("Log-out", () => life.GetType().GetMethod("OnShutdownRequested", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(life, new object[] { life, end })); Check("Log-out: macOS is told to wait", end.Cancel); Cancel("Log-out"); break;
            case "dont-save":
                Dirty(); Keeps("⌘Q", () => Press("q", 12)); Leaves(); Check("Don't Save is there", w.TestAnswer(Loc.T("main.dont_save"))); return false;
            case "save":
                var to = Path.Combine(AppPaths.Data, "kept.painter"); w.SaveDialogHook = (_, _, _) => to; int kept = w.Doc.Layers.Count + 1; Dirty(); Keeps("⌘Q", () => Press("q", 12));
                w.Closed += (_, _) => Check("Save: the file has the work", File.Exists(to) && FileIO.LoadProject(to).Layers.Count == kept); Leaves(); Check("Save is there", w.TestAnswer(Loc.T("main.save"))); return false;
            case "clean":
                Check("nothing to save", !w.Doc.Dirty); Leaves(); Press("q", 12, wait: false); return false;
            case "about":
                MacNative.ShowAbout(); Run(1); screen("5-about"); break;
            case "full-screen":
                w.WindowState = WindowState.FullScreen; for (int i = 0; i < 40 && w.WindowState != WindowState.FullScreen; i++) Run(0.1); Run(2); screen("6-full-screen");
                var size = w.Bounds.Size; bool none = size.Height < w.Screens.Primary.Bounds.Height / w.DesktopScaling - 60; Console.WriteLine($"NOTE  full screen: {w.WindowState} {size}" + (none ? " (this machine has none)" : ""));
                w.WindowState = WindowState.Normal; Run(2.5); w.View.Focus(); int was = w.Doc.Layers.Count; DocOps.AddLayer(w.Doc); DocOps.AddLayer(w.Doc); Press("z", 6); Run(1); string keys = $"{was} -> {w.Doc.Layers.Count}, {w.WindowState}, in front {InFront()}";
                if (none) Console.WriteLine("NOTE  keys after asking for full screen: " + keys); else Check("the keys work after full screen", w.Doc.Layers.Count == was + 1, keys); break;
        }
        return true;
        static void Leaves() { Console.WriteLine("LEAVES"); Console.Out.Flush(); }
    }
}
#endif
