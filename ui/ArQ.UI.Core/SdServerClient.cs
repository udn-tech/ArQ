using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

/// <summary>Where a job is: the stage and, while sampling, the step.</summary>
/// <param name="Pass">Which of the job's samplings it is, from 0 (a 14B video has two: high noise and low noise).</param>
public sealed record JobProgress(string Status, string Stage, int? Completed, int? Total, string? Unit, long StageElapsedMs = 0, int Pass = 0);

/// <summary>What a job made: an image, or a video with its first frame as a PNG.</summary>
public sealed record JobMedia(byte[] Data, string MimeType, byte[]? Poster, WeightsPick? Weights)
{
    public void Deconstruct(out byte[] data, out WeightsPick? weights) => (data, weights) = (Data, Weights);

    /// <summary>"media" in the result of a job; null when there is none.</summary>
    public static JobMedia? Read(JsonNode? result)
    {
        var all = (result?["media"] as JsonArray)?.OfType<JsonObject>().Where(m => !string.IsNullOrEmpty(m["b64_json"]?.ToString())).ToList() ?? [];
        static string Mime(JsonObject m) => m["mime_type"]?.ToString() ?? "image/png";
        static byte[] Bytes(JsonObject m) => Convert.FromBase64String(m["b64_json"]!.ToString());
        if (all.Count == 0)
            return null;
        var main = all.FirstOrDefault(m => Mime(m).StartsWith("video/", StringComparison.Ordinal)) ?? all[0];
        var poster = all.FirstOrDefault(m => m != main && Mime(m).StartsWith("image/", StringComparison.Ordinal));
        return new JobMedia(Bytes(main), Mime(main), poster == null ? null : Bytes(poster), WeightsPick.Read(result));
    }
}

/// <summary>The precision sd-server held the weights of a job in, and why.</summary>
/// <param name="Asked">What the request asked for, one of <see cref="Precisions.All"/>.</param>
/// <param name="Packed">Held smaller than BF16 and multiplied as BF16.</param>
/// <param name="Bits">What most of the weights were held in: 16, 8, 4...</param>
/// <param name="Reason">asked, enough_memory or memory_short (auto), or already_small (the file has little to make smaller).</param>
/// <param name="NeedGiB">The weights every step uses, without packing them.</param>
/// <param name="HeldGiB">The same as they were held.</param>
/// <param name="RoomGiB">The main memory there was for them.</param>
public sealed record WeightsPick(string Asked, bool Packed, int Bits, string Reason, double NeedGiB, double HeldGiB, double RoomGiB)
{
    /// <summary>"weights" in the result of a job; null when it is not there (an older sd-server).</summary>
    public static WeightsPick? Read(JsonNode? result)
    {
        if (result is not JsonObject r || r["weights"] is not JsonObject w)
            return null;
        double Number(string k) => w[k] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture) : 0;
        return new WeightsPick(w["asked"]?.ToString() ?? "", w["held"]?.ToString() is { } held && held != "file", (int)Number("bits"),
            w["reason"]?.ToString() ?? "", Number("need_gib"), Number("held_gib"), Number("room_gib"));
    }

    public JsonObject ToJson() => new()
    {
        ["asked"] = Asked, ["held"] = Packed ? $"{Bits}bit" : "file", ["bits"] = Bits, ["reason"] = Reason,
        ["need_gib"] = NeedGiB, ["held_gib"] = HeldGiB, ["room_gib"] = RoomGiB,
    };

    /// <summary>The words for the window: {0} bits, {1} GB a step uses unpacked, {2} GB as held, {3} GB of room.</summary>
    public string WordKey => Reason switch
    {
        "memory_short" => "weightsShort",
        "enough_memory" => "weightsEnough",
        "already_small" => "weightsSmall",
        _ => Packed ? "weightsPacked" : "weightsFull",
    };
}

public class EngineException(string message, bool outOfDeviceMemory = false) : Exception(message)
{
    public bool OutOfDeviceMemory { get; } = outOfDeviceMemory;
}

/// <summary>sd-server refused the workflow before running it (a missing model, an unknown node...).</summary>
public sealed class WorkflowRejectedException(string message, IReadOnlyList<string> problems) : EngineException(message)
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Talks to sd-server: POST /arq/v1/workflow, poll /sdcpp/v1/jobs/{id}, cancel.</summary>
public sealed class SdServerClient(HttpClient http, Uri baseUri)
{
    public Uri BaseUri { get; } = baseUri;

    public static SdServerClient ForPort(int port, HttpClient? http = null) =>
        new(http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, new Uri($"http://127.0.0.1:{port}/"));

    /// <summary>Is an ArQ sd-server answering? (the workflow route is ArQ's; the templates route answers GET)</summary>
    public async Task<bool> IsAliveAsync(CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var res = await http.GetAsync(new Uri(BaseUri, "sdcpp/v1/dgl/templates"), cts.Token);
            return res.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
                throw;
            return false;
        }
    }

    public async Task<JsonObject> SubmitAsync(JsonObject body, CancellationToken ct)
    {
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await http.PostAsync(new Uri(BaseUri, "arq/v1/workflow"), content, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonObject? json = null;
        try
        {
            json = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
        }
        if (res.StatusCode == HttpStatusCode.BadRequest)
        {
            var problems = new List<string>();
            if (json?["problems"] is JsonArray arr)
                foreach (var p in arr.OfType<JsonObject>())
                    problems.Add($"{p["class_type"]} {p["title"]}: {p["reason"]}".Trim());
            throw new WorkflowRejectedException(json?["error"]?.ToString() ?? text, problems);
        }
        if (!res.IsSuccessStatusCode || json == null)
            throw new EngineException($"sd-server: HTTP {(int)res.StatusCode} {text}", EngineLaunch.IsOutOfDeviceMemory(text));
        return json;
    }

    public async Task<JsonObject> PollAsync(string id, CancellationToken ct)
    {
        var text = await http.GetStringAsync(new Uri(BaseUri, $"sdcpp/v1/jobs/{Uri.EscapeDataString(id)}"), ct);
        return JsonNode.Parse(text) as JsonObject ?? throw new EngineException("sd-server: bad job status");
    }

    public async Task CancelAsync(string id)
    {
        try
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var _ = await http.PostAsync(new Uri(BaseUri, $"sdcpp/v1/jobs/{Uri.EscapeDataString(id)}/cancel"), content, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }
    }

    public static JobProgress ReadProgress(JsonObject job)
    {
        var p = job["progress"] as JsonObject;
        int? Int(string k) => p?[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        long elapsed = p?["stage_elapsed_ms"] is JsonValue e && e.TryGetValue<long>(out var ms) ? ms : 0;
        return new JobProgress(job["status"]?.ToString() ?? "", p?["stage"]?.ToString() ?? "", Int("completed"), Int("total"), p?["unit"]?.ToString(), elapsed, Int("sample_pass") ?? 0);
    }

    /// <summary>Runs one workflow to the end and returns the PNG (or the video), and how the weights were held when the request left that
    /// to sd-server. Cancelling the token cancels the job on the server.</summary>
    public async Task<JobMedia> RunAsync(JsonObject body, IProgress<JobProgress>? progress, CancellationToken ct, TimeSpan? poll = null)
    {
        var job = await SubmitAsync(body, ct);
        var id = job["id"]?.ToString() ?? throw new EngineException("sd-server: no job id");
        var wait = poll ?? TimeSpan.FromMilliseconds(500);
        var cancelSent = false;
        JobProgress? last = null;
        while (true)
        {
            if (ct.IsCancellationRequested && !cancelSent)
            {
                await CancelAsync(id);
                cancelSent = true;
            }
            JsonObject st;
            try
            {
                st = await PollAsync(id, CancellationToken.None);
            }
            catch (HttpRequestException e)
            {
                throw new EngineException("sd-server stopped answering: " + e.Message);
            }
            var pr = ReadProgress(st);
            if (pr != last)
            {
                progress?.Report(pr);
                last = pr;
            }
            switch (pr.Status)
            {
                case "completed":
                    return JobMedia.Read(st["result"]) ?? throw new EngineException("sd-server returned no image");
                case "cancelled":
                    throw new OperationCanceledException(ct.IsCancellationRequested ? ct : CancellationToken.None);
                case "failed":
                    var err = st["error"]?.ToJsonString() ?? "";
                    var msg = st["error"]?["message"]?.ToString() ?? err;
                    throw new EngineException(msg, EngineLaunch.IsOutOfDeviceMemory(err));
            }
            try
            {
                await Task.Delay(wait, cancelSent ? CancellationToken.None : ct);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public static HttpClient NewHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return h;
    }
}
