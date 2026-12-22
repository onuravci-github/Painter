using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Painter;

/// <summary>
/// AI models (run locally, no internet needed once downloaded):
///  • SAM 2.1 Tiny — selects the clicked object (encoder once per image, decoder ~10 ms per click)
///  • BiRefNet-lite — removes the background
/// Uses the graphics card through DirectML (Mac: CoreML) when possible, otherwise the CPU.
/// Models are loaded only when a tool first needs them, and released again after a few idle minutes.
/// </summary>
public static class AI
{
    public static string Dir => ModelStore.Dir;
    static InferenceSession samEnc, samDec, bgNet;
    static readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>"gpu", "cpu" or "?" (not loaded yet).</summary>
    public static string DeviceId { get; private set; } = "?";
    public static string Device => DeviceId == "gpu" ? Loc.T("ai.device_gpu") : DeviceId == "cpu" ? Loc.T("ai.device_cpu") : "?";
    public static string LastError;
    /// <summary>Sessions are released after this much idle time (RAM goes back down).</summary>
    public static TimeSpan IdleUnload = TimeSpan.FromMinutes(3);

    public static bool HasSam => ModelStore.HasAll(ModelStore.Sam);
    public static bool HasBg => ModelStore.HasAll(ModelStore.Background);
    /// <summary>What is in memory now (tests): "magic", "background", or both.</summary>
    public static string LoadedNames => string.Join("+", new[] { samEnc != null || samDec != null ? "magic" : null, bgNet != null ? "background" : null }.Where(s => s != null));
    public static bool Loaded => samEnc != null || samDec != null || bgNet != null;

    static InferenceSession Open(string file)
    {
        var path = Path.Combine(Dir, file);
        try
        {
            if (Environment.GetEnvironmentVariable("PAINTER_AI_DEVICE") == "cpu") throw new NotSupportedException("CPU forced");
            var o = new SessionOptions { EnableMemoryPattern = false, EnableCpuMemArena = Environment.GetEnvironmentVariable("PAINTER_AI_ARENA") == "1", ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
#if MAC
            MacAI.UseCoreMl(o, file);
#else
            o.AppendExecutionProvider_DML(Gpu.BestAdapter());
#endif
            var s = new InferenceSession(path, o);
            DeviceId = "gpu";
#if MAC
            MacAI.OnChip.Add(file);
#endif
            return s;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = Math.Max(2, Environment.ProcessorCount - 2), EnableCpuMemArena = Environment.GetEnvironmentVariable("PAINTER_AI_ARENA") == "1", EnableMemoryPattern = false };
            DeviceId = "cpu";
            return new InferenceSession(path, o);
        }
    }

    /// <summary>Runs a model. Mac: if CoreML fails or gives an unusable answer, the same model runs on the processor from then on.</summary>
    static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(ref InferenceSession s, string file, IReadOnlyCollection<NamedOnnxValue> inputs)
    {
#if MAC
        if (MacAI.OnChip.Contains(file))
        {
            try
            {
                var r = s.Run(inputs);
                if (MacAI.Usable(r)) return r;
                r.Dispose(); LastError = "CoreML gave an unusable result";
            }
            catch (Exception ex) { LastError = ex.Message; }
            MacAI.OnChip.Remove(file); MacAI.ProcessorOnly.Add(file);
            s.Dispose(); s = null; s = Open(file);
        }
#endif
        return s.Run(inputs);
    }

    static Timer idleTimer;
    /// <summary>Called after every use: restarts the idle countdown.</summary>
    static void Touch()
    {
        idleTimer ??= new Timer(_ => Unload(), null, Timeout.Infinite, Timeout.Infinite);
        idleTimer.Change(IdleUnload, Timeout.InfiniteTimeSpan);
    }

    // Only one model family is kept loaded at a time: with SAM and BiRefNet both open on DirectML the process
    // grew to ~4.7 GB, each alone stays at ~0.75 GB (SAM) / ~1.3 GB (BiRefNet). Switching costs a reload of 1–3 s.
    // Called inside the gate.
    static void DropBg() { if (bgNet == null) return; bgNet.Dispose(); bgNet = null; GC.Collect(); }
    static void DropSam() { if (samEnc == null && samDec == null) return; samEnc?.Dispose(); samDec?.Dispose(); samEnc = samDec = null; GC.Collect(); }

    /// <summary>Closes all model sessions (they are reopened on the next use).</summary>
    public static void Unload()
    {
        if (!gate.Wait(0)) { Touch(); return; }
        try
        {
            samEnc?.Dispose(); samDec?.Dispose(); bgNet?.Dispose();
            samEnc = samDec = bgNet = null;
        }
        finally { gate.Release(); }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    public static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in new[] { "sam2_encoder.onnx", "sam2_decoder.onnx", "birefnet_lite.onnx" })
        {
            using var s = Open(f);
            sb.AppendLine($"== {f} ({DeviceId}) {LastError}");
            foreach (var (k, m) in s.InputMetadata) sb.AppendLine($"  in  {k} {m.ElementType.Name} [{string.Join(",", m.Dimensions)}]");
            foreach (var (k, m) in s.OutputMetadata) sb.AppendLine($"  out {k} {m.ElementType.Name} [{string.Join(",", m.Dimensions)}]");
        }
        return sb.ToString();
    }

    /// <summary>Converts the image to an ImageNet-normalized [1,3,S,S] tensor (stretched, aspect ratio not kept).</summary>
    static unsafe DenseTensor<float> ToTensor(SKBitmap src, SKRectI region, int S)
    {
        using var small = Pix.New(S, S);
        using (var c = new SKCanvas(small))
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.High, BlendMode = SKBlendMode.Src })
            c.DrawBitmap(src, Pix.F(region), new SKRect(0, 0, S, S), p);
        var t = new DenseTensor<float>(new[] { 1, 3, S, S });
        var span = t.Buffer.Span;
        byte* px = (byte*)small.GetPixels(); int rs = small.RowBytes;
        float[] mean = { 0.485f, 0.456f, 0.406f }, std = { 0.229f, 0.224f, 0.225f };
        int plane = S * S;
        for (int y = 0; y < S; y++)
        {
            byte* row = px + y * (long)rs;
            for (int x = 0; x < S; x++)
            {
                byte b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2], a = row[x * 4 + 3];
                // treat transparent areas as white (premultiplied → over white)
                float inv = (255 - a);
                float R = (r + inv) / 255f, G = (g + inv) / 255f, B = (b + inv) / 255f;
                int i = y * S + x;
                span[i] = (R - mean[0]) / std[0];
                span[plane + i] = (G - mean[1]) / std[1];
                span[2 * plane + i] = (B - mean[2]) / std[2];
            }
        }
        return t;
    }

    // ===================== SAM 2.1 =====================

    public sealed class SamEmbedding
    {
        public DenseTensor<float> Embed, Feat0, Feat1;
        public SKRectI Region; // which region of the image was encoded (document coordinates)
        public long Key;
    }

    public static async Task<SamEmbedding> EncodeAsync(SKBitmap image, SKRectI region, long key)
    {
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                DropBg();
                samEnc ??= Open("sam2_encoder.onnx");
                var inName = samEnc.InputMetadata.Keys.First();
                var dims = samEnc.InputMetadata[inName].Dimensions;
                int S = dims.Length == 4 && dims[2] > 0 ? dims[2] : 1024;
                var t = ToTensor(image, region, S);
                using var res = Run(ref samEnc, "sam2_encoder.onnx", new[] { NamedOnnxValue.CreateFromTensor(inName, t) });
                var e = new SamEmbedding { Region = region, Key = key };
                var list = res.ToList();
                foreach (var r in list)
                {
                    var tt = r.AsTensor<float>().ToDenseTensor();
                    if (r.Name.Contains("feats_0")) e.Feat0 = tt;
                    else if (r.Name.Contains("feats_1")) e.Feat1 = tt;
                    else e.Embed = tt;
                }
                if (e.Feat0 == null) { e.Feat0 = list[0].AsTensor<float>().ToDenseTensor(); e.Feat1 = list[1].AsTensor<float>().ToDenseTensor(); e.Embed = list[2].AsTensor<float>().ToDenseTensor(); }
                return e;
            });
        }
        finally { gate.Release(); Touch(); }
    }

    /// <summary>Points are in document coordinates; output: 256×256 logit mask stretched over the region (best-scoring one).</summary>
    public static async Task<float[]> DecodeAsync(SamEmbedding e, IList<(SKPoint p, bool pos)> pts)
    {
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                DropBg();
                samDec ??= Open("sam2_decoder.onnx");
                int n = pts.Count;
                var coords = new DenseTensor<float>(new[] { 1, n, 2 });
                var labels = new DenseTensor<float>(new[] { 1, n });
                var R = e.Region;
                for (int i = 0; i < n; i++)
                {
                    coords[0, i, 0] = (pts[i].p.X - R.Left) / R.Width * 1024f;
                    coords[0, i, 1] = (pts[i].p.Y - R.Top) / R.Height * 1024f;
                    labels[0, i] = pts[i].pos ? 1 : 0;
                }
                var maskIn = new DenseTensor<float>(new[] { 1, 1, 256, 256 });
                var hasMask = new DenseTensor<float>(new[] { 1 });
                var inputs = new List<NamedOnnxValue>();
                foreach (var name in samDec.InputMetadata.Keys)
                {
                    Tensor<float> v = name switch
                    {
                        var s when s.Contains("embed") => e.Embed,
                        var s when s.Contains("feats_0") => e.Feat0,
                        var s when s.Contains("feats_1") => e.Feat1,
                        var s when s.Contains("coord") => coords,
                        var s when s.Contains("label") => labels,
                        var s when s.Contains("has_mask") => hasMask,
                        var s when s.Contains("mask_input") => maskIn,
                        _ => null
                    };
                    if (v == null) throw new Exception("Unknown model input: " + name);
                    inputs.Add(NamedOnnxValue.CreateFromTensor(name, v));
                }
                using var res = Run(ref samDec, "sam2_decoder.onnx", inputs);
                var outs = res.ToList();
                var masks = outs.First(o => o.Name.Contains("mask")).AsTensor<float>();
                var scoresV = outs.FirstOrDefault(o => !o.Name.Contains("mask") || o.Name.Contains("iou") || o.Name.Contains("score"));
                int k = masks.Dimensions[1], mh = masks.Dimensions[2], mw = masks.Dimensions[3];
                // best mask: by model score, but masks that miss the clicked point or cover the whole area are penalized
                int best = 0;
                if (k > 1)
                {
                    var sc = scoresV?.AsTensor<float>().ToArray() ?? new float[k];
                    var firstPos = pts.FirstOrDefault(q => q.pos);
                    int px = Math.Clamp((int)((firstPos.p.X - R.Left) / R.Width * mw), 0, mw - 1);
                    int py = Math.Clamp((int)((firstPos.p.Y - R.Top) / R.Height * mh), 0, mh - 1);
                    float bestScore = float.MinValue;
                    for (int i = 0; i < Math.Min(k, sc.Length); i++)
                    {
                        int area = 0;
                        for (int y = 0; y < mh; y++) for (int x = 0; x < mw; x++) if (masks[0, i, y, x] > 0) area++;
                        float f = area / (float)(mw * mh);
                        float s = sc[i];
                        if (f > 0.85f) s -= 1f;
                        if (area == 0) s -= 2f;
                        if (masks[0, i, py, px] <= 0) s -= 0.5f;
                        if (s > bestScore) { bestScore = s; best = i; }
                    }
                }
                var outArr = new float[mw * mh];
                for (int y = 0; y < mh; y++) for (int x = 0; x < mw; x++) outArr[y * mw + x] = masks[0, best, y, x];
                if (mw != 256 || mh != 256) return Resize(outArr, mw, mh, 256, 256);
                return outArr;
            });
        }
        finally { gate.Release(); Touch(); }
    }

    static float[] Resize(float[] src, int sw, int sh, int dw, int dh)
    {
        var d = new float[dw * dh];
        for (int y = 0; y < dh; y++) for (int x = 0; x < dw; x++) d[y * dw + x] = Sample(src, sw, sh, (x + 0.5f) * sw / dw - 0.5f, (y + 0.5f) * sh / dh - 0.5f);
        return d;
    }

    public static float Sample(float[] m, int w, int h, float fx, float fy)
    {
        fx = Math.Clamp(fx, 0, w - 1); fy = Math.Clamp(fy, 0, h - 1);
        int x0 = (int)fx, y0 = (int)fy, x1 = Math.Min(w - 1, x0 + 1), y1 = Math.Min(h - 1, y0 + 1);
        float tx = fx - x0, ty = fy - y0;
        float a = m[y0 * w + x0] + (m[y0 * w + x1] - m[y0 * w + x0]) * tx;
        float b = m[y1 * w + x0] + (m[y1 * w + x1] - m[y1 * w + x0]) * tx;
        return a + (b - a) * ty;
    }

    // ===================== background removal =====================

    /// <summary>0..1 foreground mask (S×S), with the whole image stretched to fit.</summary>
    public static async Task<(float[] m, int s)> BackgroundMaskAsync(SKBitmap image)
    {
        await gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                DropSam();
                bgNet ??= Open("birefnet_lite.onnx");
                var inName = bgNet.InputMetadata.Keys.First();
                var dims = bgNet.InputMetadata[inName].Dimensions;
                int S = dims.Length == 4 && dims[2] > 0 ? dims[2] : 1024;
                var t = ToTensor(image, new SKRectI(0, 0, image.Width, image.Height), S);
                using var res = Run(ref bgNet, "birefnet_lite.onnx", new[] { NamedOnnxValue.CreateFromTensor(inName, t) });
                var o = res.First().AsTensor<float>();
                int oh = o.Dimensions[2], ow = o.Dimensions[3];
                var m = new float[ow * oh];
                float mn = float.MaxValue, mx = float.MinValue;
                for (int y = 0; y < oh; y++) for (int x = 0; x < ow; x++)
                {
                    float v = 1f / (1f + MathF.Exp(-o[0, 0, y, x]));
                    m[y * ow + x] = v; if (v < mn) mn = v; if (v > mx) mx = v;
                }
                float span = Math.Max(1e-5f, mx - mn);
                for (int i = 0; i < m.Length; i++) m[i] = (m[i] - mn) / span;
                if (ow != oh) { m = Resize(m, ow, oh, S, S); ow = S; }
                return (m, ow);
            });
        }
        finally { gate.Release(); Touch(); }
    }
}

#if !MAC
/// <summary>
/// Picks the graphics card for DirectML: the one with the most dedicated video memory.
/// On a PC with a built-in (Intel/AMD iGPU) and a separate card, adapter 0 is often the built-in one,
/// whose "video memory" is ordinary RAM — the models then fill several GB of system RAM and run slower.
/// </summary>
static class Gpu
{
    static int? best;
    public static string Name { get; private set; } = "";

    [System.Runtime.InteropServices.DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct DXGI_ADAPTER_DESC1
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow; public int LuidHigh; public uint Flags;
    }

    delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
    delegate int GetDesc1Fn(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

    public static unsafe int BestAdapter()
    {
        if (best is int b) return b;
        best = 0;
        IntPtr factory = IntPtr.Zero;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero) return 0;
            var fvt = *(IntPtr**)factory;
            var enumAdapters1 = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<EnumAdapters1Fn>(fvt[12]); // IDXGIFactory1::EnumAdapters1
            ulong bestMem = 0;
            for (uint i = 0; i < 16; i++)
            {
                if (enumAdapters1(factory, i, out var adapter) < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var avt = *(IntPtr**)adapter;
                    var getDesc1 = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<GetDesc1Fn>(avt[10]); // IDXGIAdapter1::GetDesc1
                    if (getDesc1(adapter, out var d) < 0) continue;
                    if ((d.Flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE
                    ulong mem = (ulong)d.DedicatedVideoMemory;
                    if (mem > bestMem) { bestMem = mem; best = (int)i; Name = d.Description; }
                }
                finally { System.Runtime.InteropServices.Marshal.Release(adapter); }
            }
        }
        catch { best = 0; }
        finally { if (factory != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(factory); }
        return best.Value;
    }
}
#endif
