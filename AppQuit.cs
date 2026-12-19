using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Painter;

/// <summary>
/// "Painter.exe --quit" (used by the Creaps Installer before an update or uninstall): every running Painter window is asked
/// to close without questions. The main window first writes unsaved work to the recovery file, so the next start offers it back.
/// </summary>
public static class AppQuit
{
    public static readonly int Message = RegisterWindowMessage("Creaps.Painter.Quit");

    /// <summary>Sends the quit message to the other Painter processes and waits (up to 15 s) until they have exited.</summary>
    public static void QuitOthers()
    {
        var me = Environment.ProcessId;
        var targets = Process.GetProcessesByName("Painter").Where(p => p.Id != me).ToList();
        if (targets.Count == 0) return;
        var ids = new HashSet<int>(targets.Select(p => p.Id));
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out int pid);
            if (ids.Contains(pid)) PostMessage(h, Message, IntPtr.Zero, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
        var until = DateTime.UtcNow.AddSeconds(15);
        foreach (var p in targets)
        {
            try { var left = until - DateTime.UtcNow; if (left > TimeSpan.Zero) p.WaitForExit((int)left.TotalMilliseconds); } catch { }
        }
    }

    /// <summary>Makes a window close (via onQuit) when the quit message arrives.</summary>
    public static void Listen(Window w, Action onQuit)
    {
        w.SourceInitialized += (s, e) =>
        {
            var src = HwndSource.FromHwnd(new WindowInteropHelper(w).Handle);
            src?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == Message) { handled = true; w.Dispatcher.BeginInvoke(onQuit); }
                return IntPtr.Zero;
            });
        };
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
}
