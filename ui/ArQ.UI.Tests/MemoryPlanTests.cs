using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class MemoryPlanTests
{
    const double B50ListDevices = 16653 / 1024.0;          // sd-server --list-devices: 16653M
    const double B50Registry = 16993222656 / MemoryPlan.GiB; // HardwareInformation.qwMemorySize
    const double Gpu12 = 12216 / 1024.0;
    const double Gpu8 = 8128 / 1024.0;

    [Theory]
    [InlineData(B50ListDevices, 16, 14)]
    [InlineData(B50Registry, 16, 14)]
    [InlineData(Gpu12, 12, 10)]
    [InlineData(Gpu8, 8, 6)]
    [InlineData(24.0, 24, 22)]
    [InlineData(0.0, 0, 1)]
    public void VramLimitLeavesTheScratch(double vram, int nominal, int limit)
    {
        Assert.Equal(nominal, MemoryPlan.NominalGB(vram));
        Assert.Equal(limit, MemoryPlan.VramLimitGiB(vram));
    }

    [Fact]
    public void B50Recommends1MP()
    {
        Assert.Equal(1024, Sizes.RecommendedLongSide(MemoryPlan.RecommendedMaxPixels(B50ListDevices)));
        Assert.Equal(new ImageSize(1024, 1024), Sizes.RecommendedT2I("1:1", MemoryPlan.RecommendedMaxPixels(B50ListDevices)));
        Assert.Equal(new ImageSize(1344, 768), Sizes.RecommendedT2I("16:9", MemoryPlan.RecommendedMaxPixels(B50Registry)));
    }

    [Fact]
    public void Vram12GBRecommends768()
    {
        var px = MemoryPlan.RecommendedMaxPixels(Gpu12);
        Assert.Equal(768L * 768, px);
        Assert.Equal(768, Sizes.RecommendedLongSide(px));
        Assert.Equal(new ImageSize(768, 768), Sizes.RecommendedT2I("1:1", px));
        Assert.Equal(new ImageSize(1024, 576), Sizes.RecommendedT2I("16:9", px));
        Assert.Equal(new ImageSize(832, 624), Sizes.RecommendedT2I("4:3", px));
        Assert.Equal(new ImageSize(608, 912), Sizes.RecommendedT2I("2:3", px));
    }

    [Fact]
    public void Vram8GBRecommends512()
    {
        var px = MemoryPlan.RecommendedMaxPixels(Gpu8);
        Assert.Equal(512L * 512, px);
        Assert.Equal(512, Sizes.RecommendedLongSide(px));
        Assert.Equal(new ImageSize(512, 512), Sizes.RecommendedT2I("1:1", px));
        Assert.Equal(new ImageSize(640, 368), Sizes.RecommendedT2I("16:9", px));
        Assert.Equal(new ImageSize(432, 576), Sizes.RecommendedT2I("3:4", px));
    }

    // file sizes on the test PC (GiB)
    static long G(double gib) => (long)(gib * MemoryPlan.GiB);
    static readonly long T2ISet = G(19.03) + G(8.74) + G(0.24); // 2512 + TE + VAE
    static readonly long Aio = G(26.48);
    static readonly long StyleLora = G(0.55);
    const double TestPcFree = 54937 / 1024.0; // available on the test PC at idle (MB → GiB)

    [Theory]
    [InlineData(TestPcFree, 51)]  // 53.6 − 2 outside the limit (no margin, no LoRA cap)
    [InlineData(23.5, 21)]        // with another sd-server holding its weights
    [InlineData(9.0, 7)]          // with another app holding 45 GB
    [InlineData(4.0, 2)]
    public void RamLimitFromTheFreeMemory(double free, int limit) =>
        Assert.Equal(limit, MemoryPlan.RamLimitFromFreeGiB(free));

    [Fact]
    public void TestPc64GBGetsMoreThanTheOld42()
    {
        var plan = MemoryPlan.RamLimitGiB(TestPcFree);
        Assert.Equal(51, plan.LimitGiB);
        Assert.Equal(TestPcFree, plan.AvailableGiB);
        Assert.True(plan.LimitGiB > 42);
        Assert.False(MemoryPlan.CheckRam(T2ISet, 0, plan.LimitGiB).IsShort);
        Assert.False(MemoryPlan.CheckRam(Aio, StyleLora, plan.LimitGiB).IsShort);
        Assert.False(MemoryPlan.CheckRam(T2ISet, StyleLora, plan.LimitGiB).IsShort);
        var aio = MemoryPlan.CheckRam(Aio, 0, plan.LimitGiB);
        Assert.Equal(0, aio.ExtraSecondsPerStep);
        Assert.Equal(48, aio.NeededRamNoLoraGB);
        Assert.Equal(48, aio.NeededRamWithLoraGB);
        Assert.Equal(48, MemoryPlan.CheckRam(T2ISet, StyleLora, plan.LimitGiB).NeededRamWithLoraGB);
    }

    [Fact]
    public void LittleFreeMemoryGivesASmallLimitNotTheFormula()
    {
        // the same 64 GB PC while other apps hold 45 GB: the free memory decides, not the installed size
        var plan = MemoryPlan.RamLimitGiB(9.0);
        Assert.Equal(7, plan.LimitGiB);
        var c = MemoryPlan.CheckRam(Aio, 0, plan.LimitGiB);
        Assert.True(c.IsShort);
        Assert.Equal(26.48 - 7, c.ShortGiB, 2);
    }

    [Fact]
    public void LargerWeightsUseTheFreeMemory()
    {
        // bigger model files (BF16) on a 128 GB PC
        var plan = MemoryPlan.RamLimitGiB(120.0);
        Assert.Equal(118, plan.LimitGiB);
        Assert.False(MemoryPlan.CheckRam(G(47.2), 0, plan.LimitGiB).IsShort);
    }

    [Fact]
    public void OnlyWhatTheStepsUseHasToFit()
    {
        // the 2511 BF16 set: 38.05 + 8.74 + 0.24 GiB, 25.24 of them read by every step
        long set = G(38.05) + G(8.74) + G(0.24), step = G(25.24), lora = G(0.79);
        var full = MemoryPlan.CheckRam(set, lora, 51, step);
        Assert.False(full.IsShort || full.TakesTurns);
        var turns = MemoryPlan.CheckRam(set, lora, 28, step);
        Assert.True(turns.TakesTurns);
        Assert.False(turns.IsShort);
        Assert.Equal(0, turns.ExtraSecondsPerStep);
        Assert.Equal(26.03, turns.StepGiB, 2);
        var small = MemoryPlan.CheckRam(set, lora, 12, step);
        Assert.True(small.IsShort);
        Assert.False(small.TakesTurns);
        Assert.Equal(14.03, small.ShortGiB, 2);
        Assert.Equal(9.4, small.ExtraSecondsPerStep, 1); // measured with a LoRA: 16.5 s per step against 6.7
    }

    [Fact]
    public void Ram16GBIsShortAndSaysHowSlow()
    {
        var plan = MemoryPlan.RamLimitGiB(15.7 - MemoryPlan.IdleUseGiB);
        Assert.Equal(5, plan.LimitGiB);
        var c = MemoryPlan.CheckRam(T2ISet, 0, plan.LimitGiB);
        Assert.True(c.IsShort);
        Assert.Equal(5, c.LimitGiB);
        Assert.Equal(23.01, c.ShortGiB, 2);
        // 23.01 GiB = 24.71 GB at 1.6 GB/s
        Assert.Equal(15.4, c.ExtraSecondsPerStep, 1);
        Assert.Equal(48, c.NeededRamNoLoraGB);
        Assert.Equal(48, c.NeededRamWithLoraGB);
    }

    [Theory]
    [InlineData(26.48, 48)]
    [InlineData(28.01, 48)]
    [InlineData(32.0, 48)]
    [InlineData(36.0, 48)]
    [InlineData(37.0, 64)]
    [InlineData(47.2, 64)]
    [InlineData(55.0, 96)]
    public void NeededRamLeavesWindowsAndTheOutsidePart(double weights, int gb) =>
        Assert.Equal(gb, MemoryPlan.NeededRamGB(weights));

    /// <summary>The same limits as sd-server: 2.1 keeps 2 GiB of --max-ram for reading, and little to win changes nothing.</summary>
    [Theory]
    [InlineData(25.4, 13.5, 26, QwenRuntime.Qwen25xx, false)]
    [InlineData(25.4, 13.5, 25, QwenRuntime.Qwen25xx, true)]
    [InlineData(13.3, 7.1, 16, QwenRuntime.Qwen21, false)]
    [InlineData(13.3, 7.1, 15, QwenRuntime.Qwen21, true)]
    [InlineData(20.0, 19.0, 8, QwenRuntime.Qwen25xx, false)]
    public void EightBitWeightsOnlyWhenAStepDoesNotFit(double step, double packed, int limit, QwenRuntime runtime, bool held) =>
        Assert.Equal(held, MemoryPlan.Holds8Bit(G(step), G(packed), limit, runtime));

    [Fact]
    public void TiersAreTheMeasuredOnes()
    {
        Assert.Equal([16, 12, 0], MemoryPlan.Tiers.Select(t => t.MinVramGB));
        Assert.Equal(1.6, MemoryPlan.DiskReadGBps);
    }
}
