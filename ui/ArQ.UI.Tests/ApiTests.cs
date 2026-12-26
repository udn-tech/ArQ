using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using ArQ.UI.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ArQ.UI.Tests;

/// <summary>A backend like the window's: the fake model folder, the B50 sizes, and images made by a fake sd-server.</summary>
sealed class FakeBackend(ScanResult scan, Func<GenerationRequest, List<GeneratedImage>>? make = null) : IArqBackend
{
    public List<GenerationRequest> Requests { get; } = [];

    public ApiContext Context() => new(scan, "Qwen-Rapid-AIO-example.safetensors", "qwen_image_2512_fp8_e4m3fn.safetensors",
        "qwen_2.5_vl_7b_fp8_scaled.safetensors", "qwen_image_vae.safetensors", 8, 20, 1024L * 1024,
        "qwen3vl_8b_bf16.safetensors", "qwen_image_2.1_vae_bf16.safetensors");

    public Task<List<GeneratedImage>> GenerateAsync(GenerationRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        var seeds = Generator.Seeds(request.Seed, request.Count);
        return Task.FromResult(make?.Invoke(request) ??
                               seeds.Select(s => new GeneratedImage($"C:/out/{s}.png", s, request.Width, request.Height, request.Steps, [1, 2, 3])).ToList());
    }

    public (byte[] Bytes, string MimeType) Preview(byte[] png) => ([9, 9], "image/jpeg");

    /// <summary>Stands in for GDI+: a PNG header of the turned size (what ImageInfo reads).</summary>
    public byte[] Turn(byte[] image, int orientation) => Photos.TurnedPng(image, orientation);
}

static class Net
{
    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public static StringContent Json(string s) => new(s, Encoding.UTF8, "application/json");
}

public class ApiAuthTests
{
    const string Key = "arq_secret";

    [Fact]
    public void LocalNeedsNoKeyLanNeedsTheKey()
    {
        // 192.0.2.x is the documentation range (RFC 5737): any address that is not this PC
        Assert.Null(ApiAuth.Check(IPAddress.Loopback, null, null, Key));
        Assert.Null(ApiAuth.Check(IPAddress.IPv6Loopback, null, null, Key));
        Assert.Null(ApiAuth.Check(IPAddress.Parse("::ffff:127.0.0.1"), null, null, Key));
        Assert.Equal(401, ApiAuth.Check(IPAddress.Parse("192.0.2.20"), null, null, Key));
        Assert.Equal(401, ApiAuth.Check(IPAddress.Parse("192.0.2.20"), "Bearer wrong", null, Key));
        Assert.Equal(401, ApiAuth.Check(IPAddress.Parse("192.0.2.20"), Key, null, Key));
        Assert.Null(ApiAuth.Check(IPAddress.Parse("192.0.2.20"), "Bearer " + Key, null, Key));
        Assert.Null(ApiAuth.Check(IPAddress.Parse("192.0.2.20"), "bearer " + Key, null, Key));
        // web pages (Origin) need the key even from this PC
        Assert.Equal(403, ApiAuth.Check(IPAddress.Loopback, null, "http://evil.example", Key));
        Assert.Null(ApiAuth.Check(IPAddress.Loopback, "Bearer " + Key, "http://localhost", Key));
        Assert.Equal(401, ApiAuth.Check(null, null, null, Key));
    }
}

public class ApiRequestTests
{
    static readonly byte[] Png4x3 = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAIAAAA7ljmRAAAAEklEQVR4nGP8z4AATEhsPBwAM9EBBRbIa6wAAAAASUVORK5CYII=");

    static ApiContext Context(TempDir t) => new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path))).Context();

    static JsonObject J(string s) => JsonNode.Parse(s)!.AsObject();

    [Fact]
    public void T2IDefaultsToTheWindowAndTheRecommendedSize()
    {
        using var t = new TempDir();
        var r = ApiRequests.Parse(J("""{"prompt": "a cat"}"""), Mode.T2I, Context(t));
        Assert.Equal(Mode.T2I, r.Mode);
        Assert.Equal((1024, 1024), (r.Width, r.Height));
        Assert.Equal(20, r.Steps);
        Assert.Equal(1, r.Count);
        Assert.Null(r.Seed);
        Assert.Equal("qwen_image_2512_fp8_e4m3fn.safetensors", r.Model);
        Assert.Equal("qwen_2.5_vl_7b_fp8_scaled.safetensors", r.TextEncoder);
        var wide = ApiRequests.Parse(J("""{"prompt": "a cat", "aspect": "16:9", "seed": 5, "count": 2, "steps": 4, "loras": [{"name": "qwen_style_lora.safetensors", "weight": 0.5}, "styles/qwen-edit-detail.safetensors"]}"""), Mode.T2I, Context(t));
        Assert.Equal((1344, 768), (wide.Width, wide.Height));
        Assert.Equal(5, wide.Seed);
        Assert.Equal(2, wide.Count);
        Assert.Equal([new LoraChoice("qwen_style_lora.safetensors", 0.5), new LoraChoice("styles/qwen-edit-detail.safetensors", 1.0)], wide.Loras);
        var sized = ApiRequests.Parse(J("""{"prompt": "a cat", "size": "1664x928"}"""), Mode.T2I, Context(t));
        Assert.Equal((1664, 928), (sized.Width, sized.Height));
    }

    /// <summary>negative_prompt: only what the request says (as with the prompt, the box in the window is not used).</summary>
    [Theory]
    [InlineData("""{"prompt": "a room"}""", "")]
    [InlineData("""{"prompt": "a room", "negative_prompt": null}""", "")]
    [InlineData("""{"prompt": "a room", "negative_prompt": "  "}""", "")]
    [InlineData("""{"prompt": "a room", "negative_prompt": " plants, lamp\n"}""", "plants, lamp")]
    public void NegativePromptComesFromTheRequest(string json, string expected)
    {
        using var t = new TempDir();
        Assert.Equal(expected, ApiRequests.Parse(J(json), Mode.T2I, Context(t)).NegativePrompt);
        var edit = J(json);
        edit["image"] = Convert.ToBase64String(Png4x3);
        Assert.Equal(expected, ApiRequests.Parse(edit, Mode.Edit, Context(t)).NegativePrompt);
    }

    [Fact]
    public void NegativePromptMustBeAString()
    {
        using var t = new TempDir();
        Assert.Contains("negative_prompt", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "a room", "negative_prompt": ["plants"]}"""), Mode.T2I, Context(t))).Message);
        foreach (var tool in McpHandler.Tools().Where(x => x!["name"]!.ToString() != McpHandler.ToolList))
            Assert.Equal("string", tool!["inputSchema"]!["properties"]!["negative_prompt"]!["type"]!.ToString());
    }

    /// <summary>fast: what the request says, else the check box in the window.</summary>
    [Theory]
    [InlineData("""{"prompt": "a cat"}""", false, false)]
    [InlineData("""{"prompt": "a cat"}""", true, true)]
    [InlineData("""{"prompt": "a cat", "fast": true}""", false, true)]
    [InlineData("""{"prompt": "a cat", "fast": false}""", true, false)]
    public void FastModeFollowsTheRequestThenTheWindow(string json, bool window, bool expected)
    {
        using var t = new TempDir();
        var c = Context(t) with { Fast = window };
        Assert.Equal(expected, ApiRequests.Parse(J(json), Mode.T2I, c).Fast);
        Assert.Equal(window, (bool)ApiRequests.Catalog(c)["default_fast"]!);
    }

    /// <summary>precision: what the request says, else the list in the window. auto_8bit is the older name of "auto".</summary>
    [Theory]
    [InlineData("""{"prompt": "a cat"}""", "16bit", "16bit")]
    [InlineData("""{"prompt": "a cat"}""", "4bit", "4bit")]
    [InlineData("""{"prompt": "a cat", "precision": "8bit"}""", "4bit", "8bit")]
    [InlineData("""{"prompt": "a cat", "precision": "16bit"}""", "auto", "16bit")]
    [InlineData("""{"prompt": "a cat", "precision": "4bit", "auto_8bit": false}""", "auto", "4bit")]
    [InlineData("""{"prompt": "a cat", "auto_8bit": true}""", "16bit", "auto")]
    [InlineData("""{"prompt": "a cat", "auto_8bit": false}""", "auto", "16bit")]
    public void PrecisionFollowsTheRequestThenTheWindow(string json, string window, string expected)
    {
        using var t = new TempDir();
        var c = Context(t) with { Precision = window };
        var r = ApiRequests.Parse(J(json), Mode.T2I, c);
        Assert.Equal((expected, false), (r.Precision, r.Fast));
        var catalog = ApiRequests.Catalog(c);
        Assert.Equal((window, window == "auto"), (catalog["default_precision"]!.ToString(), (bool)catalog["default_auto_8bit"]!));
        Assert.Equal(["auto", "16bit", "8bit", "5bit", "4bit"], catalog["precisions"]!.AsArray().Select(p => p!.ToString()));
        foreach (var tool in McpHandler.Tools().Where(x => x!["name"]!.ToString() is not (McpHandler.ToolList or McpHandler.ToolVideo)))
        {
            var props = tool!["inputSchema"]!["properties"]!;
            Assert.Equal(Precisions.All, props["precision"]!["enum"]!.AsArray().Select(p => p!.ToString()));
            Assert.Equal("boolean", props["auto_8bit"]!["type"]!.ToString());
        }
    }

    [Theory]
    [InlineData("""{"prompt": "a cat", "precision": "3bit"}""", "precision must be one of auto, 16bit")]
    [InlineData("""{"prompt": "a cat", "precision": 8}""", "precision must be one of auto, 16bit")]
    [InlineData("""{"prompt": "a cat", "precision": "4bit", "auto_8bit": true}""", "leave it out")]
    [InlineData("""{"prompt": "a cat", "auto_8bit": "yes"}""", "auto_8bit")]
    public void BadPrecisions(string json, string message)
    {
        using var t = new TempDir();
        Assert.Contains(message, Assert.Throws<ApiException>(() => ApiRequests.Parse(J(json), Mode.T2I, Context(t))).Message);
    }

    /// <summary>What sd-server held goes from the job to the answer of the API and to the words of the window.</summary>
    [Theory]
    [InlineData("""{"asked": "auto", "held": "8bit", "bits": 8, "reason": "memory_short", "need_gib": 25.2, "held_gib": 13.4, "room_gib": 18.0, "text": "x"}""", true, "weightsShort", "8|25.2|18.0")]
    [InlineData("""{"asked": "auto", "held": "file", "bits": 16, "reason": "enough_memory", "need_gib": 25.2, "held_gib": 25.2, "room_gib": 40}""", false, "weightsEnough", "16")]
    [InlineData("""{"asked": "16bit", "held": "file", "bits": 8, "reason": "already_small", "need_gib": 12.0, "held_gib": 12.0, "room_gib": 8.5}""", false, "weightsSmall", "8")]
    [InlineData("""{"asked": "4bit", "held": "4bit", "bits": 4, "reason": "asked", "need_gib": 25.2, "held_gib": 7.1, "room_gib": 40}""", true, "weightsPacked", "4|7.1")]
    [InlineData("""{"asked": "16bit", "held": "file", "bits": 16, "reason": "asked", "need_gib": 25.2, "held_gib": 25.2, "room_gib": 40}""", false, "weightsFull", "16")]
    public void ThePrecisionThatWasUsedIsShown(string weights, bool packed, string word, string shown)
    {
        var pick = WeightsPick.Read(J($$"""{"weights": {{weights}}}"""))!;
        Assert.Equal((packed, word), (pick.Packed, pick.WordKey));
        foreach (var lang in new[] { "en", "ja" })
        {
            var text = new Localizer(lang).T(word, pick.Bits, pick.NeedGiB.ToString("0.0"), pick.HeldGiB.ToString("0.0"), pick.RoomGiB.ToString("0.0"));
            Assert.All(shown.Split('|'), part => Assert.Contains(part, text));
        }
        var image = new GeneratedImage("a.png", 1, 64, 64, 8, []) { Weights = pick };
        var sent = ApiRequests.Result([image], withPng: false)["images"]![0]!;
        Assert.Equal(pick, WeightsPick.Read(sent));
        // an older sd-server says nothing about it
        Assert.Null(WeightsPick.Read(J("""{"media": []}""")));
        Assert.Null(ApiRequests.Result([image with { Weights = null }], withPng: false)["images"]![0]!["weights"]);
    }

    [Fact]
    public void FastModeMustBeABoolean()
    {
        using var t = new TempDir();
        Assert.Contains("fast", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "a cat", "fast": "yes"}"""), Mode.T2I, Context(t))).Message);
        foreach (var tool in McpHandler.Tools().Where(x => x!["name"]!.ToString() is not (McpHandler.ToolList or McpHandler.ToolVideo)))
            Assert.Equal("boolean", tool!["inputSchema"]!["properties"]!["fast"]!["type"]!.ToString());
    }

    [Fact]
    public void EditTakesTheImageAndTheLongSide()
    {
        using var t = new TempDir();
        var b64 = Convert.ToBase64String(Png4x3);
        var r = ApiRequests.Parse(J($$"""{"prompt": "hat", "image": "{{b64}}", "long_side": 1280}"""), Mode.Edit, Context(t));
        Assert.Equal((1280, 960), (r.Width, r.Height));
        Assert.True(r.ModelIsCheckpoint);
        Assert.Equal("", r.TextEncoder);
        Assert.Equal(8, r.Steps);
        Assert.Equal(Png4x3, r.SourceImage);
        var d = ApiRequests.Parse(J($$"""{"prompt": "hat", "image": "data:image/png;base64,{{b64}}", "model": "qwen_image_edit_2511_bf16.safetensors"}"""), Mode.Edit, Context(t));
        Assert.Equal((1024, 768), (d.Width, d.Height));
        Assert.False(d.ModelIsCheckpoint);
        Assert.Equal("qwen_image_vae.safetensors", d.Vae);
    }

    [Fact]
    public void AModelByNameBringsItsRuntime()
    {
        using var t = new TempDir();
        var c = new FakeBackend(ModelScanner.Scan(FakeModels.WithQwen21(t.Path))).Context();
        var b64 = Convert.ToBase64String(Png4x3);
        var r = ApiRequests.Parse(J($$"""{"prompt": "hat", "image": "{{b64}}", "model": "qwen_image_2.1_bf16.safetensors", "loras": ["style21.safetensors"]}"""), Mode.Edit, c);
        Assert.Equal(QwenRuntime.Qwen21, r.Runtime);
        Assert.Equal(("qwen3vl_8b_bf16.safetensors", "qwen_image_2.1_vae_bf16.safetensors"), (r.TextEncoder, r.Vae));
        Assert.Equal((1024, 768), (r.Width, r.Height));
        // the window's steps are for its 25xx model; the 2.1 models start at their own
        Assert.Equal(25, r.Steps);
        var turbo = ApiRequests.Parse(J("""{"prompt": "x", "model": "qwen_image_2.1_turbo_bf16.safetensors", "size": "1280x1280"}"""), Mode.T2I, c);
        Assert.Equal((8, 1280), (turbo.Steps, turbo.Width));
        var merged = ApiRequests.Parse(J("""{"prompt": "x", "model": "merged21.safetensors"}"""), Mode.T2I, c);
        Assert.True(merged.ModelIsCheckpoint);
        Assert.Equal("", merged.TextEncoder);
        Assert.Equal(QwenRuntime.Qwen25xx, ApiRequests.Parse(J("""{"prompt": "x"}"""), Mode.T2I, c).Runtime);

        // sizes and LoRAs of the other runtime are refused before sd-server is switched
        Assert.Contains("size", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "x", "model": "my-finetune.safetensors", "size": "1328x1328"}"""), Mode.T2I, c)).Message);
        Assert.Contains("2.1", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "x", "loras": ["style21.safetensors"]}"""), Mode.T2I, c)).Message);

        var list = ApiRequests.Catalog(c);
        Assert.Equal("2.1", list["edit_models"]!.AsArray().Single(m => m!["name"]!.ToString() == "my-finetune.safetensors")!["runtime"]!.ToString());
        Assert.Equal("25xx", list["edit_models"]![0]!["runtime"]!.ToString());
        Assert.Equal("2.1", list["lora_runtimes"]!["style21.safetensors"]!.ToString());
        Assert.Contains("1280x1280", list["t2i_sizes_21"]!["1:1"]!.AsArray().Select(x => x!.ToString()));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void EditTurnsAPhotoUpright(int orientation)
    {
        // a phone photo stored 640 x 480 on its side: sent upright (portrait) and sized as it is shown
        using var t = new TempDir();
        var jpeg = Photos.Jpeg(640, 480, orientation);
        var backend = new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path)));
        var r = ApiRequests.Parse(J($$"""{"prompt": "hat", "image": "{{Convert.ToBase64String(jpeg)}}", "long_side": 1280}"""), Mode.Edit, backend.Context(), backend.Turn);
        Assert.Equal((960, 1280), (r.Width, r.Height));
        Assert.Equal(new ImageSize(480, 640), ImageInfo.Size(r.SourceImage!));
        Assert.NotEqual(jpeg, r.SourceImage);
    }

    [Fact]
    public void EditSendsAPhotoWithoutTheTagAsItIs()
    {
        using var t = new TempDir();
        var backend = new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path)));
        foreach (var jpeg in new[] { Photos.Jpeg(640, 480, null), Photos.Jpeg(640, 480, 1) })
        {
            var r = ApiRequests.Parse(J($$"""{"prompt": "hat", "image": "{{Convert.ToBase64String(jpeg)}}", "long_side": 1280}"""), Mode.Edit, backend.Context(), backend.Turn);
            Assert.Equal((1280, 960), (r.Width, r.Height));
            // the same bytes go to sd-server
            Assert.Equal(jpeg, r.SourceImage);
        }
    }

    [Theory]
    [InlineData("""{"prompt": ""}""", "prompt")]
    [InlineData("""{"prompt": "x", "size": "1000x1000"}""", "size")]
    [InlineData("""{"prompt": "x", "aspect": "5:4"}""", "aspect")]
    [InlineData("""{"prompt": "x", "count": 9}""", "count")]
    [InlineData("""{"prompt": "x", "steps": 0}""", "steps")]
    [InlineData("""{"prompt": "x", "seed": -1}""", "seed")]
    [InlineData("""{"prompt": "x", "loras": ["z_image_style_lora.safetensors"]}""", "LoRA")]
    [InlineData("""{"prompt": "x", "model": "sd15_checkpoint.safetensors"}""", "model")]
    [InlineData("""{"prompt": "x", "image": "AAAA"}""", "edit")]
    [InlineData("""{"prompt": "x", "cfg": 3}""", "unknown field")]
    public void BadT2IRequests(string json, string word)
    {
        using var t = new TempDir();
        var e = Assert.Throws<ApiException>(() => ApiRequests.Parse(J(json), Mode.T2I, Context(t)));
        Assert.Contains(word, e.Message);
    }

    [Fact]
    public void BadEditRequests()
    {
        using var t = new TempDir();
        Assert.Contains("image", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "x"}"""), Mode.Edit, Context(t))).Message);
        Assert.Contains("PNG", Assert.Throws<ApiException>(() => ApiRequests.Parse(J("""{"prompt": "x", "image": "AAAA"}"""), Mode.Edit, Context(t))).Message);
        var b64 = Convert.ToBase64String(Png4x3);
        Assert.Contains("long_side", Assert.Throws<ApiException>(() => ApiRequests.Parse(J($$"""{"prompt": "x", "image": "{{b64}}", "long_side": 1000}"""), Mode.Edit, Context(t))).Message);
        Assert.Throws<ApiException>(() => ApiRequests.ParseMode("audio"));
        Assert.Equal(Mode.Edit, ApiRequests.ParseMode("i2i"));
    }

    [Fact]
    public void CatalogListsModelsAndSizes()
    {
        using var t = new TempDir();
        var c = ApiRequests.Catalog(Context(t));
        Assert.Equal(2, c["edit_models"]!.AsArray().Count);
        Assert.Equal(3, c["loras"]!.AsArray().Count);
        Assert.Equal("1024x1024", c["t2i_recommended"]!["1:1"]!.ToString());
        Assert.Equal(1024, (int)c["edit_recommended_long_side"]!);
        Assert.True((bool)c["edit_models"]![0]!["chosen"]!);
    }
}

public class AgentConfigTests
{
    const string Url = "http://192.0.2.27:7870/mcp";
    const string Key = "arq_K";

    [Fact]
    public void ClaudeCode() =>
        Assert.Equal("claude mcp add --transport http arq-ui http://192.0.2.27:7870/mcp --header \"Authorization: Bearer arq_K\"", AgentConfig.ClaudeCode(Url, Key));

    [Fact]
    public void JsonMcpServers()
    {
        var o = JsonNode.Parse(AgentConfig.Json(Url, Key))!;
        var s = o["mcpServers"]!["arq-ui"]!;
        Assert.Equal("http", s["type"]!.ToString());
        Assert.Equal(Url, s["url"]!.ToString());
        Assert.Equal("Bearer arq_K", s["headers"]!["Authorization"]!.ToString());
    }

    [Fact]
    public void CodexToml()
    {
        var lines = AgentConfig.Codex(Url, Key).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("[mcp_servers.arq-ui]", lines[0]);
        Assert.Contains("url = \"http://192.0.2.27:7870/mcp\"", lines);
        Assert.Contains("http_headers = { \"Authorization\" = \"Bearer arq_K\" }", lines);
        Assert.Contains("tool_timeout_sec = 1800", lines);
    }

    [Fact]
    public void McpUrl() => Assert.Equal(Url, AgentConfig.McpUrl("192.0.2.27", 7870));
}

public class McpTests
{
    static McpHandler Handler(TempDir t, out FakeBackend backend)
    {
        backend = new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path)));
        return new McpHandler(backend);
    }

    [Fact]
    public async Task InitializeAndListTools()
    {
        using var t = new TempDir();
        var h = Handler(t, out _);
        var init = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"x","version":"1"}}}"""), default);
        Assert.Equal("2025-06-18", init!["result"]!["protocolVersion"]!.ToString());
        Assert.NotNull(init["result"]!["capabilities"]!["tools"]);
        Assert.Equal("arq-ui", init["result"]!["serverInfo"]!["name"]!.ToString());
        var newer = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2099-01-01"}}"""), default);
        Assert.Equal(McpHandler.LatestProtocol, newer!["result"]!["protocolVersion"]!.ToString());
        Assert.Null(await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), default));
        var tools = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""), default);
        var names = tools!["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.ToString()).ToList();
        Assert.Equal(["generate_image", "edit_image", "generate_video", "list_models"], names);
        foreach (var tool in tools["result"]!["tools"]!.AsArray())
        {
            Assert.Equal("object", tool!["inputSchema"]!["type"]!.ToString());
            Assert.Matches("^[A-Za-z]", tool["description"]!.ToString());
        }
        var unknown = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":4,"method":"resources/list"}"""), default);
        Assert.Equal(-32601, (int)unknown!["error"]!["code"]!);
        var ping = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":"p","method":"ping"}"""), default);
        Assert.Equal("p", ping!["id"]!.ToString());
    }

    [Fact]
    public async Task GenerateReturnsImagesAndPaths()
    {
        using var t = new TempDir();
        var h = Handler(t, out var backend);
        var r = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"generate_image","arguments":{"prompt":"a fox","seed":42,"count":2,"loras":[{"name":"qwen_style_lora.safetensors","weight":0.8}]}}}"""), default);
        var result = r!["result"]!;
        Assert.False((bool)result["isError"]!);
        var content = result["content"]!.AsArray();
        Assert.Equal(["image", "image", "text"], content.Select(c => c!["type"]!.ToString()));
        Assert.Equal("image/jpeg", content[0]!["mimeType"]!.ToString());
        Assert.Contains("seed 43", content[2]!["text"]!.ToString());
        Assert.Equal(Mode.T2I, backend.Requests.Single().Mode);
        Assert.Equal(0.8, backend.Requests.Single().Loras.Single().Weight);
    }

    [Fact]
    public async Task ToolErrorsAreResultsNotProtocolErrors()
    {
        using var t = new TempDir();
        var h = Handler(t, out _);
        var r = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"edit_image","arguments":{"prompt":"x"}}}"""), default);
        Assert.True((bool)r!["result"]!["isError"]!);
        Assert.Contains("image", r["result"]!["content"]![0]!["text"]!.ToString());
        var list = await h.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"list_models","arguments":{}}}"""), default);
        Assert.Contains("qwen_style_lora.safetensors", list!["result"]!["content"]![0]!["text"]!.ToString());
    }
}

/// <summary>The real HTTP server (Kestrel) on a local port, as ArQ UI opens it.</summary>
public class ApiHostTests
{
    [Fact]
    public async Task ApiAndMcpOverHttp()
    {
        using var t = new TempDir();
        var backend = new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path)));
        await using var host = new ApiHost();
        var port = Net.FreePort();
        await host.StartAsync(port, lan: false, () => "arq_test", backend);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

        var models = JsonNode.Parse(await http.GetStringAsync("api/v1/models"))!;
        Assert.Single(models["t2i_models"]!.AsArray());

        var res = await http.PostAsync("api/v1/generate", Net.Json("""{"mode": "t2i", "prompt": "a fox", "seed": 3}"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
        Assert.Equal(3, (long)body["images"]![0]!["seed"]!);
        Assert.Equal("AQID", body["images"]![0]!["png_base64"]!.ToString());

        var bad = await http.PostAsync("api/v1/generate", Net.Json("""{"mode": "t2i"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var init = await http.PostAsync("mcp", Net.Json("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}"""));
        Assert.Equal(HttpStatusCode.OK, init.StatusCode);
        Assert.Equal("application/json", init.Content.Headers.ContentType!.MediaType);
        var note = await http.PostAsync("mcp", Net.Json("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Equal(HttpStatusCode.Accepted, note.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.GetAsync("mcp")).StatusCode);

        // a web page (Origin) is refused without the key
        var req = new HttpRequestMessage(HttpMethod.Post, "api/v1/generate") { Content = Net.Json("""{"mode": "t2i", "prompt": "x"}""") };
        req.Headers.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(req)).StatusCode);

        await host.StopAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync("api/v1/models"));
    }

    /// <summary>Opened on the LAN, a request to the PC's LAN address comes from a non-loopback address and needs the key.</summary>
    [Fact]
    public async Task LanNeedsTheKey()
    {
        var lan = AgentConfig.LanAddresses().FirstOrDefault();
        if (lan == null)
            return; // no network here
        using var t = new TempDir();
        var backend = new FakeBackend(ModelScanner.Scan(FakeModels.StabilityMatrix(t.Path)));
        await using var host = new ApiHost();
        var port = Net.FreePort();
        await host.StartAsync(port, lan: true, () => "arq_lan", backend);
        using var http = new HttpClient { BaseAddress = new Uri($"http://{lan}:{port}/") };
        var no = await http.PostAsync("api/v1/generate", Net.Json("""{"mode": "t2i", "prompt": "x"}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, no.StatusCode);
        var wrong = new HttpRequestMessage(HttpMethod.Post, "mcp") { Content = Net.Json("""{"jsonrpc":"2.0","id":1,"method":"ping"}""") };
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "nope");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(wrong)).StatusCode);
        var ok = new HttpRequestMessage(HttpMethod.Post, "api/v1/generate") { Content = Net.Json("""{"mode": "t2i", "prompt": "x"}""") };
        ok.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "arq_lan");
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(ok)).StatusCode);
        // and from this PC no key is needed
        using var local = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        Assert.Equal(HttpStatusCode.OK, (await local.GetAsync("api/v1/models")).StatusCode);
    }
}

/// <summary>A fake sd-server (the routes ArQ UI uses) for the generator.</summary>
sealed class FakeSdServer : IAsyncDisposable
{
    readonly WebApplication app;
    public int Port { get; }
    public List<JsonObject> Bodies { get; } = [];
    public List<string> Cancelled { get; } = [];
    public bool Hang { get; set; }
    public string? FailWith { get; set; }
    int next;
    readonly Dictionary<string, int> polls = [];
    readonly HashSet<string> videos = [];

    /// <summary>What a video job gives; set the type to one that is not a video to act like an older sd-server.</summary>
    public string VideoType { get; set; } = "video/mp4";
    public static readonly byte[] Mp4 = [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p'];

    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAIAAAA7ljmRAAAAEklEQVR4nGP8z4AATEhsPBwAM9EBBRbIa6wAAAAASUVORK5CYII=");

    public FakeSdServer()
    {
        Port = Net.FreePort();
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls($"http://127.0.0.1:{Port}");
        app = b.Build();
        app.MapGet("/sdcpp/v1/dgl/templates", () => Results.Text("[]", "application/json"));
        app.MapPost("/arq/v1/workflow", async (HttpContext ctx) =>
        {
            var body = (await JsonNode.ParseAsync(ctx.Request.Body))!.AsObject();
            lock (Bodies)
                Bodies.Add(body);
            if (body["workflow"]!["10"]!["inputs"]!["text"]!.ToString() == "REJECT")
                return Results.Text("""{"error":"bad workflow","problems":[{"node":"1","class_type":"UNETLoader","title":"","reason":"file not found"}]}""", "application/json", null, 400);
            var id = "job_" + Interlocked.Increment(ref next);
            if (body["workflow"]!["30"]?["class_type"]?.ToString() == "SaveVideo")
                lock (polls)
                    videos.Add(id);
            return Results.Text($$"""{"id":"{{id}}","status":"queued","poll_url":"/sdcpp/v1/jobs/{{id}}"}""", "application/json", null, 202);
        });
        app.MapGet("/sdcpp/v1/jobs/{id}", (string id) =>
        {
            int n;
            lock (polls)
                n = polls[id] = polls.GetValueOrDefault(id) + 1;
            if (Cancelled.Contains(id))
                return Results.Text($$$"""{"id":"{{{id}}}","status":"cancelled","progress":{"stage":"sampling","completed":1,"total":8,"unit":"steps"}}""", "application/json");
            if (FailWith != null)
                return Results.Text($$$"""{"id":"{{{id}}}","status":"failed","error":{"code":"failed","message":"{{{FailWith}}}"},"progress":{"stage":"sampling"}}""", "application/json");
            if (Hang || n < 3)
                return Results.Text($$$"""{"id":"{{{id}}}","status":"generating","progress":{"stage":"sampling","completed":{{{Math.Min(n, 7)}}},"total":8,"unit":"steps"}}""", "application/json");
            var b64 = Convert.ToBase64String(Png);
            if (videos.Contains(id))
                return Results.Text($$$"""{"id":"{{{id}}}","status":"completed","progress":{"stage":"encoding"},"result":{"media":[{"name":"poster","mime_type":"image/png","b64_json":"{{{b64}}}"},{"name":"video","mime_type":"{{{VideoType}}}","b64_json":"{{{Convert.ToBase64String(Mp4)}}}"}]}}""", "application/json");
            return Results.Text($$$"""{"id":"{{{id}}}","status":"completed","progress":{"stage":"encoding"},"result":{"media":[{"b64_json":"{{{b64}}}"}]}}""", "application/json");
        });
        app.MapPost("/sdcpp/v1/jobs/{id}/cancel", (string id) =>
        {
            lock (Cancelled)
                Cancelled.Add(id);
            return Results.Text("""{"cancel_requested":true}""", "application/json");
        });
        app.StartAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

public class GeneratorTests
{
    static GenerationRequest T2I(int count, long? seed, string prompt = "a fox") => new()
    {
        Mode = Mode.T2I, Prompt = prompt, Steps = 8, Count = count, Seed = seed, Width = 1024, Height = 1024,
        Model = "qwen_image_2512_fp8_e4m3fn.safetensors", TextEncoder = "qwen_2.5_vl_7b_fp8_scaled.safetensors", Vae = "qwen_image_vae.safetensors",
    };

    [Fact]
    public void SeedsAndNames()
    {
        Assert.Equal([42L, 43L, 44L], Generator.Seeds(42, 3));
        var r = Generator.Seeds(null, 2, new Random(1));
        Assert.Equal(r[0] + 1, r[1]);
        Assert.InRange(r[0], 0, Generator.MaxRandomSeed);
        Assert.Equal("ArQ_20261223-213005_edit_seed42_steps8_1024x768.png",
            Generator.FileName(Mode.Edit, 42, 8, 1024, 768, new DateTime(2026, 12, 23, 21, 30, 5)));
        Assert.Equal("ArQ_20261223-213005_t2i_seed42_steps25_fast_1024x1024.png",
            Generator.FileName(Mode.T2I, 42, 25, 1024, 1024, new DateTime(2026, 12, 23, 21, 30, 5), fast: true));
        using var t = new TempDir();
        File.WriteAllBytes(Path.Combine(t.Path, "a.png"), []);
        Assert.Equal(Path.Combine(t.Path, "a_2.png"), Generator.UniquePath(t.Path, "a.png"));
    }

    [Fact]
    public async Task TwoImagesWithTheirOwnSeeds()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var seen = new List<GenerationProgress>();
        var images = await gen.RunAsync(T2I(2, 100), t.Path, new SyncProgress<GenerationProgress>(p => { lock (seen) seen.Add(p); }), null, default);
        Assert.Equal([100L, 101L], images.Select(i => i.Seed));
        Assert.Equal(2, server.Bodies.Count);
        Assert.Equal(100, server.Bodies[0]["workflow"]!["8"]!["inputs"]!["seed"]!.GetValue<long>());
        Assert.Equal(101, server.Bodies[1]["workflow"]!["8"]!["inputs"]!["seed"]!.GetValue<long>());
        foreach (var i in images)
        {
            Assert.True(File.Exists(i.Path));
            // the name has the size of the image itself (the fake server sends a 4 × 3 PNG)
            Assert.Matches(@"ArQ_\d{8}-\d{6}_t2i_seed10[01]_steps8_4x3(_\d)?\.png$", Path.GetFileName(i.Path));
            Assert.Equal((4, 3), (i.Width, i.Height));
            Assert.Equal(FakeSdServer.Png, File.ReadAllBytes(i.Path));
            // what the image was made from, for the tooltip and the image window
            Assert.Equal(Mode.T2I, i.Mode);
            Assert.Equal("a fox", i.Prompt);
            Assert.Null(i.SourceImage);
            Assert.Equal("", i.SourcePath);
            Assert.True(i.Elapsed > TimeSpan.Zero);
        }
        Assert.Contains(seen, p => p.Index == 2 && p.Job.Stage == "sampling" && p.Job.Total == 8);
    }

    /// <summary>The engine is made ready at a request's turn: never while the request before it still runs, so switching the
    /// runtime (which stops the sd-server) cannot take the server away from a running job.</summary>
    [Fact]
    public async Task TheEngineIsSwitchedBetweenRequests()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var log = new List<string>();
        var gen = new Generator((r, _) =>
        {
            lock (log)
                log.Add("ready " + r.Prompt);
            return Task.FromResult(SdServerClient.ForPort(server.Port));
        });
        void Done(GeneratedImage i)
        {
            lock (log)
                log.Add("done " + i.Prompt);
        }
        await Task.WhenAll(gen.RunAsync(T2I(1, 1, prompt: "a"), t.Path, null, Done, default), gen.RunAsync(T2I(1, 2, prompt: "b"), t.Path, null, Done, default));
        Assert.Equal(["ready a", "done a", "ready b", "done b"], log);
    }

    [Fact]
    public async Task StopCancelsTheJobOnTheServer()
    {
        await using var server = new FakeSdServer { Hang = true };
        using var t = new TempDir();
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        using var cts = new CancellationTokenSource();
        var run = gen.RunAsync(T2I(3, 1), t.Path, new SyncProgress<GenerationProgress>(p =>
        {
            if (p.Job.Stage == "sampling")
                cts.Cancel();
        }), null, cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(["job_1"], server.Cancelled);
        Assert.Single(server.Bodies);
        Assert.Empty(Directory.GetFiles(t.Path));
    }

    [Fact]
    public async Task OutOfDeviceMemoryIsReported()
    {
        await using var server = new FakeSdServer { FailWith = "UR_RESULT_ERROR_OUT_OF_DEVICE_MEMORY" };
        using var t = new TempDir();
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var e = await Assert.ThrowsAsync<EngineException>(() => gen.RunAsync(T2I(1, 1), t.Path, null, null, default));
        Assert.True(e.OutOfDeviceMemory);
    }

    [Fact]
    public async Task RejectedWorkflowNamesTheNode()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var e = await Assert.ThrowsAsync<WorkflowRejectedException>(() => gen.RunAsync(T2I(1, 1, prompt: "REJECT"), t.Path, null, null, default));
        Assert.Contains("UNETLoader", e.Problems.Single());
        Assert.True(await SdServerClient.ForPort(server.Port).IsAliveAsync());
        Assert.False(await SdServerClient.ForPort(Net.FreePort()).IsAliveAsync());
    }

    [Fact]
    public async Task TheQueueRunsOneAtATime()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var a = gen.RunAsync(T2I(1, 1), t.Path, null, null, default);
        var waiting = false;
        var b = gen.RunAsync(T2I(1, 2), t.Path, new SyncProgress<GenerationProgress>(p => waiting |= p.Waiting), null, default);
        await Task.WhenAll(a, b);
        Assert.True(waiting);
        Assert.Equal(2, server.Bodies.Count);
    }
}
