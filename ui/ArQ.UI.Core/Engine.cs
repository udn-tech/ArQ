using System.Globalization;
using System.Text.RegularExpressions;

namespace ArQ.UI.Core;

/// <summary>The Intel GPU sd-server sees as SYCL0.</summary>
public sealed record GpuInfo(string Name, double VramGiB);

/// <summary>How ArQ UI starts sd-server (the same settings as scripts/pack/start_server.bat).</summary>
public static partial class EngineLaunch
{
    public const int DefaultPort = 7861;
    public const string Device = "SYCL0";
    public const string ExeName = "sd-server.exe";
    public const string ExeName21 = "sd-server-qwen21.exe";

    /// <summary>The sd-server of a runtime. Both lie in the same folder and share the oneAPI DLLs; only one runs at a time.</summary>
    public static string ExeNameFor(QwenRuntime runtime) => runtime == QwenRuntime.Qwen21 ? ExeName21 : ExeName;

    /// <summary>Folders (under the app folder) where sd-server.exe is looked for, in order.</summary>
    public static readonly string[] ExeFolders = ["engine", "."];

    /// <summary>sd-server listens on 127.0.0.1 only (it has no key). Weights stay in RAM (--weight-residency-ttl -1).
    /// With a preload file (the body of /arq/v1/workflow), sd-server reads that workflow's weights up to --max-ram before
    /// the first job and holds that RAM.</summary>
    public static List<string> Arguments(int port, string modelRoot, string outputDir, int maxRamGiB, int maxVramGiB, string? preload = null)
    {
        List<string> args =
        [
            "-l", "127.0.0.1",
            "--listen-port", port.ToString(CultureInfo.InvariantCulture),
            "--model-dir", modelRoot,
            "--output-dir", outputDir,
            "--weight-residency-ttl", "-1",
            "--max-ram", maxRamGiB.ToString(CultureInfo.InvariantCulture),
            "--max-vram", $"{Device}={maxVramGiB.ToString(CultureInfo.InvariantCulture)}",
        ];
        if (!string.IsNullOrEmpty(preload))
            args.AddRange(["--arq-preload", preload]);
        return args;
    }

    /// <summary>The environment: the first Level Zero GPU, and the plain pool (VMM does not give VRAM back on Windows).</summary>
    public static readonly IReadOnlyDictionary<string, string> Environment = new Dictionary<string, string>
    {
        ["ONEAPI_DEVICE_SELECTOR"] = "level_zero:0",
        ["GGML_SYCL_ENABLE_VMM"] = "0",
    };

    public const string ModCache = "mod-cache";
    public const string DriverCache = "gpu-cache";

    /// <summary>Keeps the caches of sd-server (its own values, and the kernels the Intel driver has compiled) in the data
    /// folder, which has to be its working directory: the names are relative because sd-server and the driver do not read
    /// every letter of a path from the environment. Off when nothing can be written there: they would be tried
    /// elsewhere then (the driver's in %LOCALAPPDATA%).</summary>
    public static IReadOnlyDictionary<string, string> CacheEnvironment(bool canWrite) => canWrite
        ? new Dictionary<string, string> { ["ARQ_MOD_CACHE_DIR"] = ModCache, ["NEO_CACHE_DIR"] = DriverCache }
        : new Dictionary<string, string> { ["ARQ_MOD_DISK"] = "0", ["NEO_CACHE_PERSISTENT"] = "0" };

    public static List<string> ListDevicesArguments() => ["--list-devices"];

    /// <summary>Reads `sd-server --list-devices`: the "SYCL0 name" line and the SYCL table's global memory (MiB).</summary>
    public static GpuInfo? ParseListDevices(string output)
    {
        string? name = null, tableName = null;
        double? mib = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = Sycl0Line().Match(line);
            if (m.Success && name == null)
                name = m.Groups[1].Value.Trim();
            var t = TableRow().Match(line);
            if (t.Success && mib == null)
            {
                var cells = line.Split('|').Select(c => c.Trim()).ToArray();
                foreach (var c in cells)
                {
                    var mm = MemCell().Match(c);
                    if (mm.Success)
                    {
                        mib = double.Parse(mm.Groups[1].Value, CultureInfo.InvariantCulture);
                        if (cells.Length > 3)
                            tableName = cells[3];
                        break;
                    }
                }
            }
        }
        name ??= tableName;
        if (name == null || mib == null)
            return null;
        return new GpuInfo(name, mib.Value / 1024.0);
    }

    [GeneratedRegex(@"^SYCL0\s+(.+)$")]
    private static partial Regex Sycl0Line();

    [GeneratedRegex(@"^\|\s*0\|\s*\[level_zero:gpu:0\]")]
    private static partial Regex TableRow();

    [GeneratedRegex(@"^(\d+)M$")]
    private static partial Regex MemCell();

    /// <summary>The driver gave the GPU up (a hang, a driver update, or memory it could not map). sd-server ends; the next
    /// start has the GPU again.</summary>
    public static bool IsDeviceLost(string? text) =>
        !string.IsNullOrEmpty(text) && text.Contains("DEVICE_LOST", StringComparison.OrdinalIgnoreCase);

    /// <summary>Errors that mean the GPU ran out of memory (the window then asks to free some or for a smaller size).</summary>
    public static bool IsOutOfDeviceMemory(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains("OUT_OF_DEVICE_MEMORY", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("out of device memory", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("UR_RESULT_ERROR_OUT_OF_RESOURCES", StringComparison.OrdinalIgnoreCase));
}
