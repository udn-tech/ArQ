using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace ArQ.UI.Core;

/// <summary>The HTTP API (/api/v1/…) and the MCP endpoint (/mcp) of ArQ UI. Opened and closed with the app.</summary>
public sealed class ApiHost : IAsyncDisposable
{
    WebApplication? app;

    public bool Running => app != null;
    public int Port { get; private set; }

    /// <summary>Starts listening. lan: on every address (other PCs need the key); otherwise 127.0.0.1 only.</summary>
    public async Task StartAsync(int port, bool lan, Func<string> key, IArqBackend backend)
    {
        await StopAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = 128L * 1024 * 1024;
            k.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(30);
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
            if (lan)
                k.ListenAnyIP(port, o => o.Protocols = HttpProtocols.Http1);
            else
                k.Listen(IPAddress.Loopback, port, o => o.Protocols = HttpProtocols.Http1);
        });
        var web = builder.Build();
        Map(web, key, backend);
        await web.StartAsync();
        app = web;
        Port = port;
    }

    public async Task StopAsync()
    {
        var a = app;
        app = null;
        if (a != null)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await a.StopAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            await a.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    static IResult Json(JsonNode node, int status = 200) =>
        Results.Text(node.ToJsonString(WorkflowBuilder.Pretty), "application/json", System.Text.Encoding.UTF8, status);

    static IResult Problem(string message, int status) => Json(new JsonObject { ["error"] = message }, status);

    static async Task<JsonNode?> ReadJson(HttpRequest req)
    {
        try
        {
            return await JsonNode.ParseAsync(req.Body);
        }
        catch (JsonException)
        {
            throw new ApiException("the body must be JSON");
        }
    }

    /// <summary>The routes. Public for the tests (they run the same app on a loopback port).</summary>
    public static void Map(WebApplication web, Func<string> key, IArqBackend backend)
    {
        var mcp = new McpHandler(backend);
        web.Use(async (ctx, next) =>
        {
            var status = ApiAuth.Check(ctx.Connection.RemoteIpAddress, ctx.Request.Headers.Authorization, ctx.Request.Headers.Origin, key());
            if (status != null)
            {
                ctx.Response.StatusCode = status.Value;
                if (status == 401)
                    ctx.Response.Headers.WWWAuthenticate = "Bearer";
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(status == 401
                    ? "{\"error\": \"a key is needed from other PCs: Authorization: Bearer <key shown in ArQ UI>\"}"
                    : "{\"error\": \"requests from web pages need the key\"}");
                return;
            }
            await next(ctx);
        });

        web.MapGet("/", () => Results.Text($"ArQ UI {AppVersion.Version}: POST /api/v1/generate, GET /api/v1/models, MCP at /mcp\n"));
        web.MapGet("/api/v1/models", () => Json(ApiRequests.Catalog(backend.Context())));
        web.MapPost("/api/v1/generate", async (HttpContext ctx) =>
        {
            try
            {
                if (await ReadJson(ctx.Request) is not JsonObject body)
                    throw new ApiException("the body must be a JSON object");
                var mode = ApiRequests.ParseMode(body["mode"]?.ToString());
                var request = ApiRequests.Parse(body, mode, backend.Context(), backend.Turn);
                var images = await backend.GenerateAsync(request, ctx.RequestAborted);
                return Json(mode == Mode.Video ? ApiRequests.VideoResult(images) : ApiRequests.Result(images, withPng: true));
            }
            catch (ApiException e)
            {
                return Problem(e.Message, e.Status);
            }
            catch (WorkflowRejectedException e)
            {
                return Json(new JsonObject { ["error"] = e.Message, ["problems"] = new JsonArray(e.Problems.Select(p => (JsonNode)JsonValue.Create(p)).ToArray()) }, 422);
            }
            catch (EngineException e)
            {
                return Json(new JsonObject { ["error"] = e.Message, ["out_of_device_memory"] = e.OutOfDeviceMemory }, 500);
            }
            catch (OperationCanceledException)
            {
                return Problem("cancelled", 499);
            }
        });

        web.MapGet("/mcp", () => Results.StatusCode(405));
        web.MapDelete("/mcp", () => Results.StatusCode(405));
        web.MapPost("/mcp", async (HttpContext ctx) =>
        {
            JsonNode? body;
            try
            {
                body = await ReadJson(ctx.Request);
            }
            catch (ApiException)
            {
                return Json(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "Parse error" } }, 400);
            }
            if (body is JsonArray batch)
            {
                var replies = new JsonArray();
                foreach (var item in batch)
                    if (await mcp.HandleAsync(item, ctx.RequestAborted) is { } r)
                        replies.Add(r);
                return replies.Count == 0 ? Results.StatusCode(202) : Json(replies);
            }
            var reply = await mcp.HandleAsync(body, ctx.RequestAborted);
            return reply == null ? Results.StatusCode(202) : Json(reply);
        });
    }
}
