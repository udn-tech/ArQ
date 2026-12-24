using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class SizesTests
{
    [Theory]
    [InlineData(4000, 3000, 1024, 1024, 768)]   // 4:3 landscape
    [InlineData(3000, 4000, 1024, 768, 1024)]   // portrait
    [InlineData(1920, 1080, 1024, 1024, 576)]   // 16:9
    [InlineData(1920, 1080, 1280, 1280, 720)]
    [InlineData(1000, 1000, 768, 768, 768)]     // square
    [InlineData(1000, 997, 1536, 1536, 1536)]   // nearly square rounds to the long side
    [InlineData(5000, 1000, 512, 512, 96)]      // 102.4 → 96 (the nearest multiple of 16)
    [InlineData(640, 480, 1536, 1536, 1152)]    // upscaling is allowed
    public void LongSideKeepsTheRatioInMultiplesOf16(int w, int h, int longSide, int ew, int eh)
    {
        var s = Sizes.FromLongSide(w, h, longSide);
        Assert.Equal(new ImageSize(ew, eh), s);
        Assert.Equal(0, s.Width % 16);
        Assert.Equal(0, s.Height % 16);
    }

    [Theory]
    [InlineData(1024, 1024, 1024, 1024, 1024)]  // 1 MP, as in the ComfyUI workflows
    [InlineData(512, 342, 1024, 1024, 680)]     // 3:2: 1024 × 688 asked, the exact ratio of the source comes out
    [InlineData(342, 512, 1024, 680, 1024)]
    [InlineData(4000, 3000, 768, 768, 576)]
    [InlineData(1920, 1080, 1280, 1280, 720)]
    public void EditOutputIsTheAreaInTheSourceRatio(int w, int h, int longSide, int ew, int eh)
    {
        Assert.Equal(new ImageSize(ew, eh), Sizes.EditOutput(w, h, longSide));
        var target = Sizes.FromLongSide(w, h, longSide);
        Assert.Equal(target.Pixels / Sizes.Megapixel, Sizes.EditMegapixels(w, h, longSide));
    }

    [Fact]
    public void AllOfferedSizesAreMultiplesOf16()
    {
        foreach (var l in Sizes.LongSides)
            Assert.Equal(0, l % 16);
        foreach (var a in Sizes.T2I)
        {
            Assert.Equal(4, a.Sizes.Length);
            Assert.True(a.Sizes.Zip(a.Sizes.Skip(1)).All(p => p.First.Pixels < p.Second.Pixels), a.Aspect);
            foreach (var s in a.Sizes)
            {
                Assert.Equal(0, s.Width % 16);
                Assert.Equal(0, s.Height % 16);
            }
        }
    }

    [Theory]
    [InlineData(1024L * 1024, 1024)]
    [InlineData(768L * 768, 768)]
    [InlineData(512L * 512, 512)]
    [InlineData(100L, 512)]
    public void RecommendedLongSide(long maxPixels, int expected) => Assert.Equal(expected, Sizes.RecommendedLongSide(maxPixels));

    [Fact]
    public void OneRecommendedSizePerRatio()
    {
        foreach (var a in Sizes.T2I)
            foreach (var tier in MemoryPlan.Tiers)
            {
                var rec = Sizes.RecommendedT2I(a.Aspect, tier.MaxPixels);
                Assert.Single(a.Sizes, s => s == rec);
                Assert.True(rec.Pixels <= tier.MaxPixels);
            }
    }

    [Fact]
    public void Qwen21SizesAreMultiplesOf32WithOneRecommended()
    {
        Assert.Equal(Sizes.T2I.Select(a => a.Aspect), Sizes.T2I21.Select(a => a.Aspect));
        Assert.All(Sizes.LongSides, l => Assert.Equal(0, l % 32));
        foreach (var a in Sizes.T2I21)
        {
            Assert.Equal(4, a.Sizes.Length);
            Assert.True(a.Sizes.Zip(a.Sizes.Skip(1)).All(p => p.First.Pixels < p.Second.Pixels), a.Aspect);
            Assert.All(a.Sizes, s => Assert.Equal((0, 0), (s.Width % 32, s.Height % 32)));
            // the ratio as named, within 5 %
            var ratio = a.Aspect.Split(':').Select(double.Parse).ToArray();
            Assert.All(a.Sizes, s => Assert.InRange(s.Width / (double)s.Height / (ratio[0] / ratio[1]), 0.95, 1.05));
            foreach (var tier in MemoryPlan.Tiers)
                Assert.True(Sizes.RecommendedT2I(a.Aspect, tier.MaxPixels, QwenRuntime.Qwen21).Pixels <= tier.MaxPixels);
        }
        Assert.Equal(new ImageSize(1024, 1024), Sizes.RecommendedT2I("1:1", 1024 * 1024, QwenRuntime.Qwen21));
        Assert.False(Sizes.IsOffered(new ImageSize(1328, 1328), QwenRuntime.Qwen21));
    }

    [Theory]
    [InlineData(1024, 1024, 1024, 1024, 1024)]
    [InlineData(4000, 3000, 1024, 1024, 768)]
    [InlineData(3000, 2000, 1024, 1024, 672)]
    [InlineData(1080, 1920, 1280, 736, 1280)]
    public void Qwen21EditOutput(int w, int h, int longSide, int ew, int eh)
    {
        Assert.Equal(new ImageSize(ew, eh), Sizes.FromLongSide(w, h, longSide, QwenRuntime.Qwen21));
        Assert.Equal(new ImageSize(ew, eh), Sizes.EditOutput(w, h, longSide, QwenRuntime.Qwen21));
    }

    [Fact]
    public void ParseSizes()
    {
        Assert.True(ImageSize.TryParse("1024x768", out var a));
        Assert.Equal(new ImageSize(1024, 768), a);
        Assert.True(ImageSize.TryParse("1024 × 768", out var b));
        Assert.Equal(a, b);
        Assert.False(ImageSize.TryParse("big", out _));
    }
}
