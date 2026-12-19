using System.IO.Pipes;
using System.Text;

namespace Painter;

/// <summary>
/// When several images are selected in Explorer and "Resize" is chosen, Windows may start a separate Painter for each file.
/// The first window listens on a named pipe; later ones send their file paths to it and exit immediately,
/// so all files end up in a single window.
/// </summary>
public static class BatchInbox
{
    static readonly string Name = "Creaps.Painter.Resize." + Environment.UserName;
    static Mutex mutex;

    /// <summary>If another resize window is open, sends the files to it and returns true (this process should exit).</summary>
    public static bool HandOff(IReadOnlyList<string> files)
    {
        mutex = new Mutex(true, @"Local\" + Name, out bool created);
        if (created) return false;
        mutex.Dispose(); mutex = null;
        // the first window may not be listening yet: retry for a short while
        for (int attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", Name, PipeDirection.Out);
                c.Connect(200);
                var bytes = Encoding.UTF8.GetBytes(string.Join("\n", files));
                c.Write(bytes, 0, bytes.Length);
                c.Flush();
                return true;
            }
            catch { Thread.Sleep(100); }
        }
        return false; // unreachable: open our own window
    }

    /// <summary>First window: listens for incoming file lists (while the window stays open).</summary>
    public static void Listen(Action<string[]> onFiles, CancellationToken ct)
    {
        var t = new Thread(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var s = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    s.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    var lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (lines.Length > 0) onFiles(lines);
                }
                catch (OperationCanceledException) { break; }
                catch { Thread.Sleep(50); }
            }
        }) { IsBackground = true, Name = "PainterResizeInbox" };
        t.Start();
    }
}
