using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

/// <summary>The MCP server (Streamable HTTP, answering with application/json; no sessions). Tools: generate_image,
/// edit_image, generate_video, list_models. Speaks the 2025-11-25 handshake (and the older revisions clients may ask for).</summary>
public sealed class McpHandler(IArqBackend backend)
{
    public const string LatestProtocol = "2025-11-25";

    public static readonly string[] SupportedProtocols = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public const string ToolGenerate = "generate_image";
    public const string ToolEdit = "edit_image";
    public const string ToolVideo = "generate_video";
    public const string ToolList = "list_models";

    static JsonObject LoraSchema() => new()
    {
        ["type"] = "array",
        ["description"] = "LoRAs to merge into the model, by name from list_models (one for the model's runtime, see lora_runtimes).",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "LoRA file name as listed by list_models." },
                ["weight"] = new JsonObject { ["type"] = "number", ["description"] = "Strength, usually 0.5 to 1.0 (default 1.0)." },
            },
            ["required"] = new JsonArray("name"),
        },
    };

    static JsonObject Common(JsonObject props)
    {
        props["prompt"] = new JsonObject { ["type"] = "string", ["description"] = "What to draw (or how to change the image). English or Chinese works best." };
        props["negative_prompt"] = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "What should not be in the image, as a list of words (\"plants, lamp\"), not as a sentence with \"no\". Leave out for none. " +
                              "With Qwen-Image 2.1, the AIO models and the Lightning or Turbo LoRAs it makes each step take about twice as long; with the other models the time stays the same. " +
                              "With those LoRAs, the AIO models and Qwen-Image 2.1 below 20 steps the effect is weaker: things get fewer, but some may stay.",
        };
        props["loras"] = LoraSchema();
        props["steps"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ApiRequests.MaxSteps, ["description"] = "Sampling steps. Leave out to use ArQ UI's setting." };
        props["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ApiRequests.MaxCount, ["description"] = "Number of images (each with the next seed). Default 1." };
        props["seed"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "Seed for the first image. Leave out for a random one." };
        props["fast"] = new JsonObject { ["type"] = "boolean", ["description"] = "true: faster, but the image differs a little from the normal one with the same seed (some steps are estimated from the ones before, and the last ones leave out the negative prompt, except with a sampler that adds new noise at every step). false: the normal image. Leave out to use ArQ UI's setting." };
        props["precision"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(Precisions.All.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()),
            ["description"] = "Precision of the model's weights. 16bit: as in the file, the best image. 8bit: about half the memory, and the image changes a little. 5bit: about 35%, and it changes more. 4bit: about 30%, but words written in the image and fine shapes may break. " +
                              "auto: 16bit while memory is enough, 8bit when it is not (faster than reading from disk at every step). A file that is smaller already stays as it is. Leave out to use ArQ UI's setting.",
        };
        props["auto_8bit"] = new JsonObject { ["type"] = "boolean", ["description"] = "Older name: true is precision auto, false is 16bit. Use precision instead." };
        props["model"] = new JsonObject { ["type"] = "string", ["description"] = "Model name from list_models. Leave out to use the one chosen in ArQ UI." };
        return props;
    }

    public static JsonArray Tools() =>
    [
        new JsonObject
        {
            ["name"] = ToolGenerate,
            ["title"] = "Generate an image from text",
            ["description"] = "Make images from a text prompt with Qwen-Image (2512 or 2.1, the model chosen in ArQ UI) on the Intel GPU of the PC running ArQ UI. " +
                              "Takes about 1 to 10 minutes per image. Returns a preview of each image and the path where the PNG was saved on that PC.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = Common(new JsonObject
                {
                    ["size"] = new JsonObject { ["type"] = "string", ["description"] = "Output size like \"1024x1024\"; must be one of t2i_sizes from list_models (t2i_sizes_21 for a model whose runtime is 2.1). Leave out to use the recommended size." },
                    ["aspect"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Sizes.T2I.Select(a => (JsonNode)JsonValue.Create(a.Aspect)).ToArray()), ["description"] = "Aspect ratio; picks the recommended size of that ratio when size is left out." },
                }),
                ["required"] = new JsonArray("prompt"),
            },
        },
        new JsonObject
        {
            ["name"] = ToolEdit,
            ["title"] = "Edit an image",
            ["description"] = "Edit an image by instruction with Qwen-Image-Edit or Qwen-Image 2.1 on the Intel GPU of the PC running ArQ UI. " +
                              "The output keeps the source's aspect ratio; long_side sets its size. Returns a preview of each image and the path where the PNG was saved on that PC.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = Common(new JsonObject
                {
                    ["image"] = new JsonObject { ["type"] = "string", ["description"] = "The source image as base64 (PNG, JPEG, WebP or BMP)." },
                    ["long_side"] = new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(Sizes.LongSides.Select(l => (JsonNode)JsonValue.Create(l)).ToArray()), ["description"] = "Long side of the output in pixels. Leave out to use the recommended one." },
                }),
                ["required"] = new JsonArray("prompt", "image"),
            },
        },
        new JsonObject
        {
            ["name"] = ToolVideo,
            ["title"] = "Generate a video",
            ["description"] = "Make a short video (2 to 5 seconds, no sound) with Wan 2.2 on the Intel GPU of the PC running ArQ UI: from a text prompt alone, or from an image that then starts to move. " +
                              "Takes minutes (the 20-step models up to an hour or more). Returns the first frame of each video and the path where the MP4 was saved on that PC.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["prompt"] = new JsonObject { ["type"] = "string", ["description"] = "What happens in the video: the subject, its movement and the camera. English or Chinese works best. Needed without an image." },
                    ["image"] = new JsonObject { ["type"] = "string", ["description"] = "The first frame as base64 (PNG, JPEG, WebP or BMP). Leave out to make the video from the prompt alone." },
                    ["model"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = Words(Videos.Ways.Select(Videos.Key)),
                        ["description"] = "14b-4steps: the fastest, good quality. 14b-20steps: the full steps, many times slower. 5b: 24 frames a second. Leave out to use ArQ UI's setting; list_models shows which have their files.",
                    },
                    ["seconds"] = new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(Videos.Seconds.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()), ["description"] = "Length. Shorter is faster. Leave out to use ArQ UI's setting." },
                    ["size"] = new JsonObject { ["type"] = "string", ["enum"] = Words(Enum.GetValues<VideoSize>().Select(Videos.Key)), ["description"] = "small is about twice as fast as standard. Leave out to use ArQ UI's setting." },
                    ["aspect"] = new JsonObject { ["type"] = "string", ["enum"] = Words(Enum.GetValues<VideoShape>().Select(Videos.Key)), ["description"] = "Shape of a video from text. With an image, the video has the shape of the image." },
                    ["negative_prompt"] = new JsonObject { ["type"] = "string", ["description"] = "What should not be in the video. Not for 14b-4steps, where it has no effect." },
                    ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ApiRequests.MaxCount, ["description"] = "Number of videos (each with the next seed). Default 1." },
                    ["seed"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "Seed for the first video. Leave out for a random one." },
                    ["steps"] = new JsonObject { ["type"] = "integer", ["minimum"] = 2, ["maximum"] = ApiRequests.MaxSteps, ["description"] = "Sampling steps. Leave out for the model's own (4 or 20)." },
                    ["fast"] = new JsonObject { ["type"] = "boolean", ["description"] = "true: faster, but the video differs a little from the normal one with the same seed (with 20 steps some take the result of the one before and the last ones leave out the negative prompt; with 4 steps no step is left out; after the first steps each frame looks only at some of the others, and the LoRA and the decoding are computed in a shorter way). false: the normal video. Leave out to use ArQ UI's setting." },
                },
            },
        },
        new JsonObject
        {
            ["name"] = ToolList,
            ["title"] = "List models and LoRAs",
            ["description"] = "List the Qwen-Image models, LoRAs and output sizes ArQ UI can use, with the recommended sizes for this GPU, and the choices for videos (\"video\").",
            ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        },
    ];

    static JsonArray Words(IEnumerable<string> all) => new(all.Select(w => (JsonNode)JsonValue.Create(w)).ToArray());

    static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    static JsonObject Ok(JsonNode? id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result };

    static JsonObject ToolText(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    /// <summary>Handles one JSON-RPC message. Null for notifications and responses (HTTP 202).</summary>
    public async Task<JsonObject?> HandleAsync(JsonNode? message, CancellationToken ct)
    {
        if (message is not JsonObject m || m["jsonrpc"]?.ToString() != "2.0")
            return Error(null, -32600, "Invalid Request");
        var id = m["id"];
        var method = m["method"]?.ToString();
        if (method == null)
            return null; // a response from the client
        if (id == null)
            return null; // a notification (notifications/initialized, cancelled…)
        var p = m["params"] as JsonObject ?? [];
        switch (method)
        {
            case "initialize":
            {
                var asked = p["protocolVersion"]?.ToString();
                var version = asked != null && SupportedProtocols.Contains(asked) ? asked : LatestProtocol;
                return Ok(id, new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "arq-ui", ["title"] = "ArQ UI", ["version"] = AppVersion.Version },
                    ["instructions"] = "ArQ UI makes and edits images with Qwen-Image and makes short videos with Wan 2.2 on an Intel GPU. Call list_models first to see models, LoRAs and sizes. " +
                                       "Generation is slow (minutes); request one image at a time unless more are needed.",
                });
            }
            case "ping":
                return Ok(id, new JsonObject());
            case "tools/list":
                return Ok(id, new JsonObject { ["tools"] = Tools() });
            case "tools/call":
                return Ok(id, await CallAsync(p, ct));
            default:
                return Error(id, -32601, $"Method not found: {method}");
        }
    }

    async Task<JsonObject> CallAsync(JsonObject p, CancellationToken ct)
    {
        var name = p["name"]?.ToString();
        var args = p["arguments"] as JsonObject ?? [];
        try
        {
            var context = backend.Context();
            switch (name)
            {
                case ToolList:
                    return ToolText(ApiRequests.Catalog(context).ToJsonString(WorkflowBuilder.Pretty), false);
                case ToolGenerate:
                case ToolEdit:
                case ToolVideo:
                {
                    var mode = name == ToolEdit ? Mode.Edit : name == ToolVideo ? Mode.Video : Mode.T2I;
                    var request = ApiRequests.Parse((JsonObject)args.DeepClone(), mode, context, backend.Turn);
                    var images = await backend.GenerateAsync(request, ct);
                    var content = new JsonArray();
                    foreach (var image in images.Where(i => i.Png.Length > 0))
                    {
                        var (bytes, mime) = backend.Preview(image.Png);
                        content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(bytes), ["mimeType"] = mime });
                    }
                    var lines = images.Select(i => $"saved {i.Path} ({i.Width}x{i.Height}, {(i.Video is { } v ? $"{v.Frames} frames at {v.Fps} fps, " : "")}seed {i.Seed}, {i.Steps} steps{(i.Fast ? ", fast mode" : "")}{(i.Weights is { } w ? $", {w.Bits}-bit weights{(w.Reason == "memory_short" ? ": memory was short" : "")}" : "")})");
                    content.Add(new JsonObject { ["type"] = "text", ["text"] = string.Join("\n", lines) });
                    return new JsonObject { ["content"] = content, ["isError"] = false };
                }
                default:
                    return ToolText($"unknown tool {name}", true);
            }
        }
        catch (ApiException e)
        {
            return ToolText(e.Message, true);
        }
        catch (EngineException e)
        {
            return ToolText((e.OutOfDeviceMemory ? "The GPU ran out of memory; try a smaller size. " : "") + e.Message +
                            (e is WorkflowRejectedException w && w.Problems.Count > 0 ? "\n" + string.Join("\n", w.Problems) : ""), true);
        }
        catch (OperationCanceledException)
        {
            return ToolText("cancelled", true);
        }
    }
}
