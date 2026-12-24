using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

/// <summary>Where a job is: the stage and, while sampling, the step.</summary>
public sealed record JobProgress(string Status, string Stage, int? Completed, int? Total, string? Unit, long StageElapsedMs = 0);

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
        return new JobProgress(job["status"]?.ToString() ?? "", p?["stage"]?.ToString() ?? "", Int("completed"), Int("total"), p?["unit"]?.ToString(), elapsed);
    }

    /// <summary>Runs one workflow to the end and returns the PNG. Cancelling the token cancels the job on the server.</summary>
    public async Task<byte[]> RunAsync(JsonObject body, IProgress<JobProgress>? progress, CancellationToken ct, TimeSpan? poll = null)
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
                    var media = st["result"]?["media"] as JsonArray;
                    var b64 = media?.OfType<JsonObject>().Select(m => m["b64_json"]?.ToString()).FirstOrDefault(s => !string.IsNullOrEmpty(s));
                    if (b64 == null)
                        throw new EngineException("sd-server returned no image");
                    return Convert.FromBase64String(b64);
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
