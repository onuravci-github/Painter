using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Painter;

/// <summary>AI on the Mac's graphics chip through CoreML. Any failure makes AI.Open and AI.Run fall back to the processor by themselves.</summary>
static class MacAI
{
    /// <summary>Models that failed on CoreML: they stay on the processor until Painter is closed.</summary>
    public static readonly HashSet<string> ProcessorOnly = new();
    /// <summary>Models that are open on CoreML and still have to prove themselves at every run.</summary>
    public static readonly HashSet<string> OnChip = new();

    /// <summary>CoreML's prepared copies of the models (made on first use, can be deleted any time).</summary>
    static string Cache => AppPaths.IsTestData ? Path.Combine(AppPaths.Local, "coreml") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "Creaps.Painter", "coreml");

    public static void UseCoreMl(SessionOptions o, string file)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("CoreML needs macOS");
        // Intel Macs: the processor is the more dependable choice (CoreML there runs on the CPU or an old graphics chip)
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64) throw new PlatformNotSupportedException("CoreML is used on Apple Silicon only");
        if (ProcessorOnly.Contains(file)) throw new InvalidOperationException(AI.LastError ?? "CoreML failed before");
        Directory.CreateDirectory(Cache);
        o.AppendExecutionProvider("CoreML", new Dictionary<string, string> { ["ModelFormat"] = "MLProgram", ["MLComputeUnits"] = "CPUAndGPU", ["RequireStaticInputShapes"] = "1", ["EnableOnSubgraphs"] = "0", ["ModelCacheDirectory"] = Cache });
    }

    /// <summary>Numbers that are all finite and not all the same: anything else means the chip could not calculate this model.</summary>
    public static bool Usable(IEnumerable<DisposableNamedOnnxValue> outputs)
    {
        foreach (var o in outputs)
        {
            var span = o.AsTensor<float>().ToDenseTensor().Buffer.Span;
            float min = float.MaxValue, max = float.MinValue;
            foreach (var v in span) { if (!float.IsFinite(v)) return false; if (v < min) min = v; if (v > max) max = v; }
            if (span.Length > 16 && max - min < 1e-6f) return false;
        }
        return true;
    }
}
