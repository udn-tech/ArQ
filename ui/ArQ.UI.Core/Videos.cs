using System.Text.RegularExpressions;

namespace ArQ.UI.Core;

/// <summary>How a video is made: which Wan 2.2 model, and in how many steps.</summary>
public enum VideoWay
{
    /// <summary>The 14B pair (high noise, then low noise) with the 4-step LoRAs: 4 steps, CFG 1.</summary>
    Quick14B,

    /// <summary>The 14B pair without a LoRA: 20 steps, CFG 3.5.</summary>
    Full14B,

    /// <summary>The 5B model: 20 steps, CFG 5, 24 frames a second.</summary>
    Small5B,
}

public enum VideoShape
{
    Wide,
    Tall,
    Square,
}

public enum VideoSize
{
    Small,
    Standard,
}

/// <summary>What a video request has more than an image: the models of both passes and the time.</summary>
public sealed record VideoPlan(VideoWay Way, int Frames, int Fps)
{
    /// <summary>The low noise model, and the LoRAs of both (14B; empty: none).</summary>
    public string LowModel { get; init; } = "";

    public string Lora { get; init; } = "";
    public string LowLora { get; init; } = "";
}

/// <summary>The choices for videos and the values behind them. The steps, CFG, shift, frames a second and the largest size
/// and length of each way are those of the official ComfyUI workflows (tests/workflows/official_wan22_*.json).</summary>
public static class Videos
{
    public static readonly VideoWay[] Ways = [VideoWay.Quick14B, VideoWay.Full14B, VideoWay.Small5B];

    // what the tab starts with: the values of the official workflows as far as a video takes minutes, not hours, on the
    // Arc Pro B50 (see VideoTime)
    public const VideoWay DefaultWay = VideoWay.Quick14B;
    public const VideoSize DefaultSize = VideoSize.Standard;
    public const int DefaultSeconds = 5;

    /// <summary>The name of a way in the settings and the API.</summary>
    public static string Key(VideoWay w) => w switch { VideoWay.Quick14B => "14b-4steps", VideoWay.Full14B => "14b-20steps", _ => "5b" };

    public static string Key(VideoShape s) => s switch { VideoShape.Wide => "16:9", VideoShape.Tall => "9:16", _ => "1:1" };

    public static string Key(VideoSize s) => s == VideoSize.Small ? "small" : "standard";

    static T? Parse<T>(string? key, IEnumerable<T> all, Func<T, string> name) where T : struct
    {
        foreach (var v in all)
            if (string.Equals(name(v), key, StringComparison.OrdinalIgnoreCase))
                return v;
        return null;
    }

    public static VideoWay? ParseWay(string? key) => Parse(key, Ways, Key);

    public static VideoShape? ParseShape(string? key) => Parse(key, Enum.GetValues<VideoShape>(), Key);

    public static VideoSize? ParseSize(string? key) => Parse(key, Enum.GetValues<VideoSize>(), Key);

    public static bool Is14B(VideoWay w) => w != VideoWay.Small5B;

    public static int Steps(VideoWay w) => w == VideoWay.Quick14B ? 4 : 20;

    /// <summary>How many steps fast mode leaves out, counted as fast_skips of arq_wan_workflow.hpp does: none of the first
    /// 30% (14B: 35%), not the last one and not the first one of each model, and two after each computed one in between. With few steps
    /// (4) none: then only the LoRA is computed in a shorter way.</summary>
    public static int Skipped(VideoWay w, int steps)
    {
        if (steps < 16)
            return 0;
        var (count, row) = (0, 2);
        for (var k = 0; k < steps; ++k)
        {
            var first = k == 0 || Is14B(w) && k == steps / 2;
            var skip = !first && 100 * k >= (Is14B(w) ? 35 : 30) * steps && k + 1 < steps && row < 2;
            row = skip ? row + 1 : 0;
            count += skip ? 1 : 0;
        }
        return count;
    }

    /// <summary>How many computed steps fast mode takes at CFG 1, the last ones (fast_unguided_from of arq_wan_workflow.hpp).
    /// Each of them is computed once instead of twice.</summary>
    public static int Unguided(VideoWay w, int steps) => steps < 16 || Cfg(w) <= 1.0 ? 0 : Is14B(w) ? 3 : 2;

    /// <summary>How many of the first steps look at all frames in fast mode (fast_full_steps of arq_wan_workflow.hpp).</summary>
    public static int FullSteps(VideoWay w, int steps) => steps < 8 ? 1 : (steps * (Is14B(w) ? 35 : 30) + 99) / 100;

    /// <summary>The part of the attention that is left in the other steps. There a latent frame looks at itself, two neighbours on
    /// each side, every 2nd frame and the last one, but at all of them in the first, the last and every tenth layer
    /// (mark_frame_window in wan.hpp of the engine).</summary>
    public static double AttentionLeft(VideoWay w, int frames)
    {
        var (count, layers) = ((frames - 1) / 4 + 1, Is14B(w) ? 40 : 30);
        var seen = Enumerable.Range(0, count).Average(t => Enumerable.Range(0, count).Count(u => Math.Abs(u - t) <= 2 || u % 2 == 0 || u == count - 1));
        var whole = Enumerable.Range(0, layers).Count(l => l == 0 || l == layers - 1 || l % 10 == 9);
        return (whole + (layers - whole) * seen / count) / layers;
    }

    public static double Cfg(VideoWay w) => w switch { VideoWay.Quick14B => 1.0, VideoWay.Full14B => 3.5, _ => 5.0 };

    public static double Shift(VideoWay w) => Is14B(w) ? 5.0 : 8.0;

    public static int Fps(VideoWay w) => Is14B(w) ? 16 : 24;

    /// <summary>At CFG 1 only the prompt is computed, so a negative prompt has no effect.</summary>
    public static bool UsesNegative(VideoWay w) => Cfg(w) != 1.0;

    /// <summary>What an image without a prompt does.</summary>
    public const string ImagePrompt = "The scene in the image comes to life with natural, gentle movement. The camera stays still.";

    /// <summary>The lengths offered, in seconds. The longest is the one of the official workflows.</summary>
    public static readonly int[] Seconds = [2, 3, 5];

    /// <summary>Wan makes 4n + 1 frames.</summary>
    public static int Frames(VideoWay w, int seconds) => Fps(w) * seconds + 1;

    /// <summary>Sides are multiples of 16 (14B) or of 32 (5B).</summary>
    public static int Step(VideoWay w) => Is14B(w) ? 16 : 32;

    /// <summary>The size of a video from text. Standard is the area of the official workflow (640 × 640 for 14B,
    /// 1280 × 704 for 5B).</summary>
    public static ImageSize Size(VideoWay w, VideoSize size, VideoShape shape)
    {
        var (wide, square) = (Is14B(w), size) switch
        {
            (true, VideoSize.Small) => (new ImageSize(640, 368), 480),
            (true, _) => (new ImageSize(832, 480), 640),
            (false, VideoSize.Small) => (new ImageSize(832, 480), 640),
            (false, _) => (new ImageSize(1280, 704), 960),
        };
        return shape switch
        {
            VideoShape.Wide => wide,
            VideoShape.Tall => new ImageSize(wide.Height, wide.Width),
            _ => new ImageSize(square, square),
        };
    }

    /// <summary>The size of a video from an image: the ratio of the image (no longer than 2 : 1) at the area of the square.
    /// What does not fit the rounded sides is cut off around the middle by sd-server.</summary>
    public static ImageSize SizeFor(VideoWay w, VideoSize size, ImageSize image)
    {
        var square = Size(w, size, VideoShape.Square);
        var step = Step(w);
        var ratio = Math.Clamp(image.Width / (double)image.Height, 0.5, 2.0);
        var height = Math.Sqrt(square.Pixels / ratio);
        int Round(double v) => Math.Max(step, (int)Math.Round(v / step, MidpointRounding.AwayFromZero) * step);
        return new ImageSize(Round(height * ratio), Round(height));
    }

    /// <summary>The request for a video. source: null for one from text.</summary>
    public static GenerationRequest Request(VideoSet files, string prompt, string negative, ImageSize size, int seconds, byte[]? source,
        string sourcePath, long? seed, int count, int? steps = null, bool fast = false) => new()
    {
        Mode = Mode.Video,
        Prompt = prompt,
        NegativePrompt = UsesNegative(files.Way) ? negative : "",
        Steps = steps ?? Steps(files.Way),
        Count = count,
        Seed = seed,
        Width = size.Width,
        Height = size.Height,
        SourceImage = source,
        SourcePath = source == null ? "" : sourcePath,
        Model = files.Model.Name,
        Runtime = QwenRuntime.Qwen21, // its sd-server also makes the videos
        TextEncoder = files.TextEncoder.Name,
        Vae = files.Vae.Name,
        Video = files.Plan(seconds),
        Fast = fast,
    };
}

/// <summary>The files of a way for a start from text or from an image.</summary>
public sealed record VideoSet(VideoWay Way, bool FromImage, ModelFile Model, ModelFile? LowModel, ModelFile? Lora, ModelFile? LowLora,
    ModelFile TextEncoder, ModelFile Vae)
{
    public VideoPlan Plan(int seconds) => new(Way, Videos.Frames(Way, seconds), Videos.Fps(Way))
    {
        LowModel = LowModel?.Name ?? "", Lora = Lora?.Name ?? "", LowLora = LowLora?.Name ?? "",
    };
}

/// <summary>A file a way needs: what it is for, its official name, and whether it was found.</summary>
public sealed record VideoFile(ModelKind Kind, string ExampleFile, ModelFile? Found);

/// <summary>The Wan 2.2 files in the model folder. The kind of a model is told from its header; high and low noise, and
/// what a LoRA is for, only from the name (the files are otherwise alike).</summary>
public sealed class VideoFiles
{
    public List<ModelFile> Files { get; } = [];

    readonly Dictionary<string, ModelFile> parts = [];

    /// <summary>Keeps f as this part. The first found stays, unless the new one has the official name.</summary>
    internal void Add(string part, ModelFile f)
    {
        Files.Add(f);
        if (!parts.ContainsKey(part) || string.Equals(Path.GetFileName(f.Name), Examples[part].File, StringComparison.OrdinalIgnoreCase))
            parts[part] = f;
    }

    static readonly Dictionary<string, (ModelKind Kind, string File)> Examples = new()
    {
        ["5b"] = (ModelKind.VideoModel, "wan2.2_ti2v_5B_fp16.safetensors"),
        ["t2v-high"] = (ModelKind.VideoModel, "wan2.2_t2v_high_noise_14B_fp8_scaled.safetensors"),
        ["t2v-low"] = (ModelKind.VideoModel, "wan2.2_t2v_low_noise_14B_fp8_scaled.safetensors"),
        ["i2v-high"] = (ModelKind.VideoModel, "wan2.2_i2v_high_noise_14B_fp8_scaled.safetensors"),
        ["i2v-low"] = (ModelKind.VideoModel, "wan2.2_i2v_low_noise_14B_fp8_scaled.safetensors"),
        ["t2v-high-lora"] = (ModelKind.VideoLora, "wan2.2_t2v_lightx2v_4steps_lora_v1.1_high_noise.safetensors"),
        ["t2v-low-lora"] = (ModelKind.VideoLora, "wan2.2_t2v_lightx2v_4steps_lora_v1.1_low_noise.safetensors"),
        ["i2v-high-lora"] = (ModelKind.VideoLora, "wan2.2_i2v_lightx2v_4steps_lora_v1_high_noise.safetensors"),
        ["i2v-low-lora"] = (ModelKind.VideoLora, "wan2.2_i2v_lightx2v_4steps_lora_v1_low_noise.safetensors"),
        ["text"] = (ModelKind.VideoTextEncoder, "umt5_xxl_fp8_e4m3fn_scaled.safetensors"),
        ["vae-14b"] = (ModelKind.VideoVae, "wan_2.1_vae.safetensors"),
        ["vae-5b"] = (ModelKind.VideoVae, "wan2.2_vae.safetensors"),
    };

    static string[] PartsOf(VideoWay way, bool fromImage)
    {
        var start = fromImage ? "i2v" : "t2v";
        return way switch
        {
            VideoWay.Small5B => ["5b", "text", "vae-5b"],
            VideoWay.Quick14B => [start + "-high", start + "-low", start + "-high-lora", start + "-low-lora", "text", "vae-14b"],
            _ => [start + "-high", start + "-low", "text", "vae-14b"],
        };
    }

    /// <summary>The files a way needs, with those that were found.</summary>
    public List<VideoFile> Needs(VideoWay way, bool fromImage) =>
        PartsOf(way, fromImage).Select(p => new VideoFile(Examples[p].Kind, Examples[p].File, parts.GetValueOrDefault(p))).ToList();

    public bool Has(VideoWay way, bool fromImage) => Needs(way, fromImage).All(f => f.Found != null);

    /// <summary>Any Wan 2.2 model at all.</summary>
    public bool Any => Files.Any(f => f.Kind == ModelKind.VideoModel);

    /// <summary>The files of a way, or null when one is missing.</summary>
    public VideoSet? Find(VideoWay way, bool fromImage)
    {
        var f = PartsOf(way, fromImage).Select(p => parts.GetValueOrDefault(p)).ToArray();
        if (f.Any(x => x == null))
            return null;
        return way switch
        {
            VideoWay.Small5B => new VideoSet(way, fromImage, f[0]!, null, null, null, f[1]!, f[2]!),
            VideoWay.Quick14B => new VideoSet(way, fromImage, f[0]!, f[1], f[2], f[3], f[4]!, f[5]!),
            _ => new VideoSet(way, fromImage, f[0]!, f[1], null, null, f[2]!, f[3]!),
        };
    }

    static readonly string[] DitPrefixes = ["", "model.diffusion_model.", "diffusion_model."];

    static bool Noise(string file, string word) =>
        Regex.IsMatch(file, $"(^|[^a-z]){word}([^a-z]|$)|{word}_?noise", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Which part a diffusion model is, or null: the width and the input channels of the patch embedding tell the
    /// model (5B: 3072 and 48; 14B: 5120 and 16 for text, 36 for an image).</summary>
    public static string? ModelPart(string file, Dictionary<string, long[]>? h)
    {
        if (h == null)
            return null;
        foreach (var p in DitPrefixes)
        {
            if (!h.TryGetValue(p + "patch_embedding.weight", out var s) || s.Length != 5 || !h.ContainsKey(p + "blocks.0.self_attn.q.weight"))
                continue;
            if (s[0] == 3072 && s[1] == 48)
                return "5b";
            // Wan 2.1 has one 14B model and, for images, an image encoder; 2.2 has a pair without one
            if (s[0] != 5120 || s[1] is not (16 or 36) || h.Keys.Any(k => k.StartsWith(p + "img_emb.", StringComparison.Ordinal) ||
                                                                         k.StartsWith(p + "vace_", StringComparison.Ordinal)))
                return null;
            var start = s[1] == 36 ? "i2v" : "t2v";
            return Noise(file, "high") ? start + "-high" : Noise(file, "low") ? start + "-low" : null;
        }
        return null;
    }

    /// <summary>Which part a LoRA is, or null: a 4-step (lightx2v) LoRA of the 14B models, by its name.</summary>
    public static string? LoraPart(string file)
    {
        bool In(string word) => file.Contains(word, StringComparison.OrdinalIgnoreCase);
        if (!In("wan2.2") && !In("wan22") && !In("wan_2.2") || !In("4step") && !In("lightx2v"))
            return null;
        var start = In("i2v") ? "i2v" : In("t2v") ? "t2v" : null;
        var noise = Noise(file, "high") ? "high" : Noise(file, "low") ? "low" : null;
        return start == null || noise == null ? null : $"{start}-{noise}-lora";
    }

    /// <summary>UMT5-XXL, the text encoder of Wan.</summary>
    public static bool IsTextEncoder(Dictionary<string, long[]>? h) =>
        h != null && h.TryGetValue("shared.weight", out var s) && s.SequenceEqual([256384, 4096]);

    /// <summary>The VAE of the 14B models (Wan 2.1) or of the 5B one, or null. The VAE of Qwen-Image has the shapes of the
    /// 2.1 one, so that one also goes by its name.</summary>
    public static string? VaePart(string file, Dictionary<string, long[]>? h)
    {
        if (h == null || !h.TryGetValue("conv1.weight", out var s) || s.Length != 5)
            return null;
        return s[0] == 96 ? "vae-5b" : s[0] == 32 && file.Contains("wan", StringComparison.OrdinalIgnoreCase) ? "vae-14b" : null;
    }
}

/// <summary>How long a video takes. The numbers were measured on an Arc Pro B50 (16GB); VideoSettings.Pace fits them to this PC.</summary>
public static class VideoTime
{
    public const double MinPace = 0.05, MaxPace = 20;

    /// <summary>The tokens the model works on: a patch of 16 × 16 pixels (14B) or 32 × 32 (5B) in every latent frame.</summary>
    public static double Tokens(VideoWay w, ImageSize size, int frames)
    {
        var step = Videos.Step(w);
        return size.Width / (double)step * (size.Height / (double)step) * ((frames - 1) / 4 + 1);
    }

    /// <summary>The time of one video with loading, on the B50. A step has a part that grows with the tokens (the linear
    /// layers) and one with their square (attention); CFG above 1 computes each step twice.
    /// Fast mode leaves out steps, the second half of the last ones and a part of the attention, and computes the LoRA of the
    /// 4 steps together with the layer.</summary>
    public static TimeSpan Estimate(VideoWay w, ImageSize size, int frames, int steps, bool fast = false)
    {
        var k = Tokens(w, size, frames) / 1000;
        var pair = Videos.Is14B(w);
        var (linear, attention) = pair ? (Linear14B * k, Square14B * k * k) : (Linear5B * k, Square5B * k * k);
        if (w == VideoWay.Quick14B && !fast)
            linear += Lora14B * k;
        var sides = Videos.Cfg(w) != 1.0 ? 2 : 1;
        double passes = (steps - (fast ? Videos.Skipped(w, steps) : 0)) * sides - (fast ? Videos.Unguided(w, steps) : 0);
        var full = fast ? Math.Min(passes, Videos.FullSteps(w, steps) * sides) : passes;
        var attended = full + (passes - full) * Videos.AttentionLeft(w, frames);
        var megapixels = size.Pixels / 1e6 * frames;
        return TimeSpan.FromSeconds((pair ? Load14B : Load5B) + passes * linear + attended * attention + (pair ? Vae14B : Vae5B) * megapixels);
    }

    const double Load14B = 30, Linear14B = 0.69, Square14B = 0.0250, Lora14B = 0.27, Vae14B = 0.75;
    const double Load5B = 15, Linear5B = 0.314, Square5B = 0.0100, Vae5B = 0.9;

    /// <summary>The pace after a video that took this long: the first one tells it, later ones move it halfway.</summary>
    public static double Learn(double pace, TimeSpan estimate, TimeSpan took)
    {
        var now = Math.Clamp(took / estimate, MinPace, MaxPace);
        return pace == 1 ? now : (pace + now) / 2;
    }

    /// <summary>The steps done, over the passes of the model pair: each pass counts its own.</summary>
    public static int StepsDone(VideoWay w, int steps, int pass, int completed) =>
        Math.Clamp((Videos.Is14B(w) ? pass * (steps / 2) : 0) + completed, 0, steps);
}
