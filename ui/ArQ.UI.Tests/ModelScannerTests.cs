using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class ModelScannerTests
{
    [Fact]
    public void StabilityMatrixDataFolderFindsTheQwenFamilyOnly()
    {
        using var t = new TempDir();
        var data = FakeModels.StabilityMatrix(t.Path);
        foreach (var chosen in new[] { data, Path.Combine(data, "Models"), t.Path })
        {
            var r = ModelScanner.Scan(chosen);
            Assert.Equal(FolderLayout.StabilityMatrix, r.Layout);
            Assert.Equal(Path.GetFullPath(Path.Combine(data, "Models")), r.Root);
            Assert.Equal(["qwen_image_2512_fp8_e4m3fn.safetensors"], r.T2IModels.Select(m => m.Name));
            // the AIO first, then the separate edit models
            Assert.Equal(["Qwen-Rapid-AIO-example.safetensors", "qwen_image_edit_2511_bf16.safetensors"], r.EditModels.Select(m => m.Name));
            Assert.True(r.EditModels[0].IsCheckpoint);
            Assert.Equal("StableDiffusion", r.EditModels[0].Folder);
            Assert.False(r.EditModels[1].IsCheckpoint);
            Assert.Equal(["qwen_2.5_vl_7b_fp8_scaled.safetensors"], r.TextEncoders.Select(m => m.Name));
            Assert.Equal(["qwen_image_vae.safetensors"], r.Vaes.Select(m => m.Name));
            Assert.Equal(["Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors", "qwen_style_lora.safetensors", "styles/qwen-edit-detail.safetensors"],
                r.Loras.Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase));
            Assert.Empty(r.Missing);
            // not the Qwen-Image family: SD1.5 / SDXL / Flux / Z-Image / Qwen-Image 2.1 / GGUF / Qwen3 TE
            var names = r.All.Select(m => m.Name).ToList();
            foreach (var other in new[] { "sd15_checkpoint.safetensors", "sd_xl_base_1.0_0.9vae.safetensors", "flux-2-klein-9b-fp8.safetensors",
                         "z_image_turbo_bf16.safetensors", "qwen_image_2.1_bf16.safetensors", "qwen-image-2.1-finetune-Q8_0.gguf", "qwen_3_4b.safetensors",
                         "qwen_image_2.1_vae_bf16.safetensors", "ae.safetensors", "qwen_image_fp8_e4m3fn.safetensors",
                         "z_image_style_lora.safetensors", "sdxl_style_lora.safetensors" })
                Assert.DoesNotContain(other, names);
        }
    }

    /// <summary>The 2.1 family is told from the headers, so a model made from it is found under any name.</summary>
    [Fact]
    public void Qwen21IsFoundByItsHeader()
    {
        using var t = new TempDir();
        var r = ModelScanner.Scan(FakeModels.WithQwen21(t.Path));
        // the 25xx models stay first; a 2.1 model makes images from text and edits, so it is in both lists
        Assert.Equal("qwen_image_2512_fp8_e4m3fn.safetensors", r.T2IModels[0].Name);
        Assert.Equal(["merged21.safetensors", "my-finetune.safetensors", "qwen-image-2.1-finetune-Q8_0.gguf", "qwen_image_2.1_bf16.safetensors",
            "qwen_image_2.1_turbo_bf16.safetensors"], r.T2IModels.Skip(1).Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(QwenRuntime.Qwen25xx, r.T2IModels[0].Runtime);
        Assert.Equal(["Qwen-Rapid-AIO-example.safetensors", "qwen_image_edit_2511_bf16.safetensors"], r.EditModels.Take(2).Select(m => m.Name));
        var edit21 = r.EditModels.Skip(2).ToList();
        Assert.Equal(5, edit21.Count);
        Assert.All(edit21, m => Assert.Equal(QwenRuntime.Qwen21, m.Runtime));
        // the merged one holds its text encoder and VAE
        Assert.Equal(["merged21.safetensors"], edit21.Where(m => m.IsCheckpoint).Select(m => m.Name));
        Assert.True(r.T2IModels.Single(m => m.Name == "merged21.safetensors").IsCheckpoint);
        // text encoders and VAEs by runtime; Qwen3-VL 4B is not one of them
        Assert.Equal(["qwen3vl_8b_bf16.safetensors"], r.TextEncoders.Where(m => m.Runtime == QwenRuntime.Qwen21).Select(m => m.Name));
        Assert.Equal(["qwen_2.5_vl_7b_fp8_scaled.safetensors"], r.TextEncoders.Where(m => m.Runtime == QwenRuntime.Qwen25xx).Select(m => m.Name));
        Assert.Equal(["qwen_image_2.1_vae_bf16.safetensors"], r.Vaes.Where(m => m.Runtime == QwenRuntime.Qwen21).Select(m => m.Name));
        Assert.DoesNotContain(r.All, m => m.Name is "qwen-image-2512-Q8_0.gguf" or "qwen3vl_4b.safetensors");
        Assert.Empty(r.Missing);
    }

    [Fact]
    public void LorasFitOneRuntimeByTheirWidth()
    {
        using var t = new TempDir();
        var r = ModelScanner.Scan(FakeModels.WithQwen21(t.Path));
        ModelFile Lora(string name) => r.Find(ModelKind.Lora, name)!;
        Assert.True(Lora("style21.safetensors").Fits(QwenRuntime.Qwen21));
        Assert.False(Lora("style21.safetensors").Fits(QwenRuntime.Qwen25xx));
        Assert.True(Lora("style25.safetensors").Fits(QwenRuntime.Qwen25xx));
        Assert.False(Lora("style25.safetensors").Fits(QwenRuntime.Qwen21));
        // the sizes do not tell: offered for both
        Assert.True(Lora("qwen_style_lora.safetensors").AnyRuntime);
        Assert.True(Lora("qwen_style_lora.safetensors").Fits(QwenRuntime.Qwen21));
    }

    [Fact]
    public void Missing21PartsAreNamedWhenA21ModelIsThere()
    {
        using var t = new TempDir();
        var data = FakeModels.WithQwen21(t.Path, complete: false);
        // the VAE of StabilityMatrix() has the name but not the shapes of the 2.1 VAE
        Assert.Equal(
            [
                new MissingModel(ModelKind.TextEncoder, "qwen3vl_8b_bf16.safetensors", "TextEncoders", QwenRuntime.Qwen21),
                new MissingModel(ModelKind.Vae, "qwen_image_2.1_vae_bf16.safetensors", "VAE", QwenRuntime.Qwen21),
            ],
            ModelScanner.Scan(data).Missing);
    }

    [Fact]
    public void ComfyUIFolderIsRecognized()
    {
        using var t = new TempDir();
        var comfy = FakeModels.ComfyUI(t.Path);
        foreach (var chosen in new[] { comfy, Path.Combine(comfy, "models"), t.Path })
        {
            var r = ModelScanner.Scan(chosen);
            Assert.Equal(FolderLayout.ComfyUI, r.Layout);
            Assert.Equal(Path.GetFullPath(Path.Combine(comfy, "models")), r.Root);
            Assert.Equal(["qwen_image_2512_bf16.safetensors"], r.T2IModels.Select(m => m.Name));
            Assert.Equal(["qwen_image_edit_2509_fp8_e4m3fn.safetensors"], r.EditModels.Select(m => m.Name));
            Assert.Equal("diffusion_models", r.EditModels[0].Folder);
            Assert.Equal(["qwen_2.5_vl_7b_fp8_scaled.safetensors"], r.TextEncoders.Select(m => m.Name));
            Assert.Equal(["qwen_image_vae.safetensors"], r.Vaes.Select(m => m.Name));
            Assert.Equal(["Qwen-Image-Edit-2509-Lightning-4steps-V1.0-bf16.safetensors"], r.Loras.Select(m => m.Name));
            Assert.Empty(r.Missing);
        }
    }

    [Fact]
    public void MissingModelsSayWhatAndWhere()
    {
        using var t = new TempDir();
        var data = FakeModels.StabilityMatrix(t.Path, complete: false);
        var r = ModelScanner.Scan(data);
        Assert.Equal(
            [
                new MissingModel(ModelKind.T2IModel, "qwen_image_2512_fp8_e4m3fn.safetensors", "DiffusionModels"),
                new MissingModel(ModelKind.Vae, "qwen_image_vae.safetensors", "VAE"),
            ],
            r.Missing);

        using var c = new TempDir();
        Directory.CreateDirectory(Path.Combine(c.Path, "models", "diffusion_models"));
        Directory.CreateDirectory(Path.Combine(c.Path, "models", "loras"));
        var comfy = ModelScanner.Scan(c.Path);
        Assert.Equal(FolderLayout.ComfyUI, comfy.Layout);
        Assert.Equal(["diffusion_models", "diffusion_models", "text_encoders", "vae"], comfy.Missing.Select(m => m.Folder));
    }

    [Fact]
    public void NotAModelFolder()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(Path.Combine(t.Path, "Pictures"));
        var r = ModelScanner.Scan(t.Path);
        Assert.Equal(FolderLayout.None, r.Layout);
        Assert.Equal(4, r.Missing.Count);
        Assert.Equal(FolderLayout.None, ModelScanner.Scan(Path.Combine(t.Path, "nothing-here")).Layout);
    }

    [Fact]
    public void ScanOnlyReads()
    {
        using var t = new TempDir();
        var data = FakeModels.StabilityMatrix(t.Path);
        var before = Directory.GetFileSystemEntries(t.Path, "*", SearchOption.AllDirectories).Order().ToList();
        var times = before.Where(File.Exists).ToDictionary(f => f, File.GetLastWriteTimeUtc);
        ModelScanner.Scan(data);
        Assert.Equal(before, Directory.GetFileSystemEntries(t.Path, "*", SearchOption.AllDirectories).Order().ToList());
        foreach (var (f, time) in times)
            Assert.Equal(time, File.GetLastWriteTimeUtc(f));
    }

    [Fact]
    public void LoraHeaderTest()
    {
        using var t = new TempDir();
        var bad = Path.Combine(t.Path, "bad.safetensors");
        File.WriteAllBytes(bad, [1, 2, 3]);
        Assert.False(ModelScanner.LoraTargetsQwen(bad));
        Assert.Null(ModelScanner.SafetensorsKeys(Path.Combine(t.Path, "none.safetensors")));
    }

    [Fact]
    public void StepBytesLeaveOutWhatTheStepsDoNotRead()
    {
        using var t = new TempDir();
        ModelFile File_(string name, string folder, string prefix, QwenRuntime runtime = QwenRuntime.Qwen25xx)
        {
            var path = Path.Combine(t.Path, name);
            FakeModels.Sized(path, (prefix + "transformer_blocks.0.attn.to_q.weight", 600), (prefix + "transformer_blocks.0.img_mod.1.weight", 250),
                (prefix + "transformer_blocks.0.txt_mod.1.weight", 250), (prefix + "norm_out.linear.weight", 7),
                (prefix.Length > 0 ? "text_encoders.model.layers.0.weight" : "img_in.weight", 40));
            return new ModelFile(ModelKind.EditModel, name, folder, path, 5000) { Runtime = runtime };
        }
        Assert.Equal(647, ModelScanner.StepBytes(File_("qwen_image_edit_2511_bf16.safetensors", "DiffusionModels", "")));
        Assert.Equal(607, ModelScanner.StepBytes(File_("Qwen-Rapid-AIO-example.safetensors", "StableDiffusion", "model.diffusion_model.")));
        Assert.Equal(5000, ModelScanner.StepBytes(File_("qwen_image_2.1_bf16.safetensors", "DiffusionModels", "", QwenRuntime.Qwen21)));
        var gguf = Path.Combine(t.Path, "qwen-image-2512-Q8_0.gguf");
        File.WriteAllBytes(gguf, [1, 2, 3]);
        Assert.Equal(3, ModelScanner.StepBytes(new ModelFile(ModelKind.EditModel, "qwen-image-2512-Q8_0.gguf", "Unet", gguf, 3)));
        // fast mode reads a 2.1 GGUF as BF16; nothing else changes
        var q8 = new ModelFile(ModelKind.T2IModel, "qwen-image-2.1-custom-Q8_0.gguf", "Unet", gguf, 7_600_000_000) { Runtime = QwenRuntime.Qwen21 };
        Assert.Equal((7_600_000_000, ModelScanner.Bf16Bytes21), (ModelScanner.LoadedBytes(q8, false), ModelScanner.LoadedBytes(q8, true)));
        Assert.Equal((7_600_000_000, ModelScanner.Bf16Bytes21), (ModelScanner.StepBytes(q8, false), ModelScanner.StepBytes(q8, true)));
        Assert.Equal(5000, ModelScanner.StepBytes(File_("qwen_image_2.1_bf16.safetensors", "DiffusionModels", "", QwenRuntime.Qwen21), true));
        Assert.Equal(607, ModelScanner.StepBytes(File_("Qwen-Rapid-AIO-example.safetensors", "StableDiffusion", "model.diffusion_model."), true));
    }

    /// <summary>Matrices get smaller (Q8_0: 34 bytes for 32 values, Q5_K: 176 and Q4_K: 144 for 256); vectors stay, and so do 8-bit
    /// weights asked for as 8-bit, and below 8 bits the layers around the blocks. A file is never held larger than it is.</summary>
    [Fact]
    public void HeldStepOfEachPrecision()
    {
        using var t = new TempDir();
        ModelFile Model(string name, params (string, string, long[])[] tensors)
        {
            var path = Path.Combine(t.Path, name);
            FakeModels.Typed(path, tensors);
            return new ModelFile(ModelKind.EditModel, name, "DiffusionModels", path, 100_000);
        }
        var bf16 = Model("qwen_image_edit_2511_bf16.safetensors", ("transformer_blocks.0.attn.to_q.weight", "BF16", [64, 32]), ("transformer_blocks.0.attn.to_q.bias", "BF16", [64]),
            ("transformer_blocks.0.img_mod.1.weight", "BF16", [64, 32]), ("transformer_blocks.0.attn.to_k.weight", "F8_E4M3", [32, 32]),
            ("proj_out.weight", "BF16", [8, 32]));
        Assert.Equal((4096 + 128 + 1024 + 512, 16), ModelScanner.HeldStep(bf16, false, "16bit"));
        Assert.Equal((2176 + 128 + 1024 + 272, 8), ModelScanner.HeldStep(bf16, false, "8bit"));
        Assert.Equal((1408 + 128 + 704 + 512, 5), ModelScanner.HeldStep(bf16, false, "5bit"));
        Assert.Equal((1152 + 128 + 576 + 512, 4), ModelScanner.HeldStep(bf16, false, "4bit"));
        var fp8 = Model("qwen_image_2512_fp8_e4m3fn.safetensors", ("transformer_blocks.0.attn.to_k.weight", "F8_E4M3", [64, 32]), ("transformer_blocks.0.attn.to_k.bias", "BF16", [64]));
        Assert.Equal((2048 + 128, 8), ModelScanner.HeldStep(fp8, false, "16bit"));
        Assert.Equal((2048 + 128, 8), ModelScanner.HeldStep(fp8, false, "8bit"));
        Assert.Equal((1152 + 128, 4), ModelScanner.HeldStep(fp8, false, "4bit"));
        var gguf = new ModelFile(ModelKind.T2IModel, "qwen-image-2.1-custom-Q8_0.gguf", "Unet", bf16.FullPath, 7_600_000_000) { Runtime = QwenRuntime.Qwen21 };
        Assert.Equal((7_600_000_000, 8), ModelScanner.HeldStep(gguf, false, "16bit"));
        Assert.Equal((ModelScanner.Bf16Bytes21, 16), ModelScanner.HeldStep(gguf, true, "16bit"));
        Assert.Equal((7_600_000_000, 8), ModelScanner.HeldStep(gguf, true, "8bit")); // its own weights stay
        Assert.Equal((ModelScanner.Bf16Bytes21 / 2 * 144 / 256, 4), ModelScanner.HeldStep(gguf, true, "4bit"));
    }
}
