using System.Text;
using System.Text.Json;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

static class Repo
{
    /// <summary>The repository root (the folder with ui/ and tests/).</summary>
    public static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "ui", "ArQ.UI.Core")))
                d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("repository root not found");
        }
    }

    public static string Golden(string name) => Path.Combine(Root, "tests", "arqui", name);
}

/// <summary>Fake model folders with header-only safetensors files (like tools/workflow_dgl.py).</summary>
static class FakeModels
{
    public static void Safetensors(string path, params string[] keys)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var header = keys.ToDictionary(k => k, _ => new { dtype = "BF16", shape = new[] { 4, 4 }, data_offsets = new[] { 0, 0 } });
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header));
        using var f = File.Create(path);
        f.Write(BitConverter.GetBytes((ulong)json.Length));
        f.Write(json);
    }

    /// <summary>The same with real shapes (the 2.1 files are told from them).</summary>
    public static void Shaped(string path, params (string Key, long[] Shape)[] tensors)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var header = tensors.ToDictionary(t => t.Key, t => (object)new { dtype = "BF16", shape = t.Shape, data_offsets = new[] { 0, 0 } });
        header["__metadata__"] = new { format = "pt" };
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header));
        using var f = File.Create(path);
        f.Write(BitConverter.GetBytes((ulong)json.Length));
        f.Write(json);
    }

    static (string, long[])[] Dit21(string prefix = "") =>
    [
        (prefix + "img_in.weight", [4096, 64]), (prefix + "txt_in.text_norm.weight", [4096]),
        (prefix + "transformer_blocks.0.attn.to_q.weight", [4096, 4096]),
    ];

    static (string, long[])[] Text21(string prefix = "", long width = 4096) =>
    [
        (prefix + "model.layers.35.self_attn.q_proj.weight", [4096, width]), (prefix + "model.layers.35.self_attn.q_norm.weight", [128]),
        (prefix + "model.visual.deepstack_merger_list.0.norm.weight", [4608]),
    ];

    static (string, long[])[] Vae21(string prefix = "") =>
        [(prefix + "conv1.weight", [128, 128, 1, 1, 1]), (prefix + "decoder.head.2.weight", [4, 144, 1, 3, 3])];

    /// <summary>Adds the Qwen-Image 2.1 family (and look-alikes) to <see cref="StabilityMatrix"/>.</summary>
    public static string WithQwen21(string tmp, bool complete = true)
    {
        var data = StabilityMatrix(tmp);
        var models = Path.Combine(data, "Models");
        var dm = Path.Combine(models, "DiffusionModels");
        Shaped(Path.Combine(dm, "qwen_image_2.1_bf16.safetensors"), Dit21());
        Shaped(Path.Combine(dm, "qwen_image_2.1_turbo_bf16.safetensors"), Dit21());
        // made from 2.1, under a name that does not say so
        Shaped(Path.Combine(dm, "my-finetune.safetensors"), Dit21("model.diffusion_model."));
        File.WriteAllBytes(Path.Combine(dm, "qwen-image-2.1-finetune-Q8_0.gguf"),
            Encoding.ASCII.GetBytes("GGUF....txt_in.text_norm.weight....transformer_blocks.0.attn.to_q.weight...."));
        File.WriteAllBytes(Path.Combine(dm, "qwen-image-2512-Q8_0.gguf"), Encoding.ASCII.GetBytes("GGUF....transformer_blocks.0.attn.to_q.weight...."));
        Shaped(Path.Combine(models, "StableDiffusion", "merged21.safetensors"),
            [.. Dit21("model.diffusion_model."), .. Text21("text_encoders.qwen3vl_8b.transformer."), .. Vae21("vae.")]);
        if (complete)
        {
            Shaped(Path.Combine(models, "TextEncoders", "qwen3vl_8b_bf16.safetensors"), Text21());
            Shaped(Path.Combine(models, "VAE", "qwen_image_2.1_vae_bf16.safetensors"), Vae21());
        }
        // Qwen3-VL 4B has 36 layers too, of 2560
        Shaped(Path.Combine(models, "TextEncoders", "qwen3vl_4b.safetensors"), Text21(width: 2560));
        Shaped(Path.Combine(models, "Lora", "style21.safetensors"), ("transformer_blocks.0.attn.to_q.lora_A.default.weight", [16, 4096]));
        Shaped(Path.Combine(models, "Lora", "style25.safetensors"), ("transformer_blocks.0.attn.to_q.lora_A.weight", [16, 3072]));
        return data;
    }

    static (string, long[])[] Wan(long dim, long channels, string prefix = "") =>
        [(prefix + "patch_embedding.weight", [dim, channels, 1, 2, 2]), (prefix + "blocks.0.self_attn.q.weight", [dim, dim])];

    /// <summary>Adds the files of the official Wan 2.2 workflows (and look-alikes) to a models folder of StabilityMatrix.</summary>
    public static string WithWan(string data, bool textPair = true)
    {
        var models = Path.Combine(data, "Models");
        void File(string folder, string name, params (string, long[])[] tensors) => Shaped(Path.Combine(models, folder, name + ".safetensors"), tensors);
        (string, long[])[] lora = [("diffusion_model.blocks.0.self_attn.q.lora_down.weight", [64, 5120])];
        File("DiffusionModels", "wan2.2_ti2v_5B_fp16", Wan(3072, 48));
        foreach (var noise in new[] { "high", "low" })
        {
            if (textPair)
            {
                File("DiffusionModels", $"wan2.2_t2v_{noise}_noise_14B_fp8_scaled", Wan(5120, 16));
                File("Lora", $"wan2.2_t2v_lightx2v_4steps_lora_v1.1_{noise}_noise", lora);
            }
            File("DiffusionModels", $"wan2.2_i2v_{noise}_noise_14B_fp8_scaled", Wan(5120, 36));
            File("Lora", $"wan2.2_i2v_lightx2v_4steps_lora_v1_{noise}_noise", lora);
        }
        // Wan 2.1 has one model, and an image encoder for images
        File("DiffusionModels", "wan2.1_t2v_14B_fp8_scaled", Wan(5120, 16));
        File("DiffusionModels", "wan2.1_i2v_480p_14B_high_fp8_scaled", [.. Wan(5120, 36), ("img_emb.proj.0.weight", [1280])]);
        File("Lora", "wan2.2_style_high_noise", lora);
        File("TextEncoders", "umt5_xxl_fp8_e4m3fn_scaled", ("shared.weight", [256384, 4096]));
        File("VAE", "wan_2.1_vae", ("conv1.weight", [32, 32, 1, 1, 1]), ("decoder.head.2.weight", [3, 96, 3, 3, 3]));
        File("VAE", "wan2.2_vae", ("conv1.weight", [96, 96, 1, 1, 1]), ("decoder.head.2.weight", [12, 256, 3, 3, 3]));
        return data;
    }

    public static void Bytes(string path, long size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        f.SetLength(size);
    }

    public const string QwenLoraKey = "diffusion_model.transformer_blocks.0.attn.add_k_proj.lora_A.weight";
    public const string ZitLoraKey = "diffusion_model.layers.0.attention.qkv.lora_A.weight";

    /// <summary>A StabilityMatrix Data folder: Data/Models/{DiffusionModels, TextEncoders, VAE, Lora, StableDiffusion}.</summary>
    public static string StabilityMatrix(string tmp, bool complete = true)
    {
        var models = Path.Combine(tmp, "Data", "Models");
        var dm = Path.Combine(models, "DiffusionModels");
        if (complete)
            Safetensors(Path.Combine(dm, "qwen_image_2512_fp8_e4m3fn.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(dm, "qwen_image_edit_2511_bf16.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(dm, "qwen_image_fp8_e4m3fn.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(dm, "qwen_image_2.1_bf16.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(dm, "z_image_turbo_bf16.safetensors"), "cap_embedder.0.weight");
        Safetensors(Path.Combine(dm, "flux-2-klein-9b-fp8.safetensors"), "x");
        Bytes(Path.Combine(dm, "qwen-image-2.1-finetune-Q8_0.gguf"), 10);
        Safetensors(Path.Combine(models, "TextEncoders", "qwen_2.5_vl_7b_fp8_scaled.safetensors"), "model.embed_tokens.weight");
        Safetensors(Path.Combine(models, "TextEncoders", "qwen_3_4b.safetensors"), "model.embed_tokens.weight");
        if (complete)
            Safetensors(Path.Combine(models, "VAE", "qwen_image_vae.safetensors"), "conv1.weight");
        Safetensors(Path.Combine(models, "VAE", "qwen_image_2.1_vae_bf16.safetensors"), "conv1.weight");
        Safetensors(Path.Combine(models, "VAE", "ae.safetensors"), "decoder.conv_in.weight");
        Safetensors(Path.Combine(models, "Lora", "qwen_style_lora.safetensors"), QwenLoraKey);
        Safetensors(Path.Combine(models, "Lora", "Qwen-Image-2512-Lightning-4steps-V1.0-fp32.safetensors"), "transformer_blocks.0.attn.add_k_proj.lora_down.weight");
        Safetensors(Path.Combine(models, "Lora", "styles", "qwen-edit-detail.safetensors"), QwenLoraKey);
        Safetensors(Path.Combine(models, "Lora", "z_image_style_lora.safetensors"), ZitLoraKey);
        Safetensors(Path.Combine(models, "Lora", "sdxl_style_lora.safetensors"), "lora_unet_down_blocks_0.weight");
        Safetensors(Path.Combine(models, "StableDiffusion", "Qwen-Rapid-AIO-example.safetensors"), "model.diffusion_model.img_in.weight");
        Safetensors(Path.Combine(models, "StableDiffusion", "sd15_checkpoint.safetensors"), "model.diffusion_model.input_blocks.0.0.weight");
        Safetensors(Path.Combine(models, "StableDiffusion", "sd_xl_base_1.0_0.9vae.safetensors"), "x");
        Directory.CreateDirectory(Path.Combine(models, "ControlNet"));
        return Path.Combine(tmp, "Data");
    }

    /// <summary>A ComfyUI folder: ComfyUI/models/{diffusion_models, text_encoders, vae, loras, checkpoints}.</summary>
    public static string ComfyUI(string tmp)
    {
        var models = Path.Combine(tmp, "ComfyUI", "models");
        Safetensors(Path.Combine(models, "diffusion_models", "qwen_image_2512_bf16.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(models, "diffusion_models", "qwen_image_edit_2509_fp8_e4m3fn.safetensors"), "img_in.weight");
        Safetensors(Path.Combine(models, "diffusion_models", "wan2.1_vace_1.3B_fp16.safetensors"), "x");
        Safetensors(Path.Combine(models, "text_encoders", "qwen_2.5_vl_7b_fp8_scaled.safetensors"), "model.embed_tokens.weight");
        Safetensors(Path.Combine(models, "text_encoders", "umt5_xxl_fp8_e4m3fn_scaled.safetensors"), "x");
        Safetensors(Path.Combine(models, "vae", "qwen_image_vae.safetensors"), "conv1.weight");
        Safetensors(Path.Combine(models, "vae", "wan_2.1_vae.safetensors"), "conv1.weight");
        Safetensors(Path.Combine(models, "loras", "Qwen-Image-Edit-2509-Lightning-4steps-V1.0-bf16.safetensors"), "transformer_blocks.0.attn.add_k_proj.lora_down.weight");
        Safetensors(Path.Combine(models, "loras", "wan_style_lora.safetensors"), "diffusion_model.blocks.0.self_attn.q.lora_A.weight");
        Safetensors(Path.Combine(models, "checkpoints", "sd_xl_base_1.0.safetensors"), "x");
        Directory.CreateDirectory(Path.Combine(models, "upscale_models"));
        return Path.Combine(tmp, "ComfyUI");
    }
}

sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "arqui-test-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Tiny JPEG headers with and without an EXIF orientation (like a phone photo), and the stand-in for turning.</summary>
static class Photos
{
    /// <summary>SOI, an APP1 EXIF segment with IFD0 holding only the orientation (when given), SOF0, EOI.</summary>
    public static byte[] Jpeg(int width, int height, int? orientation, bool bigEndian = false)
    {
        var b = new List<byte> { 0xFF, 0xD8 };
        if (orientation != null)
        {
            var tiff = new List<byte>();
            void U16(int v)
            {
                if (bigEndian)
                    tiff.AddRange([(byte)(v >> 8), (byte)v]);
                else
                    tiff.AddRange([(byte)v, (byte)(v >> 8)]);
            }
            void U32(int v)
            {
                if (bigEndian)
                    tiff.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
                else
                    tiff.AddRange([(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)]);
            }
            tiff.AddRange(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
            U16(42);
            U32(8);
            // IFD0: one entry, then no next IFD
            U16(1);
            U16(0x0112);
            U16(3);
            U32(1);
            U16(orientation.Value);
            U16(0);
            U32(0);
            var len = 2 + 6 + tiff.Count;
            b.AddRange([0xFF, 0xE1, (byte)(len >> 8), (byte)len]);
            b.AddRange("Exif\0\0"u8.ToArray());
            b.AddRange(tiff);
        }
        b.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF, 0xD9]);
        return b.ToArray();
    }

    /// <summary>A PNG header of the size the picture has after the turn (what GDI+ would give, for ImageInfo).</summary>
    public static byte[] TurnedPng(byte[] image, int orientation)
    {
        var size = ImageInfo.Size(image)!;
        var (w, h) = ExifOrientation.SwapsSides(orientation) ? (size.Height, size.Width) : (size.Width, size.Height);
        var png = new byte[33];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(png, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), (uint)w);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), (uint)h);
        return png;
    }
}
