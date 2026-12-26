using System.Text.Json.Nodes;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

/// <summary>The workflows sent to sd-server. The golden files in tests/arqui/ are also built by sd-server's own reader
/// (arq_workflow.hpp) in tests/test_arqui_workflows.py. Set ARQUI_UPDATE_GOLDEN=1 to write them again.</summary>
public class WorkflowBuilderTests
{
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAIAAAA7ljmRAAAAEklEQVR4nGP8z4AATEhsPBwAM9EBBRbIa6wAAAAASUVORK5CYII=");

    public static readonly Dictionary<string, (GenerationRequest Request, long Seed)> Cases = new()
    {
        ["t2i_2512.json"] = (new GenerationRequest
        {
            Mode = Mode.T2I, Prompt = "A red fox in the snow, photo.", Steps = 20, Width = 1024, Height = 1024,
            Model = "qwen_image_2512_fp8_e4m3fn.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
        }, 42),
        ["t2i_2512_lightning_lora.json"] = (new GenerationRequest
        {
            Mode = Mode.T2I, Prompt = "猫の水彩画", Steps = 4, Width = 1344, Height = 768,
            Loras = [new("Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors", 1.0), new("qwen_style_lora.safetensors", 0.7)],
            Model = "qwen_image_2512_fp8_e4m3fn.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
        }, 7),
        ["edit_aio_lora.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put a red knitted wool hat on the cat.", Steps = 8, Width = 1024, Height = 768,
            Loras = [new("qwen_style_lora.safetensors", 0.7)], SourceImage = Png,
            Model = "Qwen-Rapid-AIO-example.safetensors", ModelIsCheckpoint = true,
        }, 42),
        ["edit_aio_v23.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put a red knitted wool hat on the cat.", Steps = 4, Width = 1024, Height = 768,
            Loras = [new("qwen_style_lora.safetensors", 0.7)], SourceImage = Png,
            Model = "Qwen-Rapid-AIO-example-v23.safetensors", ModelIsCheckpoint = true,
        }, 42),
        ["edit_2511.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Make it night.", Steps = 40, Width = 768, Height = 1024, SourceImage = Png,
            Model = "qwen_image_edit_2511_bf16.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
        }, 123456789),
        ["edit_21.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Make it night.", Steps = 25, Width = 1024, Height = 768, SourceImage = Png, Runtime = QwenRuntime.Qwen21,
            Model = "qwen_image_2.1_bf16.safetensors", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        }, 42),
        ["edit_21_turbo_lora.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "帽子をかぶせて", Steps = 8, Width = 1024, Height = 1024, SourceImage = Png, Runtime = QwenRuntime.Qwen21,
            Loras = [new("qwen21-style.safetensors", 0.8)],
            Model = "qwen_image_2.1_turbo_bf16.safetensors", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        }, 7),
        ["edit_21_merged.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Make it night.", Steps = 25, Width = 768, Height = 1024, SourceImage = Png, Runtime = QwenRuntime.Qwen21,
            Model = "qwen-image-2.1-merged-aio.safetensors", ModelIsCheckpoint = true,
        }, 1),
        ["t2i_21_gguf.json"] = (new GenerationRequest
        {
            Mode = Mode.T2I, Prompt = "A red fox in the snow, photo.", Steps = 25, Width = 1152, Height = 864, Runtime = QwenRuntime.Qwen21,
            Model = "qwen-image-2.1-custom-Q8_0.gguf", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        }, 42),
        // with a negative prompt
        ["edit_aio_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put the cat in a living room.", NegativePrompt = Unwanted, Steps = 8, Width = 1024, Height = 768,
            SourceImage = Png, Model = "Qwen-Rapid-AIO-example.safetensors", ModelIsCheckpoint = true,
        }, 42),
        ["edit_aio_v23_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put the cat in a living room.", NegativePrompt = Unwanted, Steps = 4, Width = 1024, Height = 768,
            SourceImage = Png, Model = "Qwen-Rapid-AIO-example-v23.safetensors", ModelIsCheckpoint = true,
        }, 42),
        ["edit_2511_lightning_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put the cat in a living room.", NegativePrompt = Unwanted, Steps = 4, Width = 768, Height = 1024, SourceImage = Png,
            Loras = [new("Qwen-Image-Edit-2511-Lightning-4steps-V1.0-bf16.safetensors", 1.0)],
            Model = "qwen_image_edit_2511_bf16.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
        }, 1),
        ["t2i_2512_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.T2I, Prompt = "A living room, photo.", NegativePrompt = Unwanted, Steps = 20, Width = 1024, Height = 1024,
            Model = "qwen_image_2512_fp8_e4m3fn.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
        }, 42),
        ["edit_21_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "Put the cat in a living room.", NegativePrompt = Unwanted, Steps = 25, Width = 1024, Height = 768,
            SourceImage = Png, Runtime = QwenRuntime.Qwen21,
            Model = "qwen_image_2.1_bf16.safetensors", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        }, 42),
        ["t2i_21_turbo_negative.json"] = (new GenerationRequest
        {
            Mode = Mode.T2I, Prompt = "A living room, photo.", NegativePrompt = Unwanted, Steps = 8, Width = 1024, Height = 1024, Runtime = QwenRuntime.Qwen21,
            Model = "qwen_image_2.1_turbo_bf16.safetensors", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        }, 42),
    };

    const string Unwanted = "plants, lamp";

    /// <summary>Every kind of model, for both tabs: (mode, runtime, checkpoint, model, LoRA, steps, CFG without a negative, with one).</summary>
    public static TheoryData<Mode, QwenRuntime, bool, string, string, int, double, double> CfgCases => new()
    {
        { Mode.Edit, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "", 20, 1, WorkflowBuilder.NegativeCfg21 },
        { Mode.T2I, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "", 20, 1, WorkflowBuilder.NegativeCfg21 },
        { Mode.Edit, QwenRuntime.Qwen21, true, "qwen-image-2.1-merged-aio.safetensors", "", 20, 1, WorkflowBuilder.NegativeCfg21 },
        { Mode.Edit, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "", 19, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.T2I, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "", 12, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.T2I, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "", 11, 1, WorkflowBuilder.NegativeCfgLeast21 },
        { Mode.Edit, QwenRuntime.Qwen21, true, "qwen-image-2.1-merged-aio.safetensors", "", 8, 1, WorkflowBuilder.NegativeCfgLeast21 },
        { Mode.T2I, QwenRuntime.Qwen21, false, "qwen_image_2.1_turbo_bf16.safetensors", "", 25, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.T2I, QwenRuntime.Qwen21, false, "qwen_image_2.1_turbo_bf16.safetensors", "", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.Edit, QwenRuntime.Qwen21, false, "qwen_image_2.1_bf16.safetensors", "Qwen-2.1-Turbo-8steps.safetensors", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.Edit, QwenRuntime.Qwen25xx, true, "Qwen-Rapid-AIO-example.safetensors", "", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.Edit, QwenRuntime.Qwen25xx, true, "Qwen-Rapid-AIO-example-v23.safetensors", "", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.Edit, QwenRuntime.Qwen25xx, false, "qwen_image_edit_2511_bf16.safetensors", "Qwen-Image-Edit-2511-Lightning-4steps-V1.0-bf16.safetensors", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.T2I, QwenRuntime.Qwen25xx, false, "qwen_image_2512_fp8_e4m3fn.safetensors", "Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors", 8, 1, WorkflowBuilder.NegativeCfgFewSteps },
        { Mode.Edit, QwenRuntime.Qwen25xx, false, "qwen_image_edit_2511_bf16.safetensors", "", 20, 4, 4 },
        { Mode.T2I, QwenRuntime.Qwen25xx, false, "qwen_image_2512_fp8_e4m3fn.safetensors", "", 20, 4, 4 },
    };

    /// <summary>What is written reaches the sampler at a CFG that uses it; an empty box (or blanks) leaves the workflow as it is
    /// without the field. The fast mode and the precision stay options of their own.</summary>
    [Theory]
    [MemberData(nameof(CfgCases))]
    public void NegativePromptIsUsedOnlyWhenWritten(Mode mode, QwenRuntime runtime, bool checkpoint, string model, string lora, int steps, double plain, double withNegative)
    {
        GenerationRequest R(string negative, bool fast = false, string precision = "16bit") => new()
        {
            Mode = mode, Runtime = runtime, ModelIsCheckpoint = checkpoint, Model = model, Prompt = "a room", NegativePrompt = negative,
            Loras = lora.Length > 0 ? [new LoraChoice(lora, 1)] : [], Steps = steps, Width = 1024, Height = 1024, TextEncoder = "t", Vae = "v",
            SourceImage = mode == Mode.Edit ? Png : null, Fast = fast, Precision = precision,
        };
        (string Text, JsonObject? Node, double Cfg) Negative(GenerationRequest r)
        {
            var w = WorkflowBuilder.Build(r, 3);
            var sampler = w.Select(p => p.Value!["inputs"]!.AsObject()).Single(i => i.ContainsKey("cfg"));
            var id = sampler["negative"]![0]!.ToString();
            while (w[id]!["inputs"]!["conditioning"] is { } next)
                id = next[0]!.ToString();
            var i = w[id]!["inputs"]!.AsObject();
            return ((i["negative_prompt"] ?? i["prompt"] ?? i["text"])!.ToString(), w[id]!.AsObject(), (double)sampler["cfg"]!);
        }
        var empty = WorkflowBuilder.RequestBody(R(""), 3).ToJsonString();
        Assert.Equal(empty, WorkflowBuilder.RequestBody(R(" \r\n "), 3).ToJsonString());
        Assert.Equal(plain, Negative(R("")).Cfg);
        var (text, node, cfg) = Negative(R(Unwanted));
        Assert.Equal((Unwanted, withNegative), (text, cfg));
        Assert.True(cfg > 1);
        Assert.Equal(plain == 1, WorkflowBuilder.NegativeRaisesCfg(R("")));
        Assert.Equal(withNegative, WorkflowBuilder.NegativeCfg(R("")));
        Assert.Equal(plain == 1 && withNegative < WorkflowBuilder.NegativeCfg21, WorkflowBuilder.NegativeIsWeak(R("")));
        // an edit: the source image is on both sides
        if (mode == Mode.Edit && runtime == QwenRuntime.Qwen25xx)
        {
            Assert.Equal("TextEncodeQwenImageEditPlus", node!["class_type"]!.ToString());
            Assert.Equal("6", node["inputs"]!["image1"]![0]!.ToString());
            Assert.NotNull(node["inputs"]!["vae"]);
        }
        var both = WorkflowBuilder.RequestBody(R(Unwanted, fast: true, precision: "4bit"), 3);
        Assert.Equal((true, "4bit"), ((bool)both["options"]!["fast"]!, both["options"]!["precision"]!.ToString()));
        Assert.Equal(WorkflowBuilder.Build(R(Unwanted), 3).ToJsonString(), both["workflow"]!.ToJsonString());
    }

    [Fact]
    public void GoldenWorkflows()
    {
        var update = Environment.GetEnvironmentVariable("ARQUI_UPDATE_GOLDEN") == "1";
        foreach (var (name, (r, seed)) in Cases)
        {
            var text = WorkflowBuilder.Build(r, seed).ToJsonString(WorkflowBuilder.Pretty).Replace("\r\n", "\n") + "\n";
            var path = Repo.Golden(name);
            if (update)
                File.WriteAllText(path, text);
            Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), text);
        }
    }

    /// <summary>sd-server --arq-preload reads the open tab's models before the first job: the workflow names them, with no
    /// source image and no LoRA. tests/test_arqui_workflows.py checks that sd-server loads them as the job does.</summary>
    [Fact]
    public void PreloadNamesTheModelsOnly()
    {
        var update = Environment.GetEnvironmentVariable("ARQUI_UPDATE_GOLDEN") == "1";
        var cases = new Dictionary<string, GenerationRequest>
        {
            ["preload_edit_aio.json"] = WorkflowBuilder.PreloadRequest(Mode.Edit, "Qwen-Rapid-AIO-example.safetensors", true, "", ""),
            ["preload_edit_aio_v23.json"] = WorkflowBuilder.PreloadRequest(Mode.Edit, "Qwen-Rapid-AIO-example-v23.safetensors", true, "", ""),
            ["preload_t2i_2512.json"] = WorkflowBuilder.PreloadRequest(Mode.T2I, "qwen_image_2512_fp8_e4m3fn.safetensors", false,
                "qwen_2.5_vl_7b_fp8_scaled.safetensors", "qwen_image_vae.safetensors"),
            ["preload_21.json"] = WorkflowBuilder.PreloadRequest(Mode.Edit, "qwen_image_2.1_bf16.safetensors", false,
                "qwen3vl_8b_bf16.safetensors", "qwen_image_2.1_vae_bf16.safetensors", QwenRuntime.Qwen21),
        };
        foreach (var (name, r) in cases)
        {
            var body = WorkflowBuilder.PreloadBody(r);
            Assert.Equal(["workflow"], body.Select(p => p.Key));
            var w = body["workflow"]!.AsObject();
            Assert.DoesNotContain(w, p => p.Value!["class_type"]!.ToString() == "LoraLoaderModelOnly");
            var text = w.ToJsonString(WorkflowBuilder.Pretty).Replace("\r\n", "\n") + "\n";
            var path = Repo.Golden(name);
            if (update)
                File.WriteAllText(path, text);
            Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), text);
        }
    }

    static JsonObject NodeOf(JsonObject w, string cls) => w.Select(p => p.Value as JsonObject).Single(n => n!["class_type"]!.ToString() == cls)!;

    [Fact]
    public void T2IUsesTheTemplateValues()
    {
        var (r, seed) = Cases["t2i_2512.json"];
        var w = WorkflowBuilder.Build(r, seed);
        var k = NodeOf(w, "KSampler")["inputs"]!;
        Assert.Equal(4.0, (double)k["cfg"]!);
        Assert.Equal(20, (int)k["steps"]!);
        Assert.Equal(42, (long)k["seed"]!);
        Assert.Equal(3.1, (double)NodeOf(w, "ModelSamplingAuraFlow")["inputs"]!["shift"]!);
        var latent = NodeOf(w, "EmptySD3LatentImage")["inputs"]!;
        Assert.Equal(1024, (int)latent["width"]!);
        Assert.Equal(WorkflowBuilder.T2INegative, w["11"]!["inputs"]!["text"]!.ToString());
        Assert.DoesNotContain(w, p => p.Value!["class_type"]!.ToString() == "LoadImage");
    }

    [Fact]
    public void LightningLoraRunsAtCfg1AndLorasChain()
    {
        var (r, seed) = Cases["t2i_2512_lightning_lora.json"];
        var w = WorkflowBuilder.Build(r, seed);
        Assert.Equal(1.0, (double)NodeOf(w, "KSampler")["inputs"]!["cfg"]!);
        Assert.Equal("1", w["20"]!["inputs"]!["model"]![0]!.ToString());
        Assert.Equal("20", w["21"]!["inputs"]!["model"]![0]!.ToString());
        Assert.Equal("21", w["4"]!["inputs"]!["model"]![0]!.ToString());
        Assert.Equal(0.7, (double)w["21"]!["inputs"]!["strength_model"]!);
    }

    [Fact]
    public void AioEditHasTheShapeOfTheCustomWorkflow()
    {
        var (r, seed) = Cases["edit_aio_lora.json"];
        var w = WorkflowBuilder.Build(r, seed);
        var k = NodeOf(w, "ClownsharKSampler_Beta")["inputs"]!;
        Assert.Equal(1.0, (double)k["cfg"]!);
        Assert.Equal("linear/euler", k["sampler_name"]!.ToString());
        Assert.Equal("Qwen-Rapid-AIO-example.safetensors", NodeOf(w, "CheckpointLoaderSimple")["inputs"]!["ckpt_name"]!.ToString());
        Assert.Equal(3.0, (double)NodeOf(w, "ModelSamplingAuraFlow")["inputs"]!["shift"]!);
        var body = WorkflowBuilder.RequestBody(r, seed);
        Assert.Equal(Convert.ToBase64String(Png), body["images"]!["image"]!.ToString());
        // the size as in custom_qwen_image_i2i.json: LoadImage → ImageScaleToTotalPixels → VAEEncode; the encoders take the source itself
        Assert.DoesNotContain(w, p => p.Value!["class_type"]!.ToString() == "EmptySD3LatentImage");
        var scale = NodeOf(w, "ImageScaleToTotalPixels")["inputs"]!;
        Assert.Equal(0.75, (double)scale["megapixels"]!);   // 1024 × 768
        Assert.Equal("lanczos", scale["upscale_method"]!.ToString());
        Assert.Equal(1, (int)scale["resolution_steps"]!);
        Assert.Equal("6", scale["image"]![0]!.ToString());
        Assert.Equal("14", NodeOf(w, "VAEEncode")["inputs"]!["pixels"]![0]!.ToString());
        Assert.Equal("7", k["latent_image"]![0]!.ToString());
        Assert.Equal("6", NodeOf(w, "TextEncodeQwenImageEditPlus")["inputs"]!["image1"]![0]!.ToString());
        // the reference latent has the same area, not the 1 MP of TextEncodeQwenImageEditPlus
        Assert.Equal(0.75, (double)body["options"]!["ref_megapixels"]!);
    }

    /// <summary>The Qwen-Rapid-AIO after v11 gets the settings its author gives: euler_ancestral / beta at cfg 1, the shift ComfyUI
    /// uses without a node, and an empty negative.</summary>
    [Fact]
    public void NewAioHasTheOfficialSettings()
    {
        var (r, seed) = Cases["edit_aio_v23.json"];
        var w = WorkflowBuilder.Build(r, seed);
        var k = NodeOf(w, "KSampler")["inputs"]!;
        Assert.Equal((4, 1.0, "euler_ancestral", "beta"), ((int)k["steps"]!, (double)k["cfg"]!, k["sampler_name"]!.ToString(), k["scheduler"]!.ToString()));
        Assert.DoesNotContain(w, p => p.Value!["class_type"]!.ToString() is "ModelSamplingAuraFlow" or "CFGNorm" or "ClownsharKSampler_Beta" or "FluxKontextMultiReferenceLatentMethod");
        Assert.Equal("20", k["model"]![0]!.ToString());  // straight from the LoRA
        Assert.Equal("6", w["10"]!["inputs"]!["image1"]![0]!.ToString());
        Assert.Equal("", w["11"]!["inputs"]!["prompt"]!.ToString());
        Assert.Null(w["11"]!["inputs"]!["image1"]);
        // the size and the reference are made as for the other edits
        Assert.Equal(0.75, (double)NodeOf(w, "ImageScaleToTotalPixels")["inputs"]!["megapixels"]!);
        Assert.Equal(0.75, (double)WorkflowBuilder.RequestBody(r, seed)["options"]!["ref_megapixels"]!);
    }

    /// <summary>Up to v11, and without a version in the name, the AIO workflow is the one it always was.</summary>
    [Theory]
    [InlineData("Qwen-Rapid-AIO-example.safetensors")]
    [InlineData("Qwen-Rapid-AIO-example-v11.4.safetensors")]
    [InlineData("Qwen-Rapid-AIO-v1-8step.safetensors")]
    public void OldAioKeepsItsWorkflow(string model)
    {
        var (r, seed) = Cases["edit_aio_lora.json"];
        var old = new GenerationRequest
        {
            Mode = r.Mode, Prompt = r.Prompt, Steps = r.Steps, Width = r.Width, Height = r.Height, Loras = r.Loras, SourceImage = Png,
            Model = model, ModelIsCheckpoint = true,
        };
        var text = WorkflowBuilder.Build(old, seed).ToJsonString(WorkflowBuilder.Pretty).Replace("\r\n", "\n") + "\n";
        Assert.Equal(File.ReadAllText(Repo.Golden("edit_aio_lora.json")).Replace("\r\n", "\n"), text.Replace(model, r.Model));
    }

    [Theory]
    [InlineData("Qwen-Rapid-AIO-example.safetensors", null)]
    [InlineData("Qwen-Rapid-AIO-example-v11.4.safetensors", 11)]
    [InlineData("Qwen-Rapid-AIO-v1-8step.safetensors", 1)]
    [InlineData("Qwen-Rapid-AIO-example-v12.safetensors", 12)]
    [InlineData("v5/Qwen-Rapid-AIO-example-v18.1.safetensors", 18)]
    [InlineData("v23\\Qwen-Rapid-AIO-example.safetensors", null)]
    [InlineData("qwen_rapid_aio_example_V23.safetensors", 23)]
    [InlineData("qwen-image-2.1-merged-aio.safetensors", null)]
    public void RapidAioVersionComesFromTheName(string name, int? version)
    {
        Assert.Equal(version, ModelScanner.RapidAioVersion(name));
        Assert.Equal(version > 11, ModelScanner.IsNewRapidAio(name));
    }

    [Fact]
    public void Edit1MPIsTheCustomWorkflow()
    {
        // a square source at long side 1024 is custom_qwen_image_i2i.json (1 MP, reference 1 MP)
        var (r, seed) = Cases["edit_aio_lora.json"];
        var square = new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = r.Prompt, Steps = 8, Width = 1024, Height = 1024, SourceImage = Png,
            Model = r.Model, ModelIsCheckpoint = true,
        };
        Assert.Equal(1.0, (double)NodeOf(WorkflowBuilder.Build(square, seed), "ImageScaleToTotalPixels")["inputs"]!["megapixels"]!);
        Assert.Equal(1.0, (double)WorkflowBuilder.RequestBody(square, seed)["options"]!["ref_megapixels"]!);
    }

    /// <summary>Fast mode is an option of sd-server: the workflow stays the same, and with the mode off so does the request.</summary>
    [Fact]
    public void FastModeIsOnlyAnOption()
    {
        static GenerationRequest T2I(bool fast) => new()
        {
            Mode = Mode.T2I, Prompt = "a cat", Steps = 25, Width = 1024, Height = 1024, Runtime = QwenRuntime.Qwen21, Fast = fast,
            Model = "qwen-image-2.1-custom-Q8_0.gguf", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        };
        var on = WorkflowBuilder.RequestBody(T2I(true), 3);
        Assert.Equal("""{"fast":true}""", on["options"]!.ToJsonString());
        on.Remove("options");
        Assert.Equal(WorkflowBuilder.RequestBody(T2I(false), 3).ToJsonString(), on.ToJsonString());
        // a 2.1 GGUF is loaded in another precision in fast mode, so the preload has to know the mode too
        var (r, _) = Cases["t2i_21_gguf.json"];
        var preload = WorkflowBuilder.PreloadBody(WorkflowBuilder.PreloadRequest(Mode.T2I, r.Model, false, r.TextEncoder, r.Vae, r.Runtime, fast: true));
        Assert.Equal("""{"fast":true}""", preload["options"]!.ToJsonString());
    }

    /// <summary>The precision of the weights: an option of its own, with or without the fast mode; for 16bit nothing is sent.</summary>
    [Theory]
    [InlineData("auto")]
    [InlineData("8bit")]
    [InlineData("5bit")]
    [InlineData("4bit")]
    public void PrecisionIsOnlyAnOption(string precision)
    {
        static GenerationRequest T2I(bool fast, string precision) => new()
        {
            Mode = Mode.T2I, Prompt = "a cat", Steps = 25, Width = 1024, Height = 1024, Runtime = QwenRuntime.Qwen21, Fast = fast, Precision = precision,
            Model = "qwen_image_2.1_bf16.safetensors", TextEncoder = "qwen3vl_8b_bf16.safetensors", Vae = "qwen_image_2.1_vae_bf16.safetensors",
        };
        Assert.Equal("16bit", new GenerationRequest { Mode = Mode.T2I, Prompt = "", Model = "", TextEncoder = "", Vae = "" }.Precision);
        Assert.Null(WorkflowBuilder.RequestBody(T2I(false, "16bit"), 3)["options"]);
        foreach (var fast in new[] { false, true })
        {
            var want = $$"""{{{(fast ? "\"fast\":true," : "")}}"precision":"{{precision}}"}""";
            var r = T2I(fast, precision);
            var on = WorkflowBuilder.RequestBody(r, 3);
            Assert.Equal(want, on["options"]!.ToJsonString());
            // the preload reads the weights the way the job will
            Assert.Equal(want, WorkflowBuilder.PreloadBody(WorkflowBuilder.PreloadRequest(Mode.T2I, r.Model, false, r.TextEncoder, r.Vae, r.Runtime, fast, precision))["options"]!.ToJsonString());
            on.Remove("options");
            Assert.Equal(WorkflowBuilder.RequestBody(T2I(false, "16bit"), 3).ToJsonString(), on.ToJsonString());
        }
    }

    /// <summary>A 25xx edit has its reference area in the options too.</summary>
    [Fact]
    public void FastModeKeepsTheOtherOptions()
    {
        var r = new GenerationRequest
        {
            Mode = Mode.Edit, Prompt = "hat", Width = 1024, Height = 1024, Model = "Qwen-Rapid-AIO-example.safetensors",
            ModelIsCheckpoint = true, SourceImage = [1], Fast = true,
        };
        var options = WorkflowBuilder.RequestBody(r, 1)["options"]!;
        Assert.Equal(1.0, (double)options["ref_megapixels"]!);
        Assert.True((bool)options["fast"]!);
    }

    [Fact]
    public void T2ISendsNoOptions()
    {
        var (r, seed) = Cases["t2i_2512.json"];
        Assert.Null(WorkflowBuilder.RequestBody(r, seed)["options"]);
    }

    /// <summary>sd-server's reference size: area_size(w, h, ref_megapixels · 1024², 8) in arq_workflow.hpp.</summary>
    static (int W, int H) RefSize(int w, int h, double megapixels)
    {
        var scale = Math.Sqrt(megapixels * Sizes.Megapixel / ((double)w * h));
        return ((int)Math.Round(w * scale / 8, MidpointRounding.ToEven) * 8, (int)Math.Round(h * scale / 8, MidpointRounding.ToEven) * 8);
    }

    [Theory]
    [InlineData(3000, 2000)]
    [InlineData(2000, 3000)]
    [InlineData(1600, 1200)]
    [InlineData(1080, 1920)]
    [InlineData(1024, 1024)]
    [InlineData(4032, 3024)]
    [InlineData(333, 1000)]
    public void EditReferenceMatchesTheOutputAtEveryLongSide(int sw, int sh)
    {
        foreach (var longSide in Sizes.LongSides)
        {
            var size = Sizes.FromLongSide(sw, sh, longSide);
            var r = new GenerationRequest { Mode = Mode.Edit, Width = size.Width, Height = size.Height };
            var mp = WorkflowBuilder.RefMegapixels(r);
            var (rw, rh) = RefSize(sw, sh, mp);
            var output = Sizes.ScaledToTotalPixels(sw, sh, mp);
            // the reference is the output rounded instead of cut down to 8, as in the workflow at 1 MP: no crop, no zoom
            // (with the old 1 MP reference a 3:2 source at long side 1024 had a 1254 × 836 reference for a 1024 × 688 output)
            Assert.InRange(rw - output.Width, 0, 8);
            Assert.InRange(rh - output.Height, 0, 8);
            // and the output keeps the long side chosen in the window (within 8 px)
            Assert.InRange(output.Width - size.Width, -8, 8);
            Assert.InRange(output.Height - size.Height, -8, 8);
        }
    }

    [Fact]
    public void Edit2511HasTimestepZero()
    {
        var (r, seed) = Cases["edit_2511.json"];
        var w = WorkflowBuilder.Build(r, seed);
        Assert.Equal(2, w.Count(p => p.Value!["class_type"]!.ToString() == "FluxKontextMultiReferenceLatentMethod"));
        Assert.Equal(3.1, (double)NodeOf(w, "ModelSamplingAuraFlow")["inputs"]!["shift"]!);
        Assert.Equal(4.0, (double)NodeOf(w, "KSampler")["inputs"]!["cfg"]!);
    }

    [Fact]
    public void Qwen21EditHasTheShapeOfTheCustomWorkflow()
    {
        var (r, seed) = Cases["edit_21.json"];
        var w = WorkflowBuilder.Build(r, seed);
        var k = NodeOf(w, "KSampler")["inputs"]!;
        Assert.Equal((25, 1.0, "euler", "simple"), ((int)k["steps"]!, (double)k["cfg"]!, k["sampler_name"]!.ToString(), k["scheduler"]!.ToString()));
        // the reference and the output are the same scaled image: another size shifts the picture
        var scale = NodeOf(w, "ImageScaleToTotalPixels")["inputs"]!;
        Assert.Equal((0.75, 32), ((double)scale["megapixels"]!, (int)scale["resolution_steps"]!));
        var text = NodeOf(w, "TextEncodeQwenImage21")["inputs"]!;
        Assert.Equal("14", text["images.image_1"]![0]!.ToString());
        Assert.Equal(0, (int)text["resolution"]!);
        Assert.Equal("14", NodeOf(w, "VAEEncode")["inputs"]!["pixels"]![0]!.ToString());
        // nothing of the 25xx workflow
        Assert.DoesNotContain(w, p => p.Value!["class_type"]!.ToString() is "ModelSamplingAuraFlow" or "CFGNorm" or "TextEncodeQwenImageEditPlus");
        Assert.Null(WorkflowBuilder.RequestBody(r, seed)["options"]);
        Assert.Equal(Convert.ToBase64String(Png), WorkflowBuilder.RequestBody(r, seed)["images"]!["image"]!.ToString());
    }

    [Fact]
    public void TurboTakesItsSigmasAtEightSteps()
    {
        GenerationRequest R(string model, int steps, params LoraChoice[] loras) => new()
        {
            Mode = Mode.T2I, Prompt = "x", Steps = steps, Width = 1024, Height = 1024, Runtime = QwenRuntime.Qwen21,
            Model = model, TextEncoder = "t", Vae = "v", Loras = loras,
        };
        bool Manual(GenerationRequest r) => WorkflowBuilder.Build(r, 1).Any(p => p.Value!["class_type"]!.ToString() == "ManualSigmas");
        Assert.True(Manual(R("qwen_image_2.1_turbo_bf16.safetensors", 8)));
        Assert.False(Manual(R("qwen_image_2.1_turbo_bf16.safetensors", 6)));
        Assert.False(Manual(R("qwen_image_2.1_bf16.safetensors", 8)));
        Assert.True(Manual(R("qwen_image_2.1_bf16.safetensors", 8, new LoraChoice("Qwen-2.1-Turbo-8steps.safetensors", 1))));
        Assert.Equal(9, WorkflowBuilder.TurboSigmas21.Split(',').Length);
    }

    [Fact]
    public void Qwen21SidesAreMultiplesOf32()
    {
        var bad = new GenerationRequest { Mode = Mode.T2I, Model = "m", TextEncoder = "t", Vae = "v", Width = 1328, Height = 1328, Runtime = QwenRuntime.Qwen21 };
        Assert.Throws<ArgumentException>(() => WorkflowBuilder.Build(bad, 1));
    }

    [Fact]
    public void BadRequestsAreRefused()
    {
        var (r, _) = Cases["t2i_2512.json"];
        Assert.Throws<ArgumentException>(() => WorkflowBuilder.Build(r, -1));
        Assert.Throws<ArgumentException>(() => WorkflowBuilder.Build(new GenerationRequest { Mode = Mode.T2I, Model = "m", TextEncoder = "t", Vae = "v", Width = 1000, Height = 1024 }, 1));
        Assert.Throws<ArgumentException>(() => WorkflowBuilder.Build(new GenerationRequest { Mode = Mode.Edit, Model = "m", ModelIsCheckpoint = true, Width = 1024, Height = 1024 }, 1));
        Assert.Throws<ArgumentException>(() => WorkflowBuilder.Build(new GenerationRequest { Mode = Mode.T2I, Model = "m", Width = 1024, Height = 1024 }, 1));
    }
}
