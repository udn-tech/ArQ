namespace ArQ.UI.Core;

/// <summary>One row of the table of recommended maximum sizes by VRAM.</summary>
/// <param name="MinVramGB">Applies from this VRAM (nominal GB, rounded) upward.</param>
/// <param name="MaxPixels">The largest image (pixels) that fits without spilling, as measured on an Arc Pro B50 (16 GB).</param>
/// <param name="Basis">Where the number comes from.</param>
public sealed record VramTier(int MinVramGB, long MaxPixels, string Basis);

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

    /// <summary>Recommended maximum sizes by VRAM (measured on an Arc Pro B50: 1MP takes 14.5–15.6 GB while sampling with SYCL0=14;
    /// 720×720 takes 11.0–11.3 GB with SYCL0=8).</summary>
    public static readonly VramTier[] Tiers =
    [
        new(16, 1024L * 1024, "1MP: 14.5–15.6 GB while sampling (SYCL0=14)"),
        new(12, 768L * 768, "720×720: 11.0–11.3 GB while sampling (SYCL0=8)"),
        new(0, 512L * 512, "below 12 GB: the smallest sizes"),
    ];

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
}
