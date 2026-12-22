using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Creaps.Updates;

namespace Painter;

/// <summary>
/// Updates from the same GitHub releases as the Windows app. A release that has no Mac file yet is simply not offered.
/// The new version is checked with SHA-256, swapped in after Painter has closed, and opened again.
/// </summary>
public static class MacUpdate
{
    const string Repo = "onuravci-github/Painter";
    static string Version => typeof(MacUpdate).Assembly.GetName().Version.ToString(3);
    static string Arch => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    static string FileName(string v) => $"Painter-{v}-Mac-{Arch}.zip";

    /// <summary>The app in a folder it can be replaced in; null for a build run by hand, from the disk image or a protected folder.</summary>
    public static InstalledApp Installed()
    {
        var b = MacNative.Bundle;
        if (b == null || b.StartsWith("/Volumes/") || b.Contains("/AppTranslocation/")) return null;
        return new InstalledApp { Id = AppPaths.AppId, Name = AppPaths.AppName, Version = Version, UpdateRepo = Repo, Folder = b };
    }

    static HttpClient Http(TimeSpan timeout) { var h = new HttpClient { Timeout = timeout }; h.DefaultRequestHeaders.UserAgent.ParseAdd("Creaps-Painter/" + Version); return h; }

    public static UpdateInfo CheckLatest(InstalledApp app)
    {
        try
        {
            using var http = Http(TimeSpan.FromSeconds(20));
            using var doc = JsonDocument.Parse(http.GetStringAsync($"{UpdateCheck.ApiBase}/repos/{Repo}/releases/latest").GetAwaiter().GetResult());
            return Read(doc.RootElement, app.Version);
        }
        catch (HttpRequestException e) { return new UpdateInfo { Status = e.StatusCode == HttpStatusCode.NotFound ? UpdateStatus.NotFound : e.StatusCode == null ? UpdateStatus.Offline : UpdateStatus.Failed, Message = e.Message }; }
        catch (Exception e) { return new UpdateInfo { Status = UpdateStatus.Failed, Message = e.Message }; }
    }

    /// <summary>Reads GitHub's answer: offered only if it is newer and has this Mac's file with a checksum, both from Painter's own releases.</summary>
    internal static UpdateInfo Read(JsonElement r, string have)
    {
        var v = r.GetProperty("tag_name").GetString().TrimStart('v');
        string Url(string n) => r.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == n).Select(a => a.GetProperty("browser_download_url").GetString()).FirstOrDefault();
        string zip = Url(FileName(v)), sha = Url(FileName(v) + ".sha256");
        bool ok = zip != null && sha != null && UpdateCheck.BelongsToRepo(zip, Repo) && UpdateCheck.BelongsToRepo(sha, Repo) && UpdateCheck.CompareVersions(v, have) > 0;
        var body = (r.TryGetProperty("body", out var b) ? b.GetString() : null ?? "")?.Replace("\r\n", "\n") ?? "";
        int i = body.IndexOf("## Türkçe", StringComparison.Ordinal);
        return new UpdateInfo
        {
            Status = ok ? UpdateStatus.Available : UpdateStatus.UpToDate, Version = v, SetupUrl = zip, ShaUrl = sha, SetupName = FileName(v),
            NotesEnglish = (i < 0 ? body : body[..i]).Trim(), NotesTurkish = i < 0 ? null : body[(i + 9)..].Trim(),
            Message = zip == null ? "no Mac file in this release" : null
        };
    }

    // $1 Painter's process, $2 the installed app, $3 the new app, $4 the download folder, $5 the log. Paths are arguments, never part of this text.
    // The copy is made next to the old version first, so the change itself is two renames; if anything fails, the old version stays or comes back.
    const string Swap = """
        (: >"$5") 2>/dev/null && exec >"$5" 2>&1
        n=0
        while kill -0 "$1" 2>/dev/null; do
          n=$((n+1)); if [ $n -gt 3000 ]; then echo "Painter did not close"; rm -rf "$4"; exit 1; fi
          sleep 0.2
        done
        rm -rf "$2.new" "$2.old"
        if [ -e "$2.new" ] || [ -e "$2.old" ]; then echo "files of an earlier update are in the way"
        elif /usr/bin/ditto "$3" "$2.new" && mv "$2" "$2.old"; then
          if mv "$2.new" "$2"; then rm -rf "$2.old"; else mv "$2.old" "$2"; fi
        fi
        rm -rf "$2.new" "$4"
        /usr/bin/open "$2" || { sleep 2; /usr/bin/open "$2"; }
        """;

    static string SwapLog => Path.Combine(AppPaths.Local, "update-swap.log");
    /// <summary>Holds the version being installed; still there and still newer at the next start = it didn't work.</summary>
    static string Marker => Path.Combine(AppPaths.Local, "updating.txt");
    public const string Page = "https://github.com/" + Repo + "/releases/latest";

    /// <summary>A standard user can't replace an app an administrator installed.</summary>
    public static bool CanReplace(InstalledApp app) => MacNative.CanWrite(app.Folder) && MacNative.CanWrite(Path.GetDirectoryName(app.Folder));

    /// <summary>Downloads and checks the new version, then starts the swap that waits for Painter to close. Null = ready to quit, otherwise what went wrong.</summary>
    public static async Task<string> Install(InstalledApp app, UpdateInfo u)
    {
        string dir = null;
        try
        {
            dir = Directory.CreateTempSubdirectory("painter-update-").FullName;
            var fresh = await Task.Run(() => Download(u, dir));
            Directory.CreateDirectory(AppPaths.Local); File.WriteAllText(Marker, u.Version);
            MacNative.SpawnDetached("/bin/sh", "-c", Swap.Replace("\r", ""), "painter-update", Environment.ProcessId.ToString(), app.Folder, fresh, dir, SwapLog);
            return null;
        }
        catch (Exception e)
        {
            try { File.Delete(Marker); } catch { }
            try { if (dir != null) Directory.Delete(dir, true); } catch { }
            return string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
        }
    }

    static async Task<string> Download(UpdateInfo u, string dir)
    {
        using var http = Http(TimeSpan.FromSeconds(30));
        var zip = Path.Combine(dir, u.SetupName);
        // HttpClient's own limit ends when the headers arrive. This one starts again with every piece: slow is fine, silent is not
        var quiet = TimeSpan.FromSeconds(60);
        using var stalled = new CancellationTokenSource(quiet);
        await using (var from = await http.GetStreamAsync(u.SetupUrl, stalled.Token))
        await using (var to = File.Create(zip))
        {
            var buffer = new byte[1 << 16]; int n;
            while ((n = await from.ReadAsync(buffer, stalled.Token)) > 0) { await to.WriteAsync(buffer.AsMemory(0, n)); stalled.CancelAfter(quiet); }
        }
        var want = UpdateCheck.ExpectedHash(await http.GetStringAsync(u.ShaUrl), u.SetupName);
        if (want == null || !string.Equals(want, UpdateCheck.HexSha256(zip), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 mismatch");
        var psi = new ProcessStartInfo("/usr/bin/ditto") { UseShellExecute = false };
        foreach (var a in new[] { "-x", "-k", zip, dir }) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)) { await p.WaitForExitAsync(); if (p.ExitCode != 0) throw new InvalidDataException("ditto: " + p.ExitCode); }
        var fresh = Path.Combine(dir, "Painter.app");
        if (!File.Exists(Path.Combine(fresh, "Contents/MacOS/Painter"))) throw new InvalidDataException("Bad update package");
        return fresh;
    }

    /// <summary>After a start: the version that should have been installed but wasn't, and why. Told once.</summary>
    public static (string version, string why)? TakeFailed()
    {
        try
        {
            if (!File.Exists(Marker)) return null;
            var v = File.ReadAllText(Marker).Trim(); File.Delete(Marker);
            if (UpdateCheck.CompareVersions(Version, v) >= 0) return null;
            string why = null; try { why = File.ReadAllText(SwapLog).Trim(); } catch { }
            return (v, why);
        }
        catch { return null; }
    }
}
