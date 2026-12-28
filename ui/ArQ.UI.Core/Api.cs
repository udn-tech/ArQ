using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

/// <summary>What the window has chosen, for requests that leave things out (the API uses the same models).</summary>
public sealed record ApiContext(
    ScanResult Scan,
    string EditModel,
    string T2IModel,
    string TextEncoder,
    string Vae,
    int EditSteps,
    int T2ISteps,
    long MaxPixels,
    string TextEncoder21 = "",
    string Vae21 = "",
    bool Fast = false,
    string Precision = Precisions.Default,
    VideoSettings? Video = null)
{
    public string TextEncoderFor(QwenRuntime r) => r == QwenRuntime.Qwen21 ? TextEncoder21 : TextEncoder;

    public string VaeFor(QwenRuntime r) => r == QwenRuntime.Qwen21 ? Vae21 : Vae;

    /// <summary>The steps when a request leaves them out: the window's, or the default of the model's kind when the model is
    /// of another kind than the one chosen in the window (Qwen-Image 2.1 and its Turbo have their own).</summary>
    public int StepsFor(Mode mode, ModelFile model)
    {
        var chosen = Scan.Find(mode == Mode.Edit ? ModelKind.EditModel : ModelKind.T2IModel, mode == Mode.Edit ? EditModel : T2IModel);
        var profile = Runtimes.Profile(model);
        return chosen == null || Runtimes.Profile(chosen) == profile ? (mode == Mode.Edit ? EditSteps : T2ISteps) : Runtimes.DefaultSteps(mode, profile);
    }
}

/// <summary>The window side of the API and MCP: the same models and the same queue as the generate button.</summary>
public interface IArqBackend
{
    ApiContext Context();

    Task<List<GeneratedImage>> GenerateAsync(GenerationRequest request, CancellationToken ct);

    /// <summary>A small JPEG of the image for MCP results (the full PNG stays in the output folder).</summary>
    (byte[] Bytes, string MimeType) Preview(byte[] png);

    /// <summary>The picture turned upright for an EXIF orientation 2 to 8 (ExifOrientation.Turn), as a PNG.</summary>
    byte[] Turn(byte[] image, int orientation);
}

public sealed class ApiException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Turns the JSON of the API (and the MCP tools) into a GenerationRequest with the window's rules.</summary>
public static class ApiRequests
{
    public const int MaxCount = 8;
    public const int MaxSteps = 200;

    static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static bool? Bool(JsonObject o, string k)
    {
        var n = o[k];
        if (n == null)
            return null;
        return n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : throw new ApiException($"{k} must be true or false");
    }

    static long? Long(JsonObject o, string k)
    {
        var n = o[k];
        if (n == null)
            return null;
        if (n is JsonValue v)
        {
            if (v.TryGetValue<long>(out var l))
                return l;
            if (v.TryGetValue<double>(out var d) && d == Math.Floor(d))
                return (long)d;
            if (v.TryGetValue<string>(out var s))
            {
                if (string.IsNullOrWhiteSpace(s))
                    return null;
                if (long.TryParse(s, out var p))
                    return p;
            }
        }
        throw new ApiException($"{k} must be an integer");
    }

    public static Mode ParseMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "t2i" or "text2image" or "text_to_image" or "txt2img" => Mode.T2I,
        "edit" or "i2i" or "img2img" => Mode.Edit,
        "video" or "t2v" or "i2v" => Mode.Video,
        null or "" => throw new ApiException("mode is needed (t2i, edit or video)"),
        _ => throw new ApiException($"unknown mode {mode} (t2i, edit or video)"),
    };

    /// <summary>turn makes a photo with an EXIF orientation upright before it is sent (IArqBackend.Turn); null sends
    /// the bytes as they are.</summary>
    public static GenerationRequest Parse(JsonObject o, Mode mode, ApiContext c, Func<byte[], int, byte[]>? turn = null)
    {
        if (mode == Mode.Video)
            return ParseVideo(o, c, turn);
        var known = new HashSet<string> { "mode", "prompt", "negative_prompt", "loras", "steps", "count", "seed", "size", "aspect", "image", "long_side", "model", "fast", "precision", "auto_8bit" };
        foreach (var k in o.Select(p => p.Key))
            if (!known.Contains(k))
                throw new ApiException($"unknown field {k} (known: {string.Join(", ", known)})");
        var prompt = Str(o, "prompt");
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ApiException("prompt is needed");
        // left out or empty: none (what is written in the window is not used, as with the prompt)
        if (o["negative_prompt"] != null && Str(o, "negative_prompt") == null)
            throw new ApiException("negative_prompt must be a string");

        // model: the window's choice, or one by name from the list
        var modelName = Str(o, "model");
        var kind = mode == Mode.Edit ? ModelKind.EditModel : ModelKind.T2IModel;
        ModelFile? model = c.Scan.Find(kind, string.IsNullOrEmpty(modelName) ? (mode == Mode.Edit ? c.EditModel : c.T2IModel) : modelName);
        if (model == null)
            throw new ApiException(string.IsNullOrEmpty(modelName)
                ? $"no {(mode == Mode.Edit ? "edit" : "text-to-image")} model is chosen in ArQ UI"
                : $"unknown model {modelName} (see list_models)");
        var runtime = model.Runtime;
        if (!model.IsCheckpoint && (c.Scan.Find(ModelKind.TextEncoder, c.TextEncoderFor(runtime)) == null || c.Scan.Find(ModelKind.Vae, c.VaeFor(runtime)) == null))
            throw new ApiException("the text encoder or the VAE is not found in the model folder");

        var loras = new List<LoraChoice>();
        if (o["loras"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                string? name;
                double weight = 1.0;
                if (item is JsonValue v && v.TryGetValue<string>(out var s))
                    name = s;
                else if (item is JsonObject lo)
                {
                    name = Str(lo, "name");
                    if (lo["weight"] is JsonValue wv && wv.TryGetValue<double>(out var w))
                        weight = w;
                }
                else
                    throw new ApiException("loras must be names or {name, weight}");
                var lora = c.Scan.Find(ModelKind.Lora, name) ?? throw new ApiException($"unknown LoRA {name} (see list_models)");
                if (!lora.Fits(runtime))
                    throw new ApiException($"the LoRA {lora.Name} is for Qwen-Image {Runtimes.Key(lora.Runtime)}, not for {model.Name}");
                if (weight is < -4 or > 4)
                    throw new ApiException("a LoRA weight must be between -4 and 4");
                loras.Add(new LoraChoice(lora.Name, weight));
            }
        }
        else if (o["loras"] != null)
            throw new ApiException("loras must be a list");

        var steps = (int)(Long(o, "steps") ?? c.StepsFor(mode, model));
        if (steps is < 1 or > MaxSteps)
            throw new ApiException($"steps must be 1 to {MaxSteps}");
        var count = (int)(Long(o, "count") ?? 1);
        if (count is < 1 or > MaxCount)
            throw new ApiException($"count must be 1 to {MaxCount}");
        var seed = Long(o, "seed");
        if (seed is < 0)
            throw new ApiException("seed must be 0 or more");

        ImageSize size;
        byte[]? source = null;
        if (mode == Mode.T2I)
        {
            if (o["image"] != null || o["long_side"] != null)
                throw new ApiException("image and long_side are for edit");
            var sizeText = Str(o, "size");
            var aspect = Str(o, "aspect");
            if (!string.IsNullOrEmpty(sizeText))
            {
                if (!ImageSize.TryParse(sizeText, out size) || !Sizes.IsOffered(size, runtime))
                    throw new ApiException($"size must be one of {string.Join(", ", Sizes.T2ISizes(runtime).SelectMany(a => a.Sizes).Select(s => $"{s.Width}x{s.Height}"))}");
            }
            else
            {
                if (!string.IsNullOrEmpty(aspect) && Sizes.T2I.All(a => a.Aspect != aspect))
                    throw new ApiException($"aspect must be one of {string.Join(", ", Sizes.T2I.Select(a => a.Aspect))}");
                size = Sizes.RecommendedT2I(string.IsNullOrEmpty(aspect) ? "1:1" : aspect, c.MaxPixels, runtime);
            }
        }
        else
        {
            if (o["size"] != null || o["aspect"] != null)
                throw new ApiException("size and aspect are for t2i; edit takes long_side");
            var b64 = Str(o, "image");
            if (string.IsNullOrEmpty(b64))
                throw new ApiException("image (base64) is needed for edit");
            ImageSize dims;
            (source, dims) = ReadImage(b64, turn);
            var longSide = (int)(Long(o, "long_side") ?? Sizes.RecommendedLongSide(c.MaxPixels));
            if (!Sizes.LongSides.Contains(longSide))
                throw new ApiException($"long_side must be one of {string.Join(", ", Sizes.LongSides)}");
            size = Sizes.FromLongSide(dims.Width, dims.Height, longSide, runtime);
        }

        return new GenerationRequest
        {
            Mode = mode,
            Prompt = prompt,
            NegativePrompt = Str(o, "negative_prompt")?.Trim() ?? "",
            Loras = loras,
            Steps = steps,
            Count = count,
            Seed = seed,
            Width = size.Width,
            Height = size.Height,
            SourceImage = source,
            Model = model.Name,
            ModelIsCheckpoint = model.IsCheckpoint,
            Runtime = runtime,
            TextEncoder = model.IsCheckpoint ? "" : c.TextEncoderFor(runtime),
            Vae = model.IsCheckpoint ? "" : c.VaeFor(runtime),
            Fast = Bool(o, "fast") ?? c.Fast,
            Precision = PrecisionOf(o) ?? c.Precision,
        };
    }

    static (byte[] Bytes, ImageSize Size) ReadImage(string b64, Func<byte[], int, byte[]>? turn)
    {
        var comma = b64.IndexOf(',');
        if (b64.StartsWith("data:", StringComparison.Ordinal) && comma > 0)
            b64 = b64[(comma + 1)..];
        byte[] source;
        try
        {
            source = Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            throw new ApiException("image must be base64");
        }
        if (ImageInfo.Size(source) == null)
            throw new ApiException("image must be a PNG, JPEG, WebP or BMP");
        // a phone photo is stored on its side with an EXIF orientation that sd.cpp does not read: send it upright
        var (bytes, upright) = ExifOrientation.Upright(source, turn);
        return (bytes, upright ?? throw new ApiException("image must be a PNG, JPEG, WebP or BMP"));
    }

    static readonly string[] VideoFields = ["mode", "prompt", "negative_prompt", "image", "model", "aspect", "size", "seconds", "steps", "count", "seed", "fast"];

    /// <summary>A video: with an image it starts from it, without one it is made from the prompt alone. What is left out is
    /// what the video tab has.</summary>
    static GenerationRequest ParseVideo(JsonObject o, ApiContext c, Func<byte[], int, byte[]>? turn)
    {
        foreach (var k in o.Select(p => p.Key))
            if (!VideoFields.Contains(k))
                throw new ApiException($"unknown field {k} for a video (known: {string.Join(", ", VideoFields)})");
        var set = c.Video ?? new VideoSettings();
        string? Word(string k) => o[k] == null ? null : Str(o, k) ?? throw new ApiException($"{k} must be a string");
        var negative = Word("negative_prompt")?.Trim() ?? "";
        var way = Videos.ParseWay(Word("model") is { Length: > 0 } m ? m : set.Way) ??
                  throw new ApiException($"model must be one of {string.Join(", ", Videos.Ways.Select(Videos.Key))}");
        if (negative.Length > 0 && !Videos.UsesNegative(way))
            throw new ApiException($"negative_prompt has no effect with {Videos.Key(way)} (CFG 1): leave it out, or use another model");
        byte[]? source = null;
        ImageSize? image = null;
        if (Word("image") is { Length: > 0 } b64)
            (source, image) = ReadImage(b64, turn);
        var prompt = Word("prompt")?.Trim() ?? "";
        if (prompt.Length == 0)
            prompt = source != null ? Videos.ImagePrompt : throw new ApiException("prompt or image is needed");
        var files = c.Scan.Video.Find(way, fromImage: source != null) ??
                    throw new ApiException($"files for {Videos.Key(way)} {(source != null ? "from an image" : "from text")} are missing in the model folder: " +
                                           string.Join(", ", c.Scan.Video.Needs(way, source != null).Where(f => f.Found == null).Select(f => f.ExampleFile)));
        var level = Videos.ParseSize(Word("size") is { Length: > 0 } s ? s : set.Size) ?? throw new ApiException("size must be small or standard for a video");
        if (o["aspect"] != null && source != null)
            throw new ApiException("aspect is for a video from text; one from an image has the shape of the image");
        var shape = Videos.ParseShape(Word("aspect") is { Length: > 0 } a ? a : set.Shape) ??
                    throw new ApiException($"aspect must be one of {string.Join(", ", Enum.GetValues<VideoShape>().Select(Videos.Key))} for a video");
        var seconds = (int)(Long(o, "seconds") ?? set.Seconds);
        if (!Videos.Seconds.Contains(seconds))
            throw new ApiException($"seconds must be one of {string.Join(", ", Videos.Seconds)}");
        var steps = (int)(Long(o, "steps") ?? Videos.Steps(way));
        if (steps is < 2 or > MaxSteps)
            throw new ApiException($"steps must be 2 to {MaxSteps} for a video");
        var count = (int)(Long(o, "count") ?? 1);
        if (count is < 1 or > MaxCount)
            throw new ApiException($"count must be 1 to {MaxCount}");
        var seed = Long(o, "seed");
        if (seed is < 0)
            throw new ApiException("seed must be 0 or more");
        var size = image == null ? Videos.Size(way, level, shape) : Videos.SizeFor(way, level, image);
        return Videos.Request(files, prompt, negative, size, seconds, source, "", seed, count, steps, Bool(o, "fast") ?? set.Fast);
    }

    /// <summary>precision, or auto_8bit, the name of v1.7.0 (true: auto, false: 16bit). Null when the request has neither.</summary>
    static string? PrecisionOf(JsonObject o)
    {
        var auto = Bool(o, "auto_8bit");
        if (!o.ContainsKey("precision"))
            return auto == null ? null : auto.Value ? Precisions.Auto : Precisions.Default;
        var p = o["precision"] is JsonValue v && v.TryGetValue<string>(out var word) ? word : null;
        if (!Precisions.IsKnown(p))
            throw new ApiException($"precision must be one of {string.Join(", ", Precisions.All)}");
        if (auto == true && p != Precisions.Auto)
            throw new ApiException($"auto_8bit is precision \"auto\": leave it out to use precision \"{p}\"");
        return p;
    }

    /// <summary>The models, LoRAs and sizes (GET /api/v1/models and the list_models tool).</summary>
    public static JsonObject Catalog(ApiContext c)
    {
        JsonArray Names(IEnumerable<ModelFile> files, string? chosen) =>
            new(files.Select(f => (JsonNode)new JsonObject
            {
                ["name"] = f.Name,
                ["gb"] = Math.Round(f.Bytes / 1e9, 2),
                ["chosen"] = string.Equals(f.Name, chosen, StringComparison.OrdinalIgnoreCase),
                ["runtime"] = Runtimes.Key(f.Runtime),
            }).ToArray());
        JsonObject SizesOf(QwenRuntime r) => new(Sizes.T2ISizes(r).Select(a => new KeyValuePair<string, JsonNode?>(a.Aspect,
            new JsonArray(a.Sizes.Select(s => (JsonNode)JsonValue.Create($"{s.Width}x{s.Height}")).ToArray()))));
        JsonObject RecommendedOf(QwenRuntime r) => new(Sizes.T2ISizes(r).Select(a => new KeyValuePair<string, JsonNode?>(a.Aspect,
            JsonValue.Create($"{Sizes.RecommendedT2I(a.Aspect, c.MaxPixels, r).Width}x{Sizes.RecommendedT2I(a.Aspect, c.MaxPixels, r).Height}"))));
        return new JsonObject
        {
            ["model_folder"] = c.Scan.Root,
            ["layout"] = c.Scan.Layout.ToString(),
            ["edit_models"] = Names(c.Scan.EditModels, c.EditModel),
            ["t2i_models"] = Names(c.Scan.T2IModels, c.T2IModel),
            ["loras"] = new JsonArray(c.Scan.Loras.Select(f => (JsonNode)JsonValue.Create(f.Name)).ToArray()),
            // the runtime each LoRA is for ("any": its file does not tell)
            ["lora_runtimes"] = new JsonObject(c.Scan.Loras.Select(f => new KeyValuePair<string, JsonNode?>(f.Name,
                JsonValue.Create(f.AnyRuntime ? "any" : Runtimes.Key(f.Runtime))))),
            // the 25xx models; the models whose runtime is 2.1 take the sizes of the _21 lists
            ["t2i_sizes"] = SizesOf(QwenRuntime.Qwen25xx),
            ["t2i_recommended"] = RecommendedOf(QwenRuntime.Qwen25xx),
            ["t2i_sizes_21"] = SizesOf(QwenRuntime.Qwen21),
            ["t2i_recommended_21"] = RecommendedOf(QwenRuntime.Qwen21),
            ["edit_long_sides"] = new JsonArray(Sizes.LongSides.Select(l => (JsonNode)JsonValue.Create(l)).ToArray()),
            ["edit_recommended_long_side"] = Sizes.RecommendedLongSide(c.MaxPixels),
            ["default_steps"] = new JsonObject { ["edit"] = c.EditSteps, ["t2i"] = c.T2ISteps },
            // fast mode and the precision when a request leaves them out: what the window has
            ["default_fast"] = c.Fast,
            ["default_precision"] = c.Precision,
            ["precisions"] = new JsonArray(Precisions.All.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()),
            ["default_auto_8bit"] = c.Precision == Precisions.Auto,
            ["video"] = VideoCatalog(c),
        };
    }

    /// <summary>What generate_video takes: the models with what they can start from, the sizes and the lengths.</summary>
    static JsonObject VideoCatalog(ApiContext c)
    {
        var set = c.Video ?? new VideoSettings();
        static JsonArray Words(IEnumerable<string> all) => new(all.Select(w => (JsonNode)JsonValue.Create(w)).ToArray());
        return new JsonObject
        {
            ["models"] = new JsonArray(Videos.Ways.Select(w => (JsonNode)new JsonObject
            {
                ["name"] = Videos.Key(w),
                ["from_text"] = c.Scan.Video.Has(w, fromImage: false),
                ["from_image"] = c.Scan.Video.Has(w, fromImage: true),
                ["missing_files"] = Words(new[] { false, true }.SelectMany(i => c.Scan.Video.Needs(w, i)).Where(f => f.Found == null).Select(f => f.ExampleFile).Distinct()),
                ["steps"] = Videos.Steps(w),
                ["fps"] = Videos.Fps(w),
                ["sizes"] = new JsonObject(Enum.GetValues<VideoSize>().Select(s => new KeyValuePair<string, JsonNode?>(Videos.Key(s),
                    new JsonObject(Enum.GetValues<VideoShape>().Select(a => new KeyValuePair<string, JsonNode?>(Videos.Key(a),
                        JsonValue.Create($"{Videos.Size(w, s, a).Width}x{Videos.Size(w, s, a).Height}"))))))),
            }).ToArray()),
            ["seconds"] = new JsonArray(Videos.Seconds.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()),
            ["default_model"] = set.Way,
            ["default_size"] = set.Size,
            ["default_aspect"] = set.Shape,
            ["default_seconds"] = set.Seconds,
            ["default_fast"] = set.Fast,
        };
    }

    /// <summary>The answer for videos: the files on the PC, and the videos themselves in base64.</summary>
    public static JsonObject VideoResult(IEnumerable<GeneratedImage> videos) => new()
    {
        ["videos"] = new JsonArray(videos.Select(v => (JsonNode)new JsonObject
        {
            ["file"] = v.Path, ["seed"] = v.Seed, ["width"] = v.Width, ["height"] = v.Height, ["steps"] = v.Steps,
            ["frames"] = v.Video?.Frames, ["fps"] = v.Video?.Fps, ["model"] = v.Video == null ? null : Videos.Key(v.Video.Way), ["fast"] = v.Fast,
            ["mime_type"] = Path.GetExtension(v.Path) == ".avi" ? "video/x-msvideo" : "video/mp4",
            ["video_base64"] = Convert.ToBase64String(File.ReadAllBytes(v.Path)),
        }).ToArray()),
    };

    public static JsonObject Result(IEnumerable<GeneratedImage> images, bool withPng) => new()
    {
        ["images"] = new JsonArray(images.Select(i =>
        {
            var o = new JsonObject
            {
                ["file"] = i.Path, ["seed"] = i.Seed, ["width"] = i.Width, ["height"] = i.Height, ["steps"] = i.Steps,
                ["fast"] = i.Fast,
            };
            if (i.Weights != null) // the precision that was used, and why
                o["weights"] = i.Weights.ToJson();
            if (withPng)
                o["png_base64"] = Convert.ToBase64String(i.Png);
            return (JsonNode)o;
        }).ToArray()),
    };
}

/// <summary>Who may use the API: anyone on this PC (127.0.0.1), and others with the key (Authorization: Bearer KEY).</summary>
public static class ApiAuth
{
    public static bool IsLoopback(IPAddress? ip)
    {
        if (ip == null)
            return false;
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip);
    }

    public static bool KeyMatches(string? authorization, string key)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(authorization))
            return false;
        const string prefix = "Bearer ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var given = Encoding.UTF8.GetBytes(authorization[prefix.Length..].Trim());
        var want = Encoding.UTF8.GetBytes(key);
        return CryptographicOperations.FixedTimeEquals(given, want);
    }

    /// <summary>Null when allowed, or the HTTP status to refuse with. A browser page (it sends Origin) needs the key
    /// even from this PC, so web pages cannot use the keyless local access.</summary>
    public static int? Check(IPAddress? remote, string? authorization, string? origin, string key)
    {
        if (KeyMatches(authorization, key))
            return null;
        if (!string.IsNullOrEmpty(origin))
            return 403;
        return IsLoopback(remote) ? null : 401;
    }
}
