using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

public sealed record LoraChoice(string Name, double Weight);

/// <summary>What the window (or the API) asks for. Sizes are already decided (multiples of 16). For editing, Width × Height
/// is the size from the long side (Sizes.FromLongSide); sd-server makes the same area in the source's exact ratio
/// (Sizes.EditOutput, within 8 px).</summary>
public sealed class GenerationRequest
{
    public Mode Mode { get; init; }
    public string Prompt { get; init; } = "";

    /// <summary>What should not be in the image. Empty (or only blanks): the workflow is the one without this field.
    /// Written: it is used, and where the CFG would be 1 (which ignores it) the CFG goes up (WorkflowBuilder.Cfg).</summary>
    public string NegativePrompt { get; init; } = "";

    public IReadOnlyList<LoraChoice> Loras { get; init; } = [];
    public int Steps { get; init; } = 8;
    public int Count { get; init; } = 1;

    /// <summary>Null: a random seed.</summary>
    public long? Seed { get; init; }

    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>The source image for editing (PNG / JPEG / WebP / BMP bytes).</summary>
    public byte[]? SourceImage { get; init; }

    /// <summary>The file of the source image, only to show it with the result (empty when it came through the API).</summary>
    public string SourcePath { get; init; } = "";

    /// <summary>The model name relative to its folder, and whether it is a checkpoint (AIO: model, text encoder and VAE).</summary>
    public string Model { get; init; } = "";

    public bool ModelIsCheckpoint { get; init; }

    /// <summary>The sd-server the model needs.</summary>
    public QwenRuntime Runtime { get; init; }

    public string TextEncoder { get; init; } = "";
    public string Vae { get; init; } = "";

    /// <summary>Fast mode (the sd-server option fast): the image changes a little.</summary>
    public bool Fast { get; init; }

    /// <summary>The sd-server option precision, one of <see cref="Precisions.All"/>.</summary>
    public string Precision { get; init; } = Precisions.Default;

    /// <summary>What a video has more (Mode.Video), else null.</summary>
    public VideoPlan? Video { get; init; }
}

/// <summary>Builds the ComfyUI workflow (API format) that sd-server reads at POST /arq/v1/workflow (arq_workflow.hpp).
/// The shapes follow the workflows ArQ was checked with: tests/workflows/custom_qwen_image_i2i.json for the AIO up to v11,
/// official_qwen_rapid_aio_edit.json for its later versions, the Comfy-Org templates for the separate edit models and
/// Qwen-Image-2512. Text to image takes its size from EmptySD3LatentImage; editing scales the source to an area (ImageScaleToTotalPixels → VAEEncode) and makes the reference latent the same area.</summary>
public static class WorkflowBuilder
{
    /// <summary>The negative prompt of the Comfy-Org Qwen-Image-2512 template.</summary>
    public const string T2INegative = "低分辨率，低画质，肢体畸形，手指畸形，画面过饱和，蜡像感，人脸无细节，过度光滑，画面具有AI感。构图混乱。文字模糊，扭曲";

    /// <summary>The negative prompt of custom_qwen_image_i2i.json (unused at cfg 1, kept as in the workflow).</summary>
    public const string AioNegative = "ugly, blurry, distorted, artifacts, bad, wrong, low quality, anime, digital art, semirealistic, " +
                                      "cartoon, manga, drawing, fake, unreal, ";

    /// <summary>CFG of the templates; the Lightning LoRAs run at 1 (the templates switch it with the LoRA).</summary>
    public const double TemplateCfg = 4.0;

    public const double LightningCfg = 1.0;

    public const string ImageKey = "image";

    public static bool HasLightning(IEnumerable<LoraChoice> loras) =>
        loras.Any(l => l.Name.Contains("lightning", StringComparison.OrdinalIgnoreCase));

    /// <summary>The sigmas of the official Qwen-Image 2.1 Turbo workflow (ManualSigmas, 8 steps).</summary>
    public const string TurboSigmas21 = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0";

    /// <summary>The Turbo model (or a Turbo LoRA) at its own 8 steps takes its own sigmas; at other steps the simple schedule.</summary>
    public static bool UsesTurboSigmas(GenerationRequest r) =>
        r.Runtime == QwenRuntime.Qwen21 && r.Steps == Runtimes.StepsTurbo21 && IsTurbo(r);

    static bool IsTurbo(GenerationRequest r) =>
        Runtimes.IsTurboName(r.Model) || r.Loras.Any(l => l.Weight != 0 && Runtimes.IsTurboName(l.Name));

    /// <summary>The CFG with a negative prompt where it is 1 without one. At 1 only the prompt is computed, so the negative
    /// has no effect; above 1 each step computes both. Chosen by looking at images on a real GPU. Qwen-Image 2.1 at its own
    /// steps: at 4 everything written went away in an edit and in a text to image, at 3 some of it stayed; no burnt colours.</summary>
    public const double NegativeCfg21 = 4.0;

    /// <summary>The fewest steps at which Qwen-Image 2.1 takes NegativeCfg21, and the fewest at which it takes
    /// NegativeCfgFewSteps. The fewer the steps, the lower the CFG at which the picture falls apart: at 12 steps 4 broke the face
    /// of the subject, at 8 steps 3 did, and 2 did with some negative prompts.</summary>
    public const int NegativeSteps21 = 20;

    public const int NegativeStepsFew21 = 12;

    /// <summary>For Qwen-Image 2.1 below NegativeStepsFew21.</summary>
    public const double NegativeCfgLeast21 = 1.5;

    /// <summary>For the models distilled for few steps (the AIO, the Lightning LoRAs, Turbo), and for 2.1 below NegativeSteps21.
    /// Above 2 the newer AIO models burn the colours and Turbo goes dark. The effect is weaker than at 4: things get fewer, but
    /// some may stay, and with the Lightning LoRA for edits a CFG up to 8 did not change that.</summary>
    public const double NegativeCfgFewSteps = 2.0;

    public static bool HasNegative(GenerationRequest r) => !string.IsNullOrWhiteSpace(r.NegativePrompt);

    /// <summary>The CFG of a request without a negative prompt.</summary>
    static double PlainCfg(GenerationRequest r) =>
        r.Runtime == QwenRuntime.Qwen21 ? 1.0 : r.Mode == Mode.Edit && r.ModelIsCheckpoint ? 1.0 : HasLightning(r.Loras) ? LightningCfg : TemplateCfg;

    /// <summary>The CFG used for a request.</summary>
    public static double Cfg(GenerationRequest r) => HasNegative(r) && NegativeRaisesCfg(r) ? NegativeCfg(r) : PlainCfg(r);

    /// <summary>True when a negative prompt raises the CFG from 1, so each step takes about twice as long.</summary>
    public static bool NegativeRaisesCfg(GenerationRequest r) => PlainCfg(r) == 1.0;

    /// <summary>The CFG with a negative prompt.</summary>
    public static double NegativeCfg(GenerationRequest r) =>
        !NegativeRaisesCfg(r) ? PlainCfg(r)
        : r.Runtime != QwenRuntime.Qwen21 || IsTurbo(r) ? NegativeCfgFewSteps
        : r.Steps >= NegativeSteps21 ? NegativeCfg21
        : r.Steps >= NegativeStepsFew21 ? NegativeCfgFewSteps : NegativeCfgLeast21;

    /// <summary>ModelSamplingAuraFlow shift of the template.</summary>
    public static double Shift(GenerationRequest r) =>
        r.Mode == Mode.T2I || ScannerIs2511(r) ? 3.1 : 3.0;

    /// <summary>The Qwen-Rapid-AIO after v11: euler_ancestral / beta and ComfyUI's default shift (no ModelSamplingAuraFlow).
    /// Its weights say how the references are timed (the mark of Qwen-Image-Edit-2511), so no node is needed for that.</summary>
    static bool IsNewAio(GenerationRequest r) =>
        r.Mode == Mode.Edit && r.Runtime == QwenRuntime.Qwen25xx && r.ModelIsCheckpoint && ModelScanner.IsNewRapidAio(r.Model);

    static bool ScannerIs2511(GenerationRequest r) => r.Mode == Mode.Edit && !r.ModelIsCheckpoint && ModelScanner.Is2511(r.Model);

    /// <summary>A link to a node's output. Made into a new JSON array at each use (a JSON node has one parent).</summary>
    readonly record struct Out(string Node, int Slot = 0)
    {
        public static implicit operator JsonNode(Out o) => new JsonArray(o.Node, o.Slot);
    }

    static Out Link(string node, int slot = 0) => new(node, slot);

    static JsonObject Node(string cls, JsonObject inputs, string? title = null)
    {
        var n = new JsonObject { ["inputs"] = inputs, ["class_type"] = cls };
        if (title != null)
            n["_meta"] = new JsonObject { ["title"] = title };
        return n;
    }

    /// <summary>The workflow for one image with this seed.</summary>
    public static JsonObject Build(GenerationRequest r, long seed) => Build(r, seed, preload: false);

    /// <summary>preload: the workflow only names the models (the edit's source image is not needed).</summary>
    static JsonObject Build(GenerationRequest r, long seed, bool preload)
    {
        if (r.Mode == Mode.Video)
            return BuildVideo(r, seed);
        var step = Sizes.StepOf(r.Runtime);
        if (r.Width % step != 0 || r.Height % step != 0 || r.Width < 256 || r.Height < 256)
            throw new ArgumentException($"the size must be multiples of {step} and at least 256: {r.Width}×{r.Height}");
        if (r.Steps < 1 || r.Steps > 200)
            throw new ArgumentException("steps must be 1 to 200");
        if (seed < 0)
            throw new ArgumentException("the seed must be 0 or more");
        if (string.IsNullOrEmpty(r.Model))
            throw new ArgumentException("no model is chosen");
        if (!preload && r.Mode == Mode.Edit && (r.SourceImage == null || r.SourceImage.Length == 0))
            throw new ArgumentException("no source image");
        if (!((r.Mode == Mode.Edit || r.Runtime == QwenRuntime.Qwen21) && r.ModelIsCheckpoint) && (string.IsNullOrEmpty(r.TextEncoder) || string.IsNullOrEmpty(r.Vae)))
            throw new ArgumentException("the text encoder and the VAE are needed");
        if (r.Runtime == QwenRuntime.Qwen21)
            return Build21(r, seed);

        var w = new JsonObject();
        // loaders: model / clip / vae outputs
        Out model, clip, vae;
        if (r.Mode == Mode.Edit && r.ModelIsCheckpoint)
        {
            w["1"] = Node("CheckpointLoaderSimple", new JsonObject { ["ckpt_name"] = r.Model });
            model = Link("1", 0);
            clip = Link("1", 1);
            vae = Link("1", 2);
        }
        else
        {
            w["1"] = Node("UNETLoader", new JsonObject { ["unet_name"] = r.Model, ["weight_dtype"] = "default" });
            w["2"] = Node("CLIPLoader", new JsonObject { ["clip_name"] = r.TextEncoder, ["type"] = "qwen_image", ["device"] = "default" });
            w["3"] = Node("VAELoader", new JsonObject { ["vae_name"] = r.Vae });
            model = Link("1");
            clip = Link("2");
            vae = Link("3");
        }
        // LoRAs on the model (apply_lora merge)
        var i = 0;
        foreach (var lora in r.Loras.Where(l => l.Weight != 0))
        {
            var id = (20 + i++).ToString();
            w[id] = Node("LoraLoaderModelOnly", new JsonObject { ["lora_name"] = lora.Name, ["strength_model"] = lora.Weight, ["model"] = model });
            model = Link(id);
        }
        var newAio = IsNewAio(r);
        if (!newAio)
        {
            w["4"] = Node("ModelSamplingAuraFlow", new JsonObject { ["shift"] = Shift(r), ["model"] = model });
            model = Link("4");
        }
        if (r.Mode == Mode.Edit && !newAio)
        {
            w["5"] = Node("CFGNorm", new JsonObject { ["strength"] = 1.0, ["pre_cfg"] = false, ["model"] = model });
            model = Link("5");
        }

        Out positive, negative;
        if (r.Mode == Mode.T2I)
        {
            w["7"] = Node("EmptySD3LatentImage", new JsonObject { ["width"] = r.Width, ["height"] = r.Height, ["batch_size"] = 1 });
            w["10"] = Node("CLIPTextEncode", new JsonObject { ["text"] = r.Prompt, ["clip"] = clip }, "positive");
            w["11"] = Node("CLIPTextEncode", new JsonObject { ["text"] = HasNegative(r) ? r.NegativePrompt : T2INegative, ["clip"] = clip }, "negative");
            positive = Link("10");
            negative = Link("11");
        }
        else
        {
            w["6"] = Node("LoadImage", new JsonObject { ["image"] = "source.png" });
            // The size as in custom_qwen_image_i2i.json: the source scaled to an area, then VAEEncode
            // (only its size matters at denoise 1). The encoders take the source itself, as there.
            w["14"] = Node("ImageScaleToTotalPixels", new JsonObject
            {
                ["upscale_method"] = "lanczos", ["megapixels"] = RefMegapixels(r), ["resolution_steps"] = 1, ["image"] = Link("6"),
            });
            w["7"] = Node("VAEEncode", new JsonObject { ["pixels"] = Link("14"), ["vae"] = vae });
            JsonObject EditPlus(string text, string title) => Node("TextEncodeQwenImageEditPlus",
                new JsonObject { ["prompt"] = text, ["clip"] = clip, ["vae"] = vae, ["image1"] = Link("6") }, title);
            if (HasNegative(r))
            {
                // A written negative is computed, so it takes the same node and the same source image as the prompt, as in the
                // Comfy-Org edit templates: the two then differ only in the words, and the image stays close to the source.
                w["10"] = EditPlus(r.Prompt, "positive");
                w["11"] = EditPlus(r.NegativePrompt, "negative");
                positive = Link("10");
                negative = Link("11");
                if (ScannerIs2511(r))
                    (positive, negative) = TimestepZero(w, positive, negative);
            }
            else if (newAio)
            {
                // official_qwen_rapid_aio_edit.json: Plus for both, the negative empty and without images (unused at cfg 1)
                w["10"] = Node("TextEncodeQwenImageEditPlus",
                    new JsonObject { ["prompt"] = r.Prompt, ["clip"] = clip, ["vae"] = vae, ["image1"] = Link("6") }, "positive");
                w["11"] = Node("TextEncodeQwenImageEditPlus",
                    new JsonObject { ["prompt"] = "", ["clip"] = clip, ["vae"] = vae }, "negative");
                positive = Link("10");
                negative = Link("11");
            }
            else if (r.ModelIsCheckpoint)
            {
                // custom_qwen_image_i2i.json: Plus for the positive, TextEncodeQwenImageEdit for the negative
                w["10"] = Node("TextEncodeQwenImageEditPlus",
                    new JsonObject { ["prompt"] = r.Prompt, ["clip"] = clip, ["vae"] = vae, ["image1"] = Link("6") }, "positive");
                w["11"] = Node("TextEncodeQwenImageEdit",
                    new JsonObject { ["prompt"] = AioNegative, ["clip"] = clip, ["image"] = Link("6") }, "negative");
                positive = Link("10");
                negative = Link("11");
            }
            else
            {
                // Comfy-Org Qwen-Image-Edit templates: Plus for both (the negative is empty)
                w["10"] = Node("TextEncodeQwenImageEditPlus",
                    new JsonObject { ["prompt"] = r.Prompt, ["clip"] = clip, ["vae"] = vae, ["image1"] = Link("6") }, "positive");
                w["11"] = Node("TextEncodeQwenImageEditPlus",
                    new JsonObject { ["prompt"] = "", ["clip"] = clip, ["vae"] = vae, ["image1"] = Link("6") }, "negative");
                positive = Link("10");
                negative = Link("11");
                if (ModelScanner.Is2511(r.Model))
                    (positive, negative) = TimestepZero(w, positive, negative);
            }
        }

        if (r.Mode == Mode.Edit && r.ModelIsCheckpoint && !newAio)
        {
            // custom_qwen_image_i2i.json: ClownsharKSampler_Beta linear/euler, eta 0.5
            w["8"] = Node("ClownsharKSampler_Beta", new JsonObject
            {
                ["eta"] = 0.5, ["sampler_name"] = "linear/euler", ["scheduler"] = "simple", ["steps"] = r.Steps, ["steps_to_run"] = -1,
                ["denoise"] = 1.0, ["cfg"] = Cfg(r), ["seed"] = seed, ["sampler_mode"] = "standard", ["bongmath"] = true,
                ["model"] = model, ["positive"] = positive, ["negative"] = negative, ["latent_image"] = Link("7"),
            });
        }
        else
        {
            w["8"] = Node("KSampler", new JsonObject
            {
                ["seed"] = seed, ["steps"] = r.Steps, ["cfg"] = Cfg(r),
                ["sampler_name"] = newAio ? "euler_ancestral" : "euler", ["scheduler"] = newAio ? "beta" : "simple",
                ["denoise"] = 1.0, ["model"] = model, ["positive"] = positive, ["negative"] = negative, ["latent_image"] = Link("7"),
            });
        }
        w["9"] = Node("VAEDecode", new JsonObject { ["samples"] = Link("8"), ["vae"] = vae });
        w["30"] = Node("SaveImage", new JsonObject { ["filename_prefix"] = "ArQ-UI", ["images"] = Link("9") });
        return w;
    }

    /// <summary>The nodes of the 2511 template that time the references at step zero.</summary>
    static (Out Positive, Out Negative) TimestepZero(JsonObject w, Out positive, Out negative)
    {
        w["12"] = Node("FluxKontextMultiReferenceLatentMethod",
            new JsonObject { ["reference_latents_method"] = "index_timestep_zero", ["conditioning"] = positive });
        w["13"] = Node("FluxKontextMultiReferenceLatentMethod",
            new JsonObject { ["reference_latents_method"] = "index_timestep_zero", ["conditioning"] = negative });
        return (Link("12"), Link("13"));
    }

    /// <summary>Qwen-Image 2.1, read by sd-server-qwen21 (patches/qwen21, arq_workflow.hpp). The shape and the values are the
    /// ones of custom_qwen_image_21_edit.json and custom_qwen_image_21_t2i.json in tests/workflows: euler / simple, the CFG of Cfg, the
    /// source scaled to the area with sides that are multiples of 32, and that same image as the reference (an output of
    /// another size shifts the picture). Turbo takes the sampler nodes of the official Turbo workflow.</summary>
    static JsonObject Build21(GenerationRequest r, long seed)
    {
        var w = new JsonObject();
        Out model, clip, vae;
        if (r.ModelIsCheckpoint)
        {
            w["1"] = Node("CheckpointLoaderSimple", new JsonObject { ["ckpt_name"] = r.Model });
            (model, clip, vae) = (Link("1", 0), Link("1", 1), Link("1", 2));
        }
        else
        {
            w["1"] = ModelScanner.IsGguf(r.Model)
                ? Node("UnetLoaderGGUF", new JsonObject { ["unet_name"] = r.Model })
                : Node("UNETLoader", new JsonObject { ["unet_name"] = r.Model, ["weight_dtype"] = "default" });
            w["2"] = Node("CLIPLoader", new JsonObject { ["clip_name"] = r.TextEncoder, ["type"] = "qwen_image", ["device"] = "default" });
            w["3"] = Node("VAELoader", new JsonObject { ["vae_name"] = r.Vae });
            (model, clip, vae) = (Link("1"), Link("2"), Link("3"));
        }
        var i = 0;
        foreach (var lora in r.Loras.Where(l => l.Weight != 0))
        {
            var id = (20 + i++).ToString();
            w[id] = Node("LoraLoaderModelOnly", new JsonObject { ["lora_name"] = lora.Name, ["strength_model"] = lora.Weight, ["model"] = model });
            model = Link(id);
        }
        w["4"] = Node("QwenImage21Cache", new JsonObject { ["device"] = "auto", ["dtype"] = "default", ["model"] = model });
        model = Link("4");

        var text = new JsonObject { ["prompt"] = r.Prompt, ["negative_prompt"] = HasNegative(r) ? r.NegativePrompt : "", ["clip"] = clip };
        if (r.Mode == Mode.Edit)
        {
            w["6"] = Node("LoadImage", new JsonObject { ["image"] = "source.png" });
            w["14"] = Node("ImageScaleToTotalPixels", new JsonObject
            {
                ["upscale_method"] = "lanczos", ["megapixels"] = RefMegapixels(r), ["resolution_steps"] = Sizes.Step21, ["image"] = Link("6"),
            });
            text["vae"] = vae;
            text["resolution"] = 0;
            text["images.image_1"] = Link("14");
            w["7"] = Node("VAEEncode", new JsonObject { ["pixels"] = Link("14"), ["vae"] = vae });
        }
        else
        {
            text["resolution"] = 1024;
            w["7"] = Node("EmptyLatentImage", new JsonObject { ["width"] = r.Width, ["height"] = r.Height, ["batch_size"] = 1 });
        }
        w["10"] = Node("TextEncodeQwenImage21", text);

        if (UsesTurboSigmas(r))
        {
            w["15"] = Node("ManualSigmas", new JsonObject { ["sigmas"] = TurboSigmas21 });
            w["16"] = Node("KSamplerSelect", new JsonObject { ["sampler_name"] = "euler" });
            w["17"] = Node("RandomNoise", new JsonObject { ["noise_seed"] = seed });
            w["18"] = Node("CFGGuider", new JsonObject { ["cfg"] = Cfg(r), ["model"] = model, ["positive"] = Link("10"), ["negative"] = Link("10", 1) });
            w["8"] = Node("SamplerCustomAdvanced", new JsonObject
            {
                ["noise"] = Link("17"), ["guider"] = Link("18"), ["sampler"] = Link("16"), ["sigmas"] = Link("15"), ["latent_image"] = Link("7"),
            });
        }
        else
        {
            w["8"] = Node("KSampler", new JsonObject
            {
                ["seed"] = seed, ["steps"] = r.Steps, ["cfg"] = Cfg(r), ["sampler_name"] = "euler", ["scheduler"] = "simple",
                ["denoise"] = 1.0, ["model"] = model, ["positive"] = Link("10"), ["negative"] = Link("10", 1), ["latent_image"] = Link("7"),
            });
        }
        w["9"] = Node("VAEDecode", new JsonObject { ["samples"] = Link("8"), ["vae"] = vae });
        w["30"] = Node("SaveImage", new JsonObject { ["filename_prefix"] = "ArQ-UI", ["images"] = Link("9") });
        return w;
    }

    /// <summary>The negative prompt of the official Wan workflows.</summary>
    public const string VideoNegative = "色调艳丽，过曝，静态，细节模糊不清，字幕，风格，作品，画作，画面，静止，整体发灰，最差质量，低质量，JPEG压缩残留，丑陋的，残缺的，多余的手指，画得不好的手部，画得不好的脸部，畸形的，毁容的，形态畸形的肢体，手指融合，静止不动的画面，杂乱的背景，三条腿，背景人很多，倒着走";

    /// <summary>A Wan 2.2 video, read by sd-server-qwen21 (patches/qwen21, arq_wan_workflow.hpp). The nodes and the values are
    /// those of the official workflows (official_wan22_*.json in tests/workflows).</summary>
    static JsonObject BuildVideo(GenerationRequest r, long seed)
    {
        var v = r.Video ?? throw new ArgumentException("no video settings");
        var step = Videos.Step(v.Way);
        if (r.Width % step != 0 || r.Height % step != 0 || r.Width < 256 || r.Height < 256)
            throw new ArgumentException($"the size must be multiples of {step} and at least 256: {r.Width}×{r.Height}");
        if (v.Frames < 5 || v.Frames % 4 != 1)
            throw new ArgumentException($"the frames must be 4n + 1: {v.Frames}");
        if (r.Steps < 2 || r.Steps > 200)
            throw new ArgumentException("steps must be 2 to 200");
        if (seed < 0)
            throw new ArgumentException("the seed must be 0 or more");
        var pair = Videos.Is14B(v.Way);
        if (string.IsNullOrEmpty(r.Model) || (pair && string.IsNullOrEmpty(v.LowModel)))
            throw new ArgumentException("no model is chosen");
        if (string.IsNullOrEmpty(r.TextEncoder) || string.IsNullOrEmpty(r.Vae))
            throw new ArgumentException("the text encoder and the VAE are needed");
        var fromImage = r.SourceImage is { Length: > 0 };

        var w = new JsonObject
        {
            ["2"] = Node("CLIPLoader", new JsonObject { ["clip_name"] = r.TextEncoder, ["type"] = "wan", ["device"] = "default" }),
            ["3"] = Node("VAELoader", new JsonObject { ["vae_name"] = r.Vae }),
            ["10"] = Node("CLIPTextEncode", new JsonObject { ["text"] = r.Prompt, ["clip"] = Link("2") }, "positive"),
            ["11"] = Node("CLIPTextEncode", new JsonObject { ["text"] = HasNegative(r) ? r.NegativePrompt : VideoNegative, ["clip"] = Link("2") }, "negative"),
        };
        if (fromImage)
            w["6"] = Node("LoadImage", new JsonObject { ["image"] = "source.png" });
        Out Model(string id, string file, string lora)
        {
            w[id] = Node("UNETLoader", new JsonObject { ["unet_name"] = file, ["weight_dtype"] = "default" });
            var model = Link(id);
            if (lora.Length > 0)
            {
                w["2" + id] = Node("LoraLoaderModelOnly", new JsonObject { ["lora_name"] = lora, ["strength_model"] = 1.0, ["model"] = model });
                model = Link("2" + id);
            }
            w["4" + id] = Node("ModelSamplingSD3", new JsonObject { ["shift"] = Videos.Shift(v.Way), ["model"] = model });
            return Link("4" + id);
        }
        var size = new JsonObject { ["width"] = r.Width, ["height"] = r.Height, ["length"] = v.Frames, ["batch_size"] = 1 };
        if (pair)
        {
            Out high = Model("0", r.Model, v.Lora), low = Model("1", v.LowModel, v.LowLora);
            Out positive = Link("10"), negative = Link("11"), latent = Link("7");
            if (fromImage)
            {
                size["positive"] = positive;
                size["negative"] = negative;
                size["vae"] = Link("3");
                size["start_image"] = Link("6");
                w["7"] = Node("WanImageToVideo", size);
                (positive, negative, latent) = (Link("7"), Link("7", 1), Link("7", 2));
            }
            else
                w["7"] = Node("EmptyHunyuanLatentVideo", size);
            var change = r.Steps / 2;
            JsonObject Pass(bool first, Out model, Out from) => Node("KSamplerAdvanced", new JsonObject
            {
                ["add_noise"] = first ? "enable" : "disable", ["noise_seed"] = first ? seed : 0, ["steps"] = r.Steps, ["cfg"] = Videos.Cfg(v.Way),
                ["sampler_name"] = "euler", ["scheduler"] = "simple", ["start_at_step"] = first ? 0 : change, ["end_at_step"] = first ? change : r.Steps,
                ["return_with_leftover_noise"] = first ? "enable" : "disable", ["model"] = model, ["positive"] = positive, ["negative"] = negative,
                ["latent_image"] = from,
            }, first ? "high noise" : "low noise");
            w["5"] = Pass(true, high, latent);
            w["8"] = Pass(false, low, Link("5"));
        }
        else
        {
            var model = Model("0", r.Model, "");
            size["vae"] = Link("3");
            if (fromImage)
                size["start_image"] = Link("6");
            w["7"] = Node("Wan22ImageToVideoLatent", size);
            w["8"] = Node("KSampler", new JsonObject
            {
                ["seed"] = seed, ["steps"] = r.Steps, ["cfg"] = Videos.Cfg(v.Way), ["sampler_name"] = "uni_pc", ["scheduler"] = "simple",
                ["denoise"] = 1.0, ["model"] = model, ["positive"] = Link("10"), ["negative"] = Link("11"), ["latent_image"] = Link("7"),
            });
        }
        w["9"] = Node("VAEDecode", new JsonObject { ["samples"] = Link("8"), ["vae"] = Link("3") });
        w["12"] = Node("CreateVideo", new JsonObject { ["fps"] = v.Fps, ["images"] = Link("9") });
        w["30"] = Node("SaveVideo", new JsonObject { ["filename_prefix"] = "ArQ-UI", ["format"] = "auto", ["codec"] = "auto", ["video"] = Link("12") });
        return w;
    }

    /// <summary>The area of an edit, for both the output (ImageScaleToTotalPixels) and the reference latent (the sd-server
    /// option ref_megapixels): the area of Width × Height, the size chosen by the long side.
    /// TextEncodeQwenImageEditPlus scales the reference to about 1 MP (ref_megapixels 1.0 by default). Qwen-Image lays the
    /// reference and the output on the same centred grid, so an output smaller than the reference shows only its middle
    /// (a crop) and a larger one zooms out. The workflow has both at 1 MP; the window makes both the chosen area.</summary>
    public static double RefMegapixels(GenerationRequest r) => r.Width * (double)r.Height / Sizes.Megapixel;

    /// <summary>The body of POST /arq/v1/workflow for one image.</summary>
    public static JsonObject RequestBody(GenerationRequest r, long seed)
    {
        var body = new JsonObject { ["workflow"] = Build(r, seed) };
        var images = new JsonObject();
        if (r.Mode != Mode.T2I && r.SourceImage != null)
            images[ImageKey] = Convert.ToBase64String(r.SourceImage);
        body["images"] = images;
        if (r.Mode == Mode.Video)
        {
            if (r.Fast)
                body["options"] = new JsonObject { ["fast"] = true };
            return body; // the precision is for images
        }
        // Qwen-Image 2.1: the reference is the scaled source itself, so it has the output's size already
        var options = new JsonObject();
        if (r.Mode == Mode.Edit && r.Runtime == QwenRuntime.Qwen25xx)
            options["ref_megapixels"] = RefMegapixels(r);
        // left out when off: the request is then the same as without the mode
        if (r.Fast)
            options["fast"] = true;
        if (r.Precision != Precisions.Default)
            options["precision"] = r.Precision;
        if (options.Count > 0)
            body["options"] = options;
        return body;
    }

    /// <summary>The models of a tab, for sd-server --arq-preload. Only the model files matter: sd-server loads them with
    /// the same arguments as a job of the same tab, so the job finds the weights already read. No LoRA (merges run in jobs).</summary>
    public static GenerationRequest PreloadRequest(Mode mode, string model, bool checkpoint, string textEncoder, string vae,
        QwenRuntime runtime = QwenRuntime.Qwen25xx, bool fast = false, string precision = Precisions.Default) => new()
    {
        Mode = mode,
        Prompt = "preload",
        Steps = 8,
        Width = 1024,
        Height = 1024,
        Model = model,
        ModelIsCheckpoint = checkpoint,
        Runtime = runtime,
        TextEncoder = textEncoder,
        Vae = vae,
        Fast = fast,
        Precision = precision,
    };

    /// <summary>The body of sd-server --arq-preload: the workflow of <see cref="PreloadRequest"/>, no images.
    /// Fast mode and the precision go with it, since they change the precision the weights are loaded in.</summary>
    public static JsonObject PreloadBody(GenerationRequest r)
    {
        var body = new JsonObject { ["workflow"] = Build(r, 0, preload: true) };
        var options = new JsonObject();
        if (r.Fast)
            options["fast"] = true;
        if (r.Precision != Precisions.Default)
            options["precision"] = r.Precision;
        if (options.Count > 0)
            body["options"] = options;
        return body;
    }

    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
