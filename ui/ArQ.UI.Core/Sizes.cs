namespace ArQ.UI.Core;

public enum Mode
{
    Edit,
    T2I,

    /// <summary>A Wan 2.2 video, from text or (with a source image) from an image.</summary>
    Video,
}

public sealed record ImageSize(int Width, int Height)
{
    public long Pixels => (long)Width * Height;

    public override string ToString() => $"{Width} × {Height}";

    /// <summary>"1024x768" (also accepts × and *).</summary>
    public static bool TryParse(string? text, out ImageSize size)
    {
        size = new ImageSize(0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var parts = text.Replace('×', 'x').Replace('*', 'x').Replace(" ", "").Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h))
            return false;
        size = new ImageSize(w, h);
        return true;
    }
}

public sealed record AspectSizes(string Aspect, ImageSize[] Sizes);

/// <summary>The fixed sizes offered in the window, and how the edit size follows the source image.</summary>
public static class Sizes
{
    /// <summary>Qwen-Image works on 8× latents in 2×2 patches, so sides are multiples of 16.</summary>
    public const int Step = 16;

    /// <summary>Qwen-Image 2.1 works on 16× latents in 2×2 patches, so sides are multiples of 32.</summary>
    public const int Step21 = 32;

    public static int StepOf(QwenRuntime runtime) => runtime == QwenRuntime.Qwen21 ? Step21 : Step;

    /// <summary>Long sides offered for editing (I2I): multiples of 16 and of 32.</summary>
    public static readonly int[] LongSides = [512, 768, 1024, 1280, 1536];

    /// <summary>Sizes offered for text to image, by aspect ratio. Every side is a multiple of 16; the largest is the
    /// Qwen-Image size of that ratio (about 1.6 MP).</summary>
    public static readonly AspectSizes[] T2I =
    [
        new("1:1", [new(512, 512), new(768, 768), new(1024, 1024), new(1328, 1328)]),
        new("4:3", [new(576, 432), new(832, 624), new(1152, 864), new(1472, 1104)]),
        new("3:4", [new(432, 576), new(624, 832), new(864, 1152), new(1104, 1472)]),
        new("3:2", [new(624, 416), new(912, 608), new(1248, 832), new(1584, 1056)]),
        new("2:3", [new(416, 624), new(608, 912), new(832, 1248), new(1056, 1584)]),
        new("16:9", [new(640, 368), new(1024, 576), new(1344, 768), new(1664, 928)]),
        new("9:16", [new(368, 640), new(576, 1024), new(768, 1344), new(928, 1664)]),
    ];

    /// <summary>The same for Qwen-Image 2.1: every side is a multiple of 32, the ratios within 5 %.</summary>
    public static readonly AspectSizes[] T2I21 =
    [
        new("1:1", [new(512, 512), new(768, 768), new(1024, 1024), new(1280, 1280)]),
        new("4:3", [new(576, 448), new(896, 672), new(1152, 864), new(1408, 1056)]),
        new("3:4", [new(448, 576), new(672, 896), new(864, 1152), new(1056, 1408)]),
        new("3:2", [new(608, 416), new(960, 640), new(1248, 832), new(1536, 1024)]),
        new("2:3", [new(416, 608), new(640, 960), new(832, 1248), new(1024, 1536)]),
        new("16:9", [new(672, 384), new(1024, 576), new(1344, 768), new(1664, 928)]),
        new("9:16", [new(384, 672), new(576, 1024), new(768, 1344), new(928, 1664)]),
    ];

    public static AspectSizes[] T2ISizes(QwenRuntime runtime) => runtime == QwenRuntime.Qwen21 ? T2I21 : T2I;

    public static AspectSizes Aspect(string aspect, QwenRuntime runtime = QwenRuntime.Qwen25xx) =>
        T2ISizes(runtime).FirstOrDefault(a => a.Aspect == aspect) ?? T2ISizes(runtime)[0];

    public static int RoundToStep(double value, int step = Step) =>
        Math.Max(step, (int)Math.Round(value / step, MidpointRounding.AwayFromZero) * step);

    /// <summary>The size chosen for editing: the long side as chosen, the short side from the source's ratio
    /// (rounded to a multiple of 16, for Qwen-Image 2.1 of 32). Its area is what the edit makes (<see cref="EditOutput"/>).</summary>
    public static ImageSize FromLongSide(int sourceWidth, int sourceHeight, int longSide, QwenRuntime runtime = QwenRuntime.Qwen25xx)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentException("the source image has no size");
        var step = StepOf(runtime);
        if (longSide % step != 0)
            throw new ArgumentException($"the long side must be a multiple of {step}");
        if (sourceWidth >= sourceHeight)
            return new ImageSize(longSide, Math.Min(longSide, RoundToStep(longSide * (double)sourceHeight / sourceWidth, step)));
        return new ImageSize(Math.Min(longSide, RoundToStep(longSide * (double)sourceWidth / sourceHeight, step)), longSide);
    }

    /// <summary>One megapixel as ComfyUI and sd-server count it (1024 × 1024).</summary>
    public const double Megapixel = 1024.0 * 1024.0;

    /// <summary>The area (megapixels) of an edit at this long side: the area of <see cref="FromLongSide"/>. W × H are
    /// multiples of 16, so the value is exact in binary (k / 4096). 1024 × 1024 is 1.0, as in the ComfyUI workflows.</summary>
    public static double EditMegapixels(int sourceWidth, int sourceHeight, int longSide, QwenRuntime runtime = QwenRuntime.Qwen25xx) =>
        FromLongSide(sourceWidth, sourceHeight, longSide, runtime).Pixels / Megapixel;

    /// <summary>The size sd-server makes from ImageScaleToTotalPixels(megapixels, resolution_steps 1) → VAEEncode:
    /// the source scaled to the area keeping its ratio, each side rounded, then cut down to a multiple of 8
    /// (arq_workflow.hpp area_size and crop_to_8). Within 8 px of <see cref="FromLongSide"/>.</summary>
    public static ImageSize ScaledToTotalPixels(int sourceWidth, int sourceHeight, double megapixels, QwenRuntime runtime = QwenRuntime.Qwen25xx)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentException("the source image has no size");
        var scale = Math.Sqrt(megapixels * Megapixel / ((double)sourceWidth * sourceHeight));
        // Qwen-Image 2.1: ImageScaleToTotalPixels(resolution_steps 32), each side rounded to a multiple of 32
        if (runtime == QwenRuntime.Qwen21)
            return new ImageSize(RoundToStep(sourceWidth * scale, Step21), RoundToStep(sourceHeight * scale, Step21));
        static int Side(double v) => (int)Math.Round(v, MidpointRounding.ToEven) / 8 * 8;
        return new ImageSize(Side(sourceWidth * scale), Side(sourceHeight * scale));
    }

    /// <summary>The size an edit comes out at (what the window shows).</summary>
    public static ImageSize EditOutput(int sourceWidth, int sourceHeight, int longSide, QwenRuntime runtime = QwenRuntime.Qwen25xx) =>
        ScaledToTotalPixels(sourceWidth, sourceHeight, EditMegapixels(sourceWidth, sourceHeight, longSide, runtime), runtime);

    /// <summary>The largest long side whose square fits in maxPixels (the smallest one if none fits).</summary>
    public static int RecommendedLongSide(long maxPixels)
    {
        var fit = LongSides.Where(l => (long)l * l <= maxPixels).ToArray();
        return fit.Length > 0 ? fit.Max() : LongSides[0];
    }

    /// <summary>The largest size of the ratio that fits in maxPixels (the smallest one if none fits).</summary>
    public static ImageSize RecommendedT2I(string aspect, long maxPixels, QwenRuntime runtime = QwenRuntime.Qwen25xx)
    {
        var sizes = Aspect(aspect, runtime).Sizes;
        var fit = sizes.Where(s => s.Pixels <= maxPixels).ToArray();
        return fit.Length > 0 ? fit.MaxBy(s => s.Pixels)! : sizes[0];
    }

    public static bool IsOffered(ImageSize size, QwenRuntime runtime = QwenRuntime.Qwen25xx) =>
        T2ISizes(runtime).Any(a => a.Sizes.Contains(size));
}
