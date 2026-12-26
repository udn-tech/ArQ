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
    }

    [Fact]
    public void TiersAreTheMeasuredOnes()
    {
        Assert.Equal([16, 12, 0], MemoryPlan.Tiers.Select(t => t.MinVramGB));
    }
}
