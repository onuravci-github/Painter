using System.Net.Http;
using System.Security.Cryptography;

namespace Painter;

/// <summary>One downloadable AI model file.</summary>
public sealed record ModelFile(string Name, string Url, long Size, string Sha256);

/// <summary>
/// AI models are not shipped with Painter. They are downloaded on first use to %LOCALAPPDATA%\Creaps\Painter\models.
/// A download goes to "name.part"; only after the size and SHA-256 match is it renamed to the final name,
/// so an interrupted download never leaves a broken model behind.
/// </summary>
public static class ModelStore
{
    // SAM 2.1 Hiera Tiny (Meta, Apache-2.0), ONNX export by samexporter (nrl-ai), pinned to a fixed revision.
    const string SamBase = "https://huggingface.co/nrl-ai/samexporter-onnx-models/resolve/5050a79cd4b912dd745fff83047c4ef6fbd97be5/sam2_1_hiera_tiny/";

    public static readonly ModelFile SamEncoder = new("sam2_encoder.onnx", SamBase + "sam2.1_hiera_tiny.encoder.onnx", 109471931,
        "3d5ae796097a6afb1198ceea4187ecaa82736242d07f5658541829d6dfc3f871");
    public static readonly ModelFile SamDecoder = new("sam2_decoder.onnx", SamBase + "sam2.1_hiera_tiny.decoder.onnx", 16519561,
        "197f1c7c8fd070aaf6f15ffc635f4c384422ba5eaa0f8c9e543e3d4b8e0e8e87");
    // BiRefNet-lite (ZhengPeng7, MIT), ONNX export published by rembg (danielgatis, MIT).
    public static readonly ModelFile BiRefNet = new("birefnet_lite.onnx", "https://github.com/danielgatis/rembg/releases/download/v0.0.0/BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx", 224005088,
        "5600024376f572a557870a5eb0afb1e5961636bef4e1e22132025467d0f03333");

    public static readonly ModelFile[] Sam = { SamEncoder, SamDecoder };
    public static readonly ModelFile[] Background = { BiRefNet };

    public static string Dir => AppPaths.Models;
    public static string PathOf(ModelFile m) => Path.Combine(Dir, m.Name);

    /// <summary>Present = the file exists with the expected size (the hash is checked once, right after the download).</summary>
    public static bool Has(ModelFile m)
    {
        try { var fi = new FileInfo(PathOf(m)); return fi.Exists && fi.Length == m.Size; }
        catch { return false; }
    }

    public static bool HasAll(IEnumerable<ModelFile> ms) => ms.All(Has);
    public static long MissingBytes(IEnumerable<ModelFile> ms) => ms.Where(m => !Has(m)).Sum(m => m.Size);

    static readonly HttpClient http = CreateClient();
    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Painter/0.0.1");
        return c;
    }

    /// <summary>
    /// Downloads every missing file. progress(doneBytes, totalBytes). Throws on error or cancel;
    /// partial files are always removed.
    /// </summary>
    public static async Task DownloadAsync(IEnumerable<ModelFile> files, IProgress<(long done, long total)> progress, CancellationToken ct)
    {
        var missing = files.Where(m => !Has(m)).ToList();
        long total = missing.Sum(m => m.Size), before = 0;
        Directory.CreateDirectory(Dir);
        foreach (var m in missing)
        {
            var final = PathOf(m);
            var part = final + ".part";
            try
            {
                if (File.Exists(final)) File.Delete(final); // wrong size: replace
                using var resp = await http.GetAsync(m.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                using (var src = await resp.Content.ReadAsStreamAsync(ct))
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buf = new byte[1 << 16];
                    long got = 0; int n; var last = DateTime.MinValue;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        sha.AppendData(buf, 0, n);
                        got += n;
                        if (got > m.Size) throw new InvalidDataException(Loc.F("models.err_size", m.Name));
                        if ((DateTime.UtcNow - last).TotalMilliseconds > 150) { last = DateTime.UtcNow; progress?.Report((before + got, total)); }
                    }
                    if (got != m.Size) throw new InvalidDataException(Loc.F("models.err_size", m.Name));
                    var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    if (hash != m.Sha256) throw new InvalidDataException(Loc.F("models.err_hash", m.Name));
                }
                File.Move(part, final, true);
                before += m.Size;
                progress?.Report((before, total));
            }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }
    }

    /// <summary>Removes leftovers of an interrupted download (e.g. the app was closed while downloading).</summary>
    public static void CleanPartials()
    {
        try { if (Directory.Exists(Dir)) foreach (var f in Directory.GetFiles(Dir, "*.part")) File.Delete(f); } catch { }
    }
}
