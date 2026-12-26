namespace ArQ.UI.Core;

/// <summary>One row of the table of recommended maximum sizes by VRAM.</summary>
/// <param name="MinVramGB">Applies from this VRAM (nominal GB, rounded) upward.</param>
/// <param name="MaxPixels">The largest image (pixels) that fits without spilling, as measured on an Arc Pro B50 (16 GB).</param>
/// <param name="Basis">Where the number comes from.</param>
public sealed record VramTier(int MinVramGB, long MaxPixels, string Basis);

/// <summary>What the chosen weights need against the main-memory limit.</summary>
/// <param name="WeightsGiB">All the files.</param>
/// <param name="StepGiB">What every sampling step reads (<see cref="ModelScanner.StepBytes(ModelFile)"/>, and the LoRA).</param>
/// <param name="ShortGiB">What each step reads from disk again: the part of StepGiB over the limit.</param>
public sealed record RamCheck(
    double WeightsGiB,
    double StepGiB,
    int LimitGiB,
    double ShortGiB,
    double ExtraSecondsPerStep,
    int NeededRamNoLoraGB,
    int NeededRamWithLoraGB)
{
    public bool IsShort => ShortGiB > 0;

    /// <summary>The steps run from RAM, but the text encoder and the model take turns in it, so a part is read from disk
    /// again between images.</summary>
    public bool TakesTurns => !IsShort && WeightsGiB > LimitGiB;
}

/// <summary>The --max-ram chosen when sd-server starts.</summary>
/// <param name="LimitGiB">--max-ram.</param>
/// <param name="AvailableGiB">The memory free just before sd-server started.</param>
public sealed record RamLimit(int LimitGiB, double AvailableGiB);

/// <summary>The --max-vram / --max-ram limits and the recommended sizes. The user never sets these.</summary>
public static class MemoryPlan
{
    /// <summary>VRAM left for the compute scratch and pool (outside --max-vram). B50: 16653 MiB → SYCL0=14.</summary>
    public const double VramReserveGiB = 1.75;

    /// <summary>What sd-server keeps in RAM outside --max-ram (buffers, the runtime). Measured on the test PC with the
    /// 1MP edit: the working set was 0.9–1.7 GiB above the weights or the limit.
    /// sd-server reads the weights up to --max-ram as soon as it starts and holds that RAM (v0.17.0), so the limit is
    /// everything free but this: no margin and no cap.</summary>
    public const double OutsideLimitGiB = 2.0;

    /// <summary>What Windows and the usual apps take on the test PC at idle (63,093 MB visible, about 55,000 MB available).
    /// Only for the guide "how much RAM runs without reading from disk".</summary>
    public const double IdleUseGiB = 8.0;

    /// <summary>Reading weights that do not fit in RAM again from disk: the NVMe SSD of the test PC read 1.6 GB/s uncached.</summary>
    public const double DiskReadGBps = 1.6;

    /// <summary>Recommended maximum sizes by VRAM (measured on an Arc Pro B50: 1MP takes 14.5–15.6 GB while sampling with SYCL0=14;
    /// 720×720 takes 11.0–11.3 GB with SYCL0=8).</summary>
    public static readonly VramTier[] Tiers =
    [
        new(16, 1024L * 1024, "1MP: 14.5–15.6 GB while sampling (SYCL0=14)"),
        new(12, 768L * 768, "720×720: 11.0–11.3 GB while sampling (SYCL0=8)"),
        new(0, 512L * 512, "below 12 GB: the smallest sizes"),
    ];

    /// <summary>The RAM sizes people buy, for "how much RAM runs without a shortfall".</summary>
    public static readonly int[] RamSizesGB = [8, 16, 24, 32, 48, 64, 96, 128, 192, 256, 384, 512];

    public const double GiB = 1024.0 * 1024 * 1024;

    public static int NominalGB(double gib) => (int)Math.Round(gib, MidpointRounding.AwayFromZero);

    /// <summary>Qwen-Image 2.1 needs this much more outside --max-vram: its text encoder (Qwen3-VL 8B) and its VAE take
    /// larger scratch buffers. On the B50 SYCL0=14 ended with OUT_OF_DEVICE_MEMORY while the text encoder loaded; 13 runs.</summary>
    public const double ExtraVramReserve21GiB = 1.0;

    /// <summary>--max-vram for the device: the VRAM minus the compute scratch.</summary>
    public static int VramLimitGiB(double vramGiB, QwenRuntime runtime = QwenRuntime.Qwen25xx) =>
        Math.Max(1, (int)Math.Floor(vramGiB - VramReserveGiB - (runtime == QwenRuntime.Qwen21 ? ExtraVramReserve21GiB : 0)));

    /// <summary>--max-ram: what is free when sd-server starts (GlobalMemoryStatusEx ullAvailPhys) minus what sd-server
    /// uses outside the limit.</summary>
    public static int RamLimitFromFreeGiB(double availableGiB) =>
        Math.Max(2, (int)Math.Floor(availableGiB - OutsideLimitGiB));

    public static RamLimit RamLimitGiB(double availableGiB) => new(RamLimitFromFreeGiB(availableGiB), availableGiB);

    public static VramTier Tier(double vramGiB)
    {
        var gb = NominalGB(vramGiB);
        return Tiers.First(t => gb >= t.MinVramGB);
    }

    public static long RecommendedMaxPixels(double vramGiB) => Tier(vramGiB).MaxPixels;

    /// <summary>Compare the chosen weights (model files + LoRA files) with the --max-ram limit.</summary>
    /// <param name="stepBytes">The model bytes every step reads; all of modelBytes when not known.
    /// Measured with a 38 GiB BF16 model (25 GiB per step): limits of 24 to 28 ran as fast as 52, 12 read 9 to 15 GB per step.</param>
    public static RamCheck CheckRam(long modelBytes, long loraBytes, int limitGiB, long? stepBytes = null)
    {
        var models = modelBytes / GiB;
        var loras = loraBytes / GiB;
        var weights = models + loras;
        var step = Math.Min(modelBytes, stepBytes ?? modelBytes) / GiB + loras;
        var shortGiB = Math.Max(0, step - limitGiB);
        var seconds = shortGiB * GiB / 1e9 / DiskReadGBps;
        return new RamCheck(
            weights,
            step,
            limitGiB,
            shortGiB,
            seconds,
            NeededRamGB(models),
            NeededRamGB(models + Math.Max(loras, TypicalLoraGiB)));
    }

    /// <summary>The part of --max-ram the Qwen-Image 2.1 engine keeps free for the weights being read.</summary>
    public const int ReadAhead21GiB = 2;

    /// <summary>Whether sd-server will hold the weights as 8-bit with the precision "auto": the same rule as its own
    /// (arq_weights.hpp), for the guide before the first image.</summary>
    /// <param name="stepBytes">What every step reads of the model, as it is in the file.</param>
    /// <param name="step8BitBytes">The same with 8-bit weights.</param>
    public static bool Holds8Bit(long stepBytes, long step8BitBytes, int limitGiB, QwenRuntime runtime) =>
        Precisions.Worth(step8BitBytes, stepBytes) && stepBytes > (limitGiB - (runtime == QwenRuntime.Qwen21 ? ReadAhead21GiB : 0)) * GiB;

    /// <summary>When no LoRA is chosen yet, "with a LoRA" assumes one of this size (the one used in tests is 0.55 GB).</summary>
    public const double TypicalLoraGiB = 0.5;

    /// <summary>The smallest RAM size whose limit holds the weights when Windows and the usual apps take
    /// <see cref="IdleUseGiB"/> of it.</summary>
    public static int NeededRamGB(double weightsGiB, double idleUseGiB = IdleUseGiB)
    {
        foreach (var gb in RamSizesGB)
            if (RamLimitFromFreeGiB(gb * UsableShare - idleUseGiB) >= weightsGiB)
                return gb;
        return RamSizesGB[^1];
    }

    /// <summary>Windows shows a little less than the installed RAM (64 GB → 61.6 GiB on the test PC).</summary>
    public const double UsableShare = 61.6 / 64.0;
}
