using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArQ.UI.Core;

/// <summary>The settings to paste into agent apps (checked against their docs, 2026-12):
/// Claude Code `claude mcp add --transport http NAME URL --header "Authorization: Bearer KEY"`,
/// the JSON `mcpServers` form with "type": "http", and Codex `[mcp_servers.NAME]` with url and http_headers.</summary>
public static class AgentConfig
{
    public const string ServerName = "arq-ui";

    /// <summary>A long generation is minutes; Codex stops waiting for a tool after 60 s by default.</summary>
    public const int CodexToolTimeoutSec = 1800;

    public static string McpUrl(string host, int port) => $"http://{host}:{port}/mcp";

    public static string ClaudeCode(string url, string key) =>
        $"claude mcp add --transport http {ServerName} {url} --header \"Authorization: Bearer {key}\"";

    public static string Json(string url, string key)
    {
        var o = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerName] = new JsonObject
                {
                    ["type"] = "http",
                    ["url"] = url,
                    ["headers"] = new JsonObject { ["Authorization"] = $"Bearer {key}" },
                },
            },
        };
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string Codex(string url, string key) =>
        $"[mcp_servers.{ServerName}]\n" +
        $"url = \"{url}\"\n" +
        $"http_headers = {{ \"Authorization\" = \"Bearer {key}\" }}\n" +
        $"startup_timeout_sec = 20\n" +
        $"tool_timeout_sec = {CodexToolTimeoutSec}\n";

    /// <summary>The IPv4 addresses other PCs on the LAN can use (up, not loopback; ones with a gateway first).</summary>
    public static List<string> LanAddresses()
    {
        var withGateway = new List<string>();
        var others = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var props = nic.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a.Address))
                        continue;
                    var s = a.Address.ToString();
                    if (s.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;
                    (hasGateway ? withGateway : others).Add(s);
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return withGateway.Concat(others).Distinct().ToList();
    }
}
