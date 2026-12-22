#if LOCAL_TESTS
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;

namespace Painter;

/// <summary>
/// --menutest=folder   Mac only, needs a desktop: the real app with its real menu bar. Key presses go through macOS (the queue of NSApplication), as if typed.
/// Uses the clipboard; meant for the build Mac.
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

    /// <summary>One key press as the keyboard sends it: down and up, with ⌘ (and ⇧). Key codes are places on the keyboard (US layout).</summary>
    static void Press(string letter, ushort code, bool shift = false)
    {
        var win = (nint)Msg(Msg(NSApp, S("keyWindow")), S("windowNumber")); var str = MsgStr(objc_getClass("NSString"), S("stringWithUTF8String:"), letter);
        nuint flags = 1u << 20 | (shift ? 1u << 17 : 0);
        foreach (nuint type in new nuint[] { 10, 11 })
            Post(NSApp, S("postEvent:atStart:"), MsgKey(objc_getClass("NSEvent"), S("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"), type, default, flags, Environment.TickCount64 / 1000.0, win, IntPtr.Zero, str, str, false, code), false);
        Run(0.35);
    }
    static void Run(double seconds) { var f = new DispatcherFrame(); Avalonia.Threading.DispatcherTimer.RunOnce(() => f.Continue = false, TimeSpan.FromSeconds(seconds)); Dispatcher.UIThread.PushFrame(f); }

    static void MenuTest(string dir)
    {
        if (!OperatingSystem.IsMacOS()) { Console.WriteLine("----  only on a Mac"); return; }
        Directory.CreateDirectory(dir);
        new Thread(() => { Thread.Sleep(100_000); Console.WriteLine("FAIL  timed out"); Environment.Exit(1); }) { IsBackground = true }.Start();
        void Screen(string name) { using var p = System.Diagnostics.Process.Start("/usr/sbin/screencapture", new[] { "-x", Path.Combine(dir, name + ".png") }); p.WaitForExit(20_000); }
        Program.Build().AfterSetup(_ => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            try
            {
                var w = App.Main; w.Activate(); Msg(NSApp, S("activateIgnoringOtherApps:"), 1); Run(1.5);
                var wa = w.Screens.ScreenFromWindow(w).WorkingArea; Check("the window fits between menu bar and Dock", w.Position.Y >= wa.Y && w.Position.Y + w.FrameSize.GetValueOrDefault().Height * w.DesktopScaling <= wa.Bottom + 1 && w.Width <= wa.Width, $"{w.Position} {w.FrameSize} in {wa}");
                Check("the menu bar is macOS' own", NativeMenu.GetIsNativeMenuExported(w));
                var app = MacMenu.All(NativeMenu.GetMenu(Application.Current)).Select(i => i.Header).Where(h => h != "-").ToList();
                Check("app menu: all in one language", app.SequenceEqual(new[] { "about", "settings", "updates", "services", "hide", "hide_others", "show_all", "quit" }.Select(k => Loc.T("mac.menu." + k))), string.Join(" | ", app));
                // what macOS itself shows
                var bar = Msg(NSApp, S("mainMenu")); var titles = Enumerable.Range(0, (int)Msg(bar, S("numberOfItems"))).Select(i => Marshal.PtrToStringUTF8(Msg(Msg(Msg(bar, S("itemAtIndex:"), i), S("title")), S("UTF8String")))).ToList();
                Check("menu bar: File, Edit, View, Window", new[] { "file", "edit", "view", "window" }.All(k => titles.Contains(Loc.T("mac.menu." + k))), string.Join(" | ", titles));
                Screen("menu-1-window");

                for (int i = 0; i < 3; i++) DocOps.AddLayer(w.Doc); int n = w.Doc.Layers.Count; w.View.Focus(); Run(0.3);
                Press("z", 6); Check("⌘Z undoes one step", w.Doc.Layers.Count == n - 1, $"{n} -> {w.Doc.Layers.Count}"); Press("z", 6, true); Check("⇧⌘Z redoes one step", w.Doc.Layers.Count == n, w.Doc.Layers.Count);
                Press("n", 45); Check("⌘N opens the new picture question", w.TestModal); var f = w.ModalHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                if (f != null)
                {
                    var c = w.Clipboard.SetTextAsync("7"); Run(0.5); f.Focus(); f.Text = "5"; Run(0.3); Press("a", 0); Press("v", 9); Check("⌘A and ⌘V in a field: selected and pasted once", f.Text == "7", f.Text); Press("v", 9); Check("⌘V again: once more, not twice", f.Text == "77", f.Text);
                    Press("a", 0); Press("x", 7); Check("⌘X in a field cuts", f.Text == "", f.Text); Screen("menu-2-new"); w.TestCloseModal(); Run(0.3);
                }
                Press(",", 43); Run(0.5); Check("⌘, opens the settings", w.TestMenu?.IsOpen == true); Screen("menu-3-settings"); w.TestMenuClose(); Run(0.4);
                Press("m", 46); Run(1.5); Check("⌘M minimizes", w.WindowState == WindowState.Minimized, w.WindowState); w.BringToFront(); Run(1.5);
                w.WindowState = WindowState.FullScreen; Run(3); Screen("menu-4-full-screen"); w.WindowState = WindowState.Normal; Run(2.5);
                Check("there is unsaved work", w.Doc.Dirty); Press("w", 13); Check("⌘W with unsaved work asks and keeps the window", w.IsVisible && w.TestModal); Screen("menu-5-unsaved"); w.TestCloseModal(); Run(0.3);
                Press("q", 12); Run(0.5); Check("⌘Q with unsaved work asks and keeps the window", w.IsVisible && w.TestModal && w.Doc.Dirty); w.TestCloseModal();
                MacNative.ShowAbout(); Run(1); Screen("menu-6-about");
            }
            catch (Exception x) { Check("no exception", false, x); }
            Console.WriteLine($"{pass} passed, {fail} failed"); Console.Out.Flush(); Environment.Exit(fail == 0 ? 0 : 1);
        }, TimeSpan.FromSeconds(3))).StartWithClassicDesktopLifetime(Array.Empty<string>());
    }
}
#endif
