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
        r.Runtime == QwenRuntime.Qwen21 && r.Steps == Runtimes.StepsTurbo21 &&
        (Runtimes.IsTurboName(r.Model) || r.Loras.Any(l => l.Weight != 0 && Runtimes.IsTurboName(l.Name)));

    /// <summary>The CFG used for a request (not shown in the window).</summary>
    public static double Cfg(GenerationRequest r) =>
        r.Runtime == QwenRuntime.Qwen21 ? 1.0 : r.Mode == Mode.Edit && r.ModelIsCheckpoint ? 1.0 : HasLightning(r.Loras) ? LightningCfg : TemplateCfg;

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
            w["11"] = Node("CLIPTextEncode", new JsonObject { ["text"] = T2INegative, ["clip"] = clip }, "negative");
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
            if (newAio)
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
                {
                    w["12"] = Node("FluxKontextMultiReferenceLatentMethod",
                        new JsonObject { ["reference_latents_method"] = "index_timestep_zero", ["conditioning"] = positive });
                    w["13"] = Node("FluxKontextMultiReferenceLatentMethod",
                        new JsonObject { ["reference_latents_method"] = "index_timestep_zero", ["conditioning"] = negative });
                    positive = Link("12");
                    negative = Link("13");
                }
            }
        }

        if (r.Mode == Mode.Edit && r.ModelIsCheckpoint && !newAio)
        {
            // custom_qwen_image_i2i.json: ClownsharKSampler_Beta linear/euler, eta 0.5, cfg 1
            w["8"] = Node("ClownsharKSampler_Beta", new JsonObject
            {
                ["eta"] = 0.5, ["sampler_name"] = "linear/euler", ["scheduler"] = "simple", ["steps"] = r.Steps, ["steps_to_run"] = -1,
                ["denoise"] = 1.0, ["cfg"] = 1.0, ["seed"] = seed, ["sampler_mode"] = "standard", ["bongmath"] = true,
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

    /// <summary>Qwen-Image 2.1, read by sd-server-qwen21 (patches/qwen21, arq_workflow.hpp). The shape and the values are the
    /// ones of custom_qwen_image_21_edit.json and custom_qwen_image_21_t2i.json in tests/workflows: euler / simple, cfg 1, the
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

        var text = new JsonObject { ["prompt"] = r.Prompt, ["negative_prompt"] = "", ["clip"] = clip };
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
        if (r.Mode == Mode.Edit && r.SourceImage != null)
            images[ImageKey] = Convert.ToBase64String(r.SourceImage);
        body["images"] = images;
        // Qwen-Image 2.1: the reference is the scaled source itself, so it has the output's size already
        var options = new JsonObject();
        if (r.Mode == Mode.Edit && r.Runtime == QwenRuntime.Qwen25xx)
            options["ref_megapixels"] = RefMegapixels(r);
        // left out when off: the request is then the same as without the mode
        if (r.Fast)
            options["fast"] = true;
        if (options.Count > 0)
            body["options"] = options;
        return body;
    }

    /// <summary>The models of a tab, for sd-server --arq-preload. Only the model files matter: sd-server loads them with
    /// the same arguments as a job of the same tab, so the job finds the weights already read. No LoRA (merges run in jobs).</summary>
    public static GenerationRequest PreloadRequest(Mode mode, string model, bool checkpoint, string textEncoder, string vae,
        QwenRuntime runtime = QwenRuntime.Qwen25xx, bool fast = false) => new()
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
    };

    /// <summary>The body of sd-server --arq-preload: the workflow of <see cref="PreloadRequest"/>, no images.
    /// Fast mode goes with it, since it loads a GGUF in another precision.</summary>
    public static JsonObject PreloadBody(GenerationRequest r)
    {
        var body = new JsonObject { ["workflow"] = Build(r, 0, preload: true) };
        if (r.Fast)
            body["options"] = new JsonObject { ["fast"] = true };
        return body;
    }

    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
