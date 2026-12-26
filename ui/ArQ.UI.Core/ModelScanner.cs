using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArQ.UI.Core;

public enum FolderLayout
{
    None,
    StabilityMatrix,
    ComfyUI,
}

public enum ModelKind
{
    T2IModel,
    EditModel,
    TextEncoder,
    Vae,
    Lora,
}

/// <summary>A model file. Name is relative to its folder with / (what the workflow's loader node takes).</summary>
public sealed record ModelFile(ModelKind Kind, string Name, string Folder, string FullPath, long Bytes)
{
    /// <summary>The sd-server this file is for (a LoRA whose size does not tell: see <see cref="AnyRuntime"/>).</summary>
    public QwenRuntime Runtime { get; init; }

    /// <summary>A LoRA whose header does not tell its model: offered for both.</summary>
    public bool AnyRuntime { get; init; }

    public bool Fits(QwenRuntime runtime) => AnyRuntime || Runtime == runtime;

    /// <summary>A checkpoint with the model, text encoder and VAE in one file (the Qwen-Rapid AIO, a merged 2.1).</summary>
    public bool IsCheckpoint => ModelScanner.IsCheckpointFolder(Folder);

    public override string ToString() => Name;
}

/// <summary>Something not found: what it is, a file name to look for, and the folder it goes in.</summary>
public sealed record MissingModel(ModelKind Kind, string ExampleFile, string Folder, QwenRuntime Runtime = QwenRuntime.Qwen25xx);

public sealed class ScanResult
{
    public string Chosen { get; init; } = "";
    public string Root { get; init; } = "";
    public FolderLayout Layout { get; init; }
    public List<ModelFile> T2IModels { get; } = [];
    public List<ModelFile> EditModels { get; } = [];
    public List<ModelFile> TextEncoders { get; } = [];
    public List<ModelFile> Vaes { get; } = [];
    public List<ModelFile> Loras { get; } = [];
    public List<MissingModel> Missing { get; } = [];

    public IEnumerable<ModelFile> All => T2IModels.Concat(EditModels).Concat(TextEncoders).Concat(Vaes).Concat(Loras);

    public ModelFile? Find(ModelKind kind, string? name) =>
        string.IsNullOrEmpty(name) ? null : All.FirstOrDefault(m => m.Kind == kind && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Finds the Qwen-Image family in a StabilityMatrix "Models" folder or a ComfyUI "models" folder. Only reads.</summary>
public static class ModelScanner
{
    // StabilityMatrix: Data/Models/{DiffusionModels, TextEncoders, VAE, Lora, StableDiffusion}
    public static readonly string[] SmDiffusion = ["DiffusionModels", "Unet"];
    public static readonly string[] SmText = ["TextEncoders", "CLIP"];
    public static readonly string[] SmVae = ["VAE"];
    public static readonly string[] SmLora = ["Lora", "LyCORIS"];
    public static readonly string[] SmCheckpoint = ["StableDiffusion"];

    // ComfyUI: models/{diffusion_models, text_encoders, vae, loras, checkpoints}
    public static readonly string[] ComfyDiffusion = ["diffusion_models", "unet"];
    public static readonly string[] ComfyText = ["text_encoders", "clip"];
    public static readonly string[] ComfyVae = ["vae"];
    public static readonly string[] ComfyLora = ["loras"];
    public static readonly string[] ComfyCheckpoint = ["checkpoints"];

    /// <summary>File names to download when something is missing (the names the Comfy-Org templates use).</summary>
    public static readonly Dictionary<ModelKind, string> ExampleFiles = new()
    {
        [ModelKind.T2IModel] = "qwen_image_2512_fp8_e4m3fn.safetensors",
        [ModelKind.EditModel] = "qwen_image_edit_2511_fp8mixed.safetensors",
        [ModelKind.TextEncoder] = "qwen_2.5_vl_7b_fp8_scaled.safetensors",
        [ModelKind.Vae] = "qwen_image_vae.safetensors",
    };

    /// <summary>The same for Qwen-Image 2.1 (only asked for when a 2.1 model is there without them).</summary>
    public static readonly Dictionary<ModelKind, string> ExampleFiles21 = new()
    {
        [ModelKind.TextEncoder] = "qwen3vl_8b_bf16.safetensors",
        [ModelKind.Vae] = "qwen_image_2.1_vae_bf16.safetensors",
    };

    const int MaxDepth = 3;

    public static bool IsCheckpointFolder(string folder) =>
        SmCheckpoint.Concat(ComfyCheckpoint).Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));

    static int Score(string dir, IEnumerable<string> names) =>
        names.Count(n => HasExactChild(dir, n));

    /// <summary>A child folder with exactly this name (case matters: on Windows "VAE" and "vae" are the same folder,
    /// so the layouts are told apart by the other names).</summary>
    static bool HasExactChild(string dir, string name)
    {
        try
        {
            return Directory.EnumerateDirectories(dir).Any(d => Path.GetFileName(d) == name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static readonly string[] SmMarks = ["DiffusionModels", "TextEncoders", "Lora", "StableDiffusion"];
    static readonly string[] ComfyMarks = ["diffusion_models", "text_encoders", "loras", "checkpoints"];

    /// <summary>The models folder under what was chosen, and its layout. Also looks in Models / models / Data/Models,
    /// so the StabilityMatrix data folder or the ComfyUI folder can be chosen.</summary>
    public static (string Root, FolderLayout Layout) ResolveRoot(string chosen)
    {
        if (string.IsNullOrWhiteSpace(chosen) || !Directory.Exists(chosen))
            return ("", FolderLayout.None);
        var candidates = new[]
        {
            Path.GetFullPath(chosen),
            Actual(chosen, "Models"),
            Actual(chosen, "models"),
            Actual(Actual(chosen, "Data") ?? "", "Models"),
            Actual(Actual(chosen, "ComfyUI") ?? "", "models"),
        };
        foreach (var dir in candidates)
        {
            if (dir == null || !Directory.Exists(dir))
                continue;
            var sm = Score(dir, SmMarks);
            var comfy = Score(dir, ComfyMarks);
            if (sm == 0 && comfy == 0)
                continue;
            return (Path.GetFullPath(dir), sm >= comfy ? FolderLayout.StabilityMatrix : FolderLayout.ComfyUI);
        }
        return ("", FolderLayout.None);
    }

    /// <summary>The child folder with this name as it is spelled on disk (prefers the exact spelling), or null.</summary>
    static string? Actual(string dir, string name)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;
        try
        {
            var children = Directory.EnumerateDirectories(dir).Select(Path.GetFileName).ToList();
            var found = children.FirstOrDefault(c => c == name) ?? children.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            return found == null ? null : Path.GetFullPath(Path.Combine(dir, found));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static string[] Folders(FolderLayout layout, ModelKind kind) => (layout, kind) switch
    {
        (FolderLayout.ComfyUI, ModelKind.T2IModel or ModelKind.EditModel) => ComfyDiffusion,
        (FolderLayout.ComfyUI, ModelKind.TextEncoder) => ComfyText,
        (FolderLayout.ComfyUI, ModelKind.Vae) => ComfyVae,
        (FolderLayout.ComfyUI, ModelKind.Lora) => ComfyLora,
        (_, ModelKind.T2IModel or ModelKind.EditModel) => SmDiffusion,
        (_, ModelKind.TextEncoder) => SmText,
        (_, ModelKind.Vae) => SmVae,
        _ => SmLora,
    };

    static string[] CheckpointFolders(FolderLayout layout) => layout == FolderLayout.ComfyUI ? ComfyCheckpoint : SmCheckpoint;

    /// <summary>The folder (relative to the models folder) where a missing kind goes.</summary>
    public static string FolderFor(FolderLayout layout, ModelKind kind) =>
        Folders(layout == FolderLayout.None ? FolderLayout.StabilityMatrix : layout, kind)[0];

    static bool IsSafetensors(string path) => path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase);

    /// <summary>GGUF: only a Qwen-Image 2.1 diffusion model (the 2.1 workflows load it with UnetLoaderGGUF).</summary>
    public static bool IsGguf(string path) => path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);

    public static bool IsT2IName(string file) => file.StartsWith("qwen_image_2512", StringComparison.OrdinalIgnoreCase);

    public static bool IsEditName(string file) => file.StartsWith("qwen_image_edit", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Qwen-Rapid AIO and other all-in-one Qwen edit checkpoints.</summary>
    public static bool IsAioName(string file) =>
        file.Contains("qwen", StringComparison.OrdinalIgnoreCase) && file.Contains("aio", StringComparison.OrdinalIgnoreCase);

    public static bool IsTextEncoderName(string file) => file.StartsWith("qwen_2.5_vl_7b", StringComparison.OrdinalIgnoreCase);

    /// <summary>qwen_image_vae (not the Qwen-Image 2.1 VAE).</summary>
    public static bool IsVaeName(string file) => file.StartsWith("qwen_image_vae", StringComparison.OrdinalIgnoreCase);

    /// <summary>Files under root/folder (a few levels deep), with names relative to that folder.</summary>
    static IEnumerable<(string Rel, string Full, long Bytes)> Files(string root, string folder, bool gguf = false)
    {
        var dir = Path.Combine(root, folder);
        if (!HasExactChild(root, folder) && !Directory.Exists(dir))
            yield break;
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((dir, 0));
        while (stack.Count > 0)
        {
            var (d, depth) = stack.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(d);
                dirs = depth < MaxDepth ? Directory.GetDirectories(d) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsSafetensors(f) && !(gguf && IsGguf(f)))
                    continue;
                long bytes;
                try
                {
                    bytes = new FileInfo(f).Length;
                }
                catch (IOException)
                {
                    continue;
                }
                yield return (Path.GetRelativePath(dir, f).Replace('\\', '/'), f, bytes);
            }
            foreach (var sub in dirs.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                stack.Push((sub, depth + 1));
        }
    }

    public static ScanResult Scan(string chosen)
    {
        var (root, layout) = ResolveRoot(chosen);
        var result = new ScanResult { Chosen = chosen, Root = root, Layout = layout };
        if (layout == FolderLayout.None)
        {
            foreach (var kind in new[] { ModelKind.T2IModel, ModelKind.EditModel, ModelKind.TextEncoder, ModelKind.Vae })
                result.Missing.Add(new MissingModel(kind, ExampleFiles[kind], FolderFor(FolderLayout.StabilityMatrix, kind)));
            return result;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(List<ModelFile> list, ModelKind kind, string folder, (string Rel, string Full, long Bytes) f,
            QwenRuntime runtime = QwenRuntime.Qwen25xx, bool any = false)
        {
            if (seen.Add(kind + "|" + f.Full))
                list.Add(new ModelFile(kind, f.Rel, folder, f.Full, f.Bytes) { Runtime = runtime, AnyRuntime = any });
        }
        // Qwen-Image 2.1 makes images from text and edits with the same model, so it is in both lists
        void Add21(string folder, (string Rel, string Full, long Bytes) f)
        {
            Add(result.T2IModels, ModelKind.T2IModel, folder, f, QwenRuntime.Qwen21);
            Add(result.EditModels, ModelKind.EditModel, folder, f, QwenRuntime.Qwen21);
        }
        foreach (var folder in Folders(layout, ModelKind.T2IModel))
            foreach (var f in Files(root, folder, gguf: true))
            {
                var file = Path.GetFileName(f.Rel);
                if (IsGguf(file) ? GgufIs21Model(f.Full) : !IsT2IName(file) && !IsEditName(file) && Is21Model(ReadHeader(f.Full)))
                    Add21(folder, f);
                else if (IsGguf(file))
                    continue;
                else if (IsT2IName(file))
                    Add(result.T2IModels, ModelKind.T2IModel, folder, f);
                else if (IsEditName(file))
                    Add(result.EditModels, ModelKind.EditModel, folder, f);
            }
        foreach (var folder in CheckpointFolders(layout))
            foreach (var f in Files(root, folder))
                if (Is21Checkpoint(ReadHeader(f.Full)))
                    Add21(folder, f);
                else if (IsAioName(Path.GetFileName(f.Rel)))
                    Add(result.EditModels, ModelKind.EditModel, folder, f);
        foreach (var folder in Folders(layout, ModelKind.TextEncoder))
            foreach (var f in Files(root, folder))
                if (IsTextEncoderName(Path.GetFileName(f.Rel)))
                    Add(result.TextEncoders, ModelKind.TextEncoder, folder, f);
                else if (Is21TextEncoder(ReadHeader(f.Full)))
                    Add(result.TextEncoders, ModelKind.TextEncoder, folder, f, QwenRuntime.Qwen21);
        foreach (var folder in Folders(layout, ModelKind.Vae))
            foreach (var f in Files(root, folder))
                if (IsVaeName(Path.GetFileName(f.Rel)))
                    Add(result.Vaes, ModelKind.Vae, folder, f);
                else if (Is21Vae(ReadHeader(f.Full)))
                    Add(result.Vaes, ModelKind.Vae, folder, f, QwenRuntime.Qwen21);
        foreach (var folder in Folders(layout, ModelKind.Lora))
            foreach (var f in Files(root, folder))
            {
                var (qwen, runtime) = LoraTarget(ReadHeader(f.Full));
                if (qwen)
                    Add(result.Loras, ModelKind.Lora, folder, f, runtime ?? QwenRuntime.Qwen25xx, any: runtime == null);
            }

        // the 25xx models first, as before Qwen-Image 2.1 came
        result.T2IModels.Sort((a, b) =>
        {
            var c = a.Runtime.CompareTo(b.Runtime);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        // the AIO first: it is the edit model ArQ has used by default
        result.EditModels.Sort((a, b) =>
        {
            var c = a.Runtime.CompareTo(b.Runtime);
            if (c == 0)
                c = (b.IsCheckpoint ? 1 : 0) - (a.IsCheckpoint ? 1 : 0);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        if (result.T2IModels.Count == 0)
            result.Missing.Add(new MissingModel(ModelKind.T2IModel, ExampleFiles[ModelKind.T2IModel], FolderFor(layout, ModelKind.T2IModel)));
        if (result.EditModels.Count == 0)
            result.Missing.Add(new MissingModel(ModelKind.EditModel, ExampleFiles[ModelKind.EditModel], FolderFor(layout, ModelKind.EditModel)));
        var needSeparate = result.T2IModels.Concat(result.EditModels).Any(m => m.Runtime == QwenRuntime.Qwen25xx && !m.IsCheckpoint) ||
                           result.EditModels.Count == 0;
        bool Has(List<ModelFile> list, QwenRuntime runtime) => list.Any(m => m.Runtime == runtime);
        if (needSeparate && !Has(result.TextEncoders, QwenRuntime.Qwen25xx))
            result.Missing.Add(new MissingModel(ModelKind.TextEncoder, ExampleFiles[ModelKind.TextEncoder], FolderFor(layout, ModelKind.TextEncoder)));
        if (needSeparate && !Has(result.Vaes, QwenRuntime.Qwen25xx))
            result.Missing.Add(new MissingModel(ModelKind.Vae, ExampleFiles[ModelKind.Vae], FolderFor(layout, ModelKind.Vae)));
        if (result.EditModels.Any(m => m.Runtime == QwenRuntime.Qwen21 && !m.IsCheckpoint))
            foreach (var (kind, list) in new[] { (ModelKind.TextEncoder, result.TextEncoders), (ModelKind.Vae, result.Vaes) })
                if (!Has(list, QwenRuntime.Qwen21))
                    result.Missing.Add(new MissingModel(kind, ExampleFiles21[kind], FolderFor(layout, kind), QwenRuntime.Qwen21));
        return result;
    }

    /// <summary>The same test as sd-server (arq_workflow.hpp lora_targets_qwen): a LoRA with keys of the Qwen-Image
    /// transformer blocks. Other LoRAs would change nothing, so they are not listed.</summary>
    public static bool LoraTargetsQwen(string path) => LoraTarget(ReadHeader(path)).Qwen;

    /// <summary>Whether a LoRA is for the Qwen-Image family, and which: the attention of Qwen-Image 2.1 is 4096 wide, that of
    /// the 25xx models 3072. Null when no size tells (then it is offered for both).</summary>
    public static (bool Qwen, QwenRuntime? Runtime) LoraTarget(Dictionary<string, long[]>? header)
    {
        if (header == null)
            return (false, null);
        var blocks = header.Where(p => p.Key.Contains("transformer_blocks.", StringComparison.Ordinal)).ToList();
        if (blocks.Count == 0)
            return (false, null);
        if (blocks.Any(p => p.Value.Contains(3072)))
            return (true, QwenRuntime.Qwen25xx);
        return (true, blocks.Any(p => p.Value.Contains(4096)) ? QwenRuntime.Qwen21 : null);
    }

    // ---- Qwen-Image 2.1, told from the header (the same tests as its sd-server's arq_workflow.hpp), so models made
    // from it are found under any name

    static readonly string[] DitPrefixes = ["", "model.diffusion_model.", "diffusion_model."];

    static bool HasShape(Dictionary<string, long[]> h, string key, params long[] shape) =>
        h.TryGetValue(key, out var s) && s.SequenceEqual(shape);

    public static bool Is21Model(Dictionary<string, long[]>? h) =>
        h != null && DitPrefixes.Any(p => h.ContainsKey(p + "txt_in.text_norm.weight") && HasShape(h, p + "img_in.weight", 4096, 64) &&
                                          h.ContainsKey(p + "transformer_blocks.0.attn.to_q.weight"));

    /// <summary>Qwen3-VL 8B with its vision part: 36 layers of 4096.</summary>
    public static bool Is21TextEncoder(Dictionary<string, long[]>? h)
    {
        const string layer = "layers.35.self_attn.q_proj.weight";
        if (h == null || !h.Keys.Any(k => k.Contains("visual.deepstack_merger_list.", StringComparison.Ordinal)))
            return false;
        return h.Keys.Where(k => k.EndsWith(layer, StringComparison.Ordinal)).Any(k =>
        {
            var root = k[..^layer.Length];
            return HasShape(h, k, 4096, 4096) && h.ContainsKey(root + "layers.35.self_attn.q_norm.weight") &&
                   !h.ContainsKey(root + "layers.36.self_attn.q_proj.weight");
        });
    }

    public static bool Is21Vae(Dictionary<string, long[]>? h) =>
        h != null && new[] { "", "vae.", "first_stage_model." }.Any(p =>
            HasShape(h, p + "conv1.weight", 128, 128, 1, 1, 1) && h.TryGetValue(p + "decoder.head.2.weight", out var s) && s.Length > 0 && s[0] == 4);

    /// <summary>A merged checkpoint: the 2.1 model, its text encoder and its VAE in one file.</summary>
    public static bool Is21Checkpoint(Dictionary<string, long[]>? h) => Is21Model(h) && Is21TextEncoder(h) && Is21Vae(h);

    /// <summary>A GGUF of the 2.1 model: the names of its tensors are near the start of the file.</summary>
    public static bool GgufIs21Model(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var buf = new byte[Math.Min(f.Length, 4 * 1024 * 1024)];
            f.ReadExactly(buf);
            var head = buf.AsSpan();
            return head.StartsWith("GGUF"u8) && head.IndexOf("txt_in.text_norm.weight"u8) > 0 &&
                   head.IndexOf("transformer_blocks.0.attn.to_q.weight"u8) > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>The tensor names in a safetensors header, or null when it is not one. Reads only the header.</summary>
    public static List<string>? SafetensorsKeys(string path) => ReadHeader(path)?.Keys.ToList();

    /// <summary>The tensors of a safetensors header with their shapes, or null when it is not one.</summary>
    public static Dictionary<string, long[]>? ReadHeader(string path)
    {
        using var doc = OpenHeader(path);
        if (doc == null)
            return null;
        var tensors = new Dictionary<string, long[]>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
            tensors[p.Name] = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("shape", out var shape) &&
                              shape.ValueKind == JsonValueKind.Array
                ? shape.EnumerateArray().Select(d => d.TryGetInt64(out var n) ? n : 0).ToArray()
                : [];
        return tensors;
    }

    static JsonDocument? OpenHeader(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var lenBytes = new byte[8];
            if (f.Read(lenBytes, 0, 8) != 8)
                return null;
            var len = BitConverter.ToUInt64(lenBytes, 0);
            if (len == 0 || len > 100_000_000 || (long)len > f.Length - 8)
                return null;
            var buf = new byte[len];
            f.ReadExactly(buf);
            var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buf));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return doc;
            doc.Dispose();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or EndOfStreamException)
        {
            return null;
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Bytes), long> stepBytes = new();

    /// <summary>The bytes of a diffusion model or checkpoint that every sampling step reads. sd-server for 25xx keeps the
    /// output of the modulation layers (a third of the model), and a checkpoint's text encoder and VAE are done or not
    /// yet needed while it samples. The whole file when the header does not tell (GGUF) or for 2.1.</summary>
    public static long StepBytes(ModelFile model) =>
        model.Runtime == QwenRuntime.Qwen21
            ? model.Bytes
            : stepBytes.GetOrAdd((model.FullPath, model.Bytes), _ => StepBytes(model.FullPath) ?? model.Bytes);

    /// <summary>The 2.1 diffusion model in BF16 (every 2.1 model has the same tensors).</summary>
    public const long Bf16Bytes21 = 14_230_000_000;

    /// <summary>The bytes the weights of a model take in main memory: the file, except that fast mode reads a 2.1 GGUF
    /// as BF16.</summary>
    public static long LoadedBytes(ModelFile model, bool fast) =>
        fast && model.Runtime == QwenRuntime.Qwen21 && IsGguf(model.Name) ? Math.Max(model.Bytes, Bf16Bytes21) : model.Bytes;

    public static long StepBytes(ModelFile model, bool fast) =>
        model.Runtime == QwenRuntime.Qwen21 ? LoadedBytes(model, fast) : StepBytes(model);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Bytes, int Bits), long> packedBytes = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Bytes), int> fileBits = new();

    /// <summary>What every step reads when the weights are held in a precision (not "auto"), and the bits they are then
    /// held in: those of the file when it is that small already (the same rules as sd-server, arq_weights.hpp).</summary>
    public static (long Bytes, int Bits) HeldStep(ModelFile model, bool fast, string precision)
    {
        var asFile = StepBytes(model, fast: false);
        if (precision == Precisions.Default)
            return (StepBytes(model, fast), LoadedBytes(model, fast) > model.Bytes ? 16 : FileBits(model));
        var bits = Precisions.Bits(precision);
        var small = PackedStepBytes(model, bits);
        return Precisions.Worth(small, asFile) ? (small, bits) : (asFile, FileBits(model));
    }

    static long PackedStepBytes(ModelFile model, int bits) =>
        IsGguf(model.Name)
            ? FileBits(model) > bits ? Precisions.PackedBytes(Bf16Bytes21 / 2, bits) : model.Bytes
            : packedBytes.GetOrAdd((model.FullPath, model.Bytes, bits), _ => StepBytes(model.FullPath, bits) ?? StepBytes(model));

    /// <summary>The bits most of the weights have in the file. A GGUF (2.1 only): from its size.</summary>
    public static int FileBits(ModelFile model) =>
        IsGguf(model.Name)
            ? Math.Clamp((int)(model.Bytes * 16.0 / Bf16Bytes21), 1, 16)
            : fileBits.GetOrAdd((model.FullPath, model.Bytes), _ => FileBits(model.FullPath));

    static int FileBits(string path)
    {
        using var doc = OpenHeader(path);
        return doc == null ? 16 : StepTensors(doc).GroupBy(t => Size(t.Tensor)).Where(g => g.Key > 0)
            .OrderByDescending(g => g.Sum(t => t.Bytes)).Select(g => g.Key * 8).FirstOrDefault(16);
    }

    /// <summary>The bytes of a value of a safetensors tensor; 0 for a type weights do not come in.</summary>
    static int Size(JsonElement tensor) => tensor.TryGetProperty("dtype", out var t)
        ? t.GetString() switch { "F32" => 4, "BF16" or "F16" => 2, "F8_E4M3" or "F8_E5M2" or "I8" or "U8" => 1, _ => 0 }
        : 0;

    static long? StepBytes(string path, int bits = 16)
    {
        using var doc = OpenHeader(path);
        if (doc == null)
            return null;
        var sum = StepTensors(doc).Sum(t => PackedBytes(t.Name, t.Tensor, t.Bytes, bits));
        return sum > 0 ? sum : null;
    }

    /// <summary>The tensors of the diffusion model that every step reads.</summary>
    static List<(string Name, JsonElement Tensor, long Bytes)> StepTensors(JsonDocument doc)
    {
        const string prefix = "model.diffusion_model.";
        var tensors = doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).ToList();
        if (tensors.Any(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)))
            tensors.RemoveAll(p => !p.Name.StartsWith(prefix, StringComparison.Ordinal));
        var found = new List<(string, JsonElement, long)>();
        foreach (var p in tensors.Where(p => !p.Name.Contains("_mod.1.", StringComparison.Ordinal)))
            if (p.Value.TryGetProperty("data_offsets", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() == 2 &&
                at[0].TryGetInt64(out var from) && at[1].TryGetInt64(out var to) && to > from)
                found.Add((p.Name, p.Value, to - from));
        return found;
    }

    /// <summary>A matrix in a smaller precision; vectors, integers and what would hardly get smaller stay, and below 8
    /// bits the layers around the blocks.</summary>
    static long PackedBytes(string name, JsonElement tensor, long bytes, int bits)
    {
        var size = tensor.TryGetProperty("dtype", out var t) && t.GetString() is "I8" or "U8" ? 0 : Size(tensor);
        var matrix = tensor.TryGetProperty("shape", out var shape) && shape.ValueKind == JsonValueKind.Array && shape.GetArrayLength() == 2;
        if (bits >= 16 || size == 0 || !matrix || (bits < 8 && !name.Contains("transformer_blocks.", StringComparison.Ordinal)))
            return bytes;
        var small = Precisions.PackedBytes(bytes / size, bits);
        return Precisions.Worth(small, bytes) ? small : bytes;
    }

    /// <summary>The Qwen-Image-Edit-2511 model (it wants index_timestep_zero and shift 3.1).</summary>
    public static bool Is2511(string name) => name.Contains("2511", StringComparison.Ordinal);

    /// <summary>The version in the name of a Qwen-Rapid-AIO file (11 for v11.4). Null: another file, or no version in it.</summary>
    public static int? RapidAioVersion(string name)
    {
        var m = RapidAioName.Match(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);
        return m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    static readonly Regex RapidAioName = new(@"rapid[-_ ]?aio.*?[-_ ]v([0-9]{1,4})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A Qwen-Rapid-AIO after v11: it runs with the settings its author gives for the current versions
    /// (WorkflowBuilder). Up to v11, and without a version in the name, the AIO keeps the settings it had.</summary>
    public static bool IsNewRapidAio(string name) => RapidAioVersion(name) > 11;
}
