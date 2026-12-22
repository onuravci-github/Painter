using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Painter;

/// <summary>The few macOS system calls Painter needs. On any other system (development preview) they answer with safe defaults.</summary>
public static unsafe class MacNative
{
    static readonly bool Mac = OperatingSystem.IsMacOS();

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] static extern bool SendBool(IntPtr obj, IntPtr sel);
    static IntPtr Sel(string s) => sel_registerName(s);

    [DllImport("libc")] static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
    [DllImport("libc")] static extern IntPtr* _NSGetEnviron();
    // posix_spawnattr_t is one pointer on macOS (spawn.h); these return the error number instead of setting errno
    [DllImport("libc")] static extern int posix_spawnattr_init(IntPtr* attr);
    [DllImport("libc")] static extern int posix_spawnattr_setflags(IntPtr* attr, short flags);
    [DllImport("libc")] static extern int posix_spawnattr_destroy(IntPtr* attr);
    [DllImport("libc")] static extern int posix_spawn(int* pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr fileActions, IntPtr* attr, IntPtr* argv, IntPtr envp);

    public static bool CanWrite(string path) => Mac && access(path, 2 /* W_OK */) == 0;

    /// <summary>
    /// Starts a program in a session of its own (the same code as in Tidy). launchd ends everything left in Painter's process group when
    /// Painter quits, and Process.Start can't leave that group; here the new session exists before the first line of the program runs.
    /// </summary>
    public static void SpawnDetached(string exe, params string[] args)
    {
        if (!Mac) throw new PlatformNotSupportedException();
        const short SetSid = 0x0400;   // POSIX_SPAWN_SETSID
        var texts = args.Prepend(exe).Select(Marshal.StringToCoTaskMemUTF8).ToArray();
        try
        {
            var argv = stackalloc IntPtr[texts.Length + 1];
            for (int i = 0; i < texts.Length; i++) argv[i] = texts[i];
            argv[texts.Length] = IntPtr.Zero;
            IntPtr attr; int pid, error = posix_spawnattr_init(&attr);
            if (error == 0)
            {
                error = posix_spawnattr_setflags(&attr, SetSid);
                if (error == 0) error = posix_spawn(&pid, exe, IntPtr.Zero, &attr, argv, *_NSGetEnviron());
                posix_spawnattr_destroy(&attr);
            }
            if (error != 0) throw new IOException($"{exe} could not be started (error {error})");
        }
        finally { foreach (var t in texts) Marshal.FreeCoTaskMem(t); }
    }

    static bool? reduce;
    /// <summary>System Settings → Accessibility → Display → Reduce motion.</summary>
    public static bool ReduceMotion
    {
        get
        {
            if (!Mac) return false;
            try { return reduce ??= SendBool(Send(objc_getClass("NSWorkspace"), Sel("sharedWorkspace")), Sel("accessibilityDisplayShouldReduceMotion")); } catch { return false; }
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern double SendDouble(IntPtr obj, IntPtr sel);
    /// <summary>The time stamp of the event macOS is handing out right now; 0 if there is none.</summary>
    public static double EventTime()
    {
        if (!Mac) return 0;
        var ev = Send(Send(objc_getClass("NSApplication"), Sel("sharedApplication")), Sel("currentEvent"));
        return ev == IntPtr.Zero ? 0 : SendDouble(ev, Sel("timestamp"));
    }

    [DllImport("libc")] static extern void _exit(int code);
    static int ending;
    /// <summary>
    /// A safety net from the moment everything is saved and closed: the program ends within this time, whatever still runs. The usual way out first
    /// tidies up every loaded framework, and that can wait forever for a call that is stuck in one of them.
    /// </summary>
    public static void EndWithin(int ms)
    {
        if (!Mac || Interlocked.Exchange(ref ending, 1) != 0) return;
        new Thread(() => { Thread.Sleep(ms); _exit(0); }) { IsBackground = true, Name = "end" }.Start();
    }

    /// <summary>Whether the scroll event being handled comes from a trackpad or Magic Mouse; null if macOS doesn't say.</summary>
    public static bool? SmoothScroll()
    {
        if (!Mac) return null;
        try
        {
            var ev = Send(Send(objc_getClass("NSApplication"), Sel("sharedApplication")), Sel("currentEvent"));
            const long ScrollWheel = 22; // NSEventTypeScrollWheel: other events don't have the property
            return ev == IntPtr.Zero || Send(ev, Sel("type")) != ScrollWheel ? null : SendBool(ev, Sel("hasPreciseScrollingDeltas"));
        }
        catch { return null; }
    }

    static void Run(string exe, params string[] args)
    {
        var p = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) p.ArgumentList.Add(a);
        using var _ = Process.Start(p);
    }

    /// <summary>Opens a file or folder with its default app, or a web address in the browser.</summary>
    public static bool Open(string what)
    {
        try { if (Mac) Run("/usr/bin/open", what); else Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose(); return true; } catch { return false; }
    }

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr SendPtr(IntPtr obj, IntPtr sel, IntPtr arg);
    /// <summary>The system's own "About" window; it takes icon and version from Info.plist.</summary>
    public static void ShowAbout() { if (Mac) SendPtr(Send(objc_getClass("NSApplication"), Sel("sharedApplication")), Sel("orderFrontStandardAboutPanel:"), IntPtr.Zero); }

    /// <summary>Shows the file selected in Finder.</summary>
    public static void Reveal(string path) { try { if (Mac) Run("/usr/bin/open", "-R", path); else Run("explorer.exe", "/select," + path); } catch { } }

    /// <summary>"/Applications/Painter.app", or null when not running from an app package.</summary>
    public static string Bundle { get { var b = AppContext.BaseDirectory; int i = b.IndexOf(".app/", StringComparison.Ordinal); return Mac && i > 0 ? b[..(i + 4)] : null; } }

    /// <summary>Starts Painter once more (this copy closes itself afterwards).</summary>
    public static void StartAgain()
    {
        if (Bundle is string b) SpawnDetached("/usr/bin/open", "-n", b);
        else if (Environment.ProcessPath is string exe) Run(exe);
    }
}
