using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

/// <summary>GitHub on a loopback port: the newest release and its files. It counts what it is asked.</summary>
sealed class FakeGitHub : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly Dictionary<string, (int Status, byte[] Body, int Send)> pages = [];

    public List<string> Asked { get; } = [];
    public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
    public byte[] Zip { get; private set; } = [];

    /// <summary>Waits before the last half of a zip is sent, to have time to cancel.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public FakeGitHub()
    {
        listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                    _ = AnswerAsync(await listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
            }
        });
    }

    async Task AnswerAsync(TcpClient client)
    {
        using var c = client;
        try
        {
            var stream = c.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var first = await reader.ReadLineAsync() ?? "";
            var lines = new List<string>();
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
                lines.Add(line);
            var path = first.Split(' ')[1];
            lock (Asked)
                Asked.Add(path + " | " + string.Join(" | ", lines.Order(StringComparer.Ordinal)));
            var (status, body, send) = pages.TryGetValue(path, out var page) ? page : (404, "{}"u8.ToArray(), 2);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            await stream.WriteAsync(body.AsMemory(0, send / 2));
            if (Hold != null && path.EndsWith(".zip", StringComparison.Ordinal))
                await Hold.Task;
            await stream.WriteAsync(body.AsMemory(send / 2, send - send / 2));
        }
        catch (Exception e) when (e is IOException or SocketException)
        {
        }
    }

    public void Page(string path, string body, int status = 200) => Page(path, Encoding.UTF8.GetBytes(body), status);

    public void Page(string path, byte[] body, int status = 200, int? send = null) => pages[path] = (status, body, send ?? body.Length);

    /// <summary>A release whose zip has these files in its top folder.</summary>
    public void Release(string version, Dictionary<string, string>? files = null, string? sha = null, int? send = null, bool withSha = true, string? digest = null, string top = "ArQ-UI")
    {
        var name = $"ArQ-UI-v{version}-windows-x64";
        Zip = MakeZip((files ?? Install.Files(version)).ToDictionary(f => top + "/" + f.Key, f => f.Value));
        var real = Convert.ToHexString(SHA256.HashData(Zip)).ToLowerInvariant();
        var assets = new List<object> { new { name = name + ".zip", size = Zip.Length, state = "uploaded", digest = "sha256:" + (digest ?? sha ?? real) } };
        if (withSha)
            assets.Add(new { name = name + ".zip.sha256", size = 96, state = "uploaded", digest = (string?)null });
        Page("/latest", JsonSerializer.Serialize(new { tag_name = "v" + version, assets }));
        Page($"/dl/v{version}/{name}.zip", Zip, send: send);
        Page($"/dl/v{version}/{name}.zip.sha256", $"{sha ?? real}  {name}.zip\n");
    }

    public static byte[] MakeZip(Dictionary<string, string> files)
    {
        var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.NoCompression).Open());
                w.Write(text);
            }
        return data.ToArray();
    }

    public UpdateClient Client() => new(null, Url + "/latest", Url + "/dl", TimeSpan.FromSeconds(10));

    public void Dispose() => listener.Dispose();
}

/// <summary>A folder with ArQ UI in it, as unzipped, and things of the user next to it.</summary>
static class Install
{
    public static Dictionary<string, string> Files(string version) => new()
    {
        ["ArQ-UI.exe"] = "exe " + version,
        ["README.txt"] = "readme " + version,
        ["engine/sd-server.exe"] = "server " + version,
        ["engine/dnnl.dll"] = "dnnl " + version,
        ["licenses/new-" + version + ".txt"] = "license " + version,
        ["filler.bin"] = new string('x', 300_000),
    };

    public static readonly Dictionary<string, string> Mine = new()
    {
        ["notes.txt"] = "mine",
        ["images/a_2.png"] = "my image",
        ["engine/notes.txt"] = "mine too",
        ["data/settings.json"] = "my settings",
        ["data/sd-server.log"] = "my log",
    };

    public static UpdateFolder Make(string dir, string version)
    {
        foreach (var (name, text) in Files(version).Concat(Mine))
            Write(dir, name, text);
        return new UpdateFolder(dir);
    }

    public static void Write(string dir, string name, string text)
    {
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Every file outside .arq-update.</summary>
    public static SortedDictionary<string, string> Read(string dir) => new(Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => !f.StartsWith(UpdateFolder.Name + "/"))
        .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(dir, f))), StringComparer.Ordinal);

    /// <summary>The version before stays, or the new one with what the zip does not have.</summary>
    public static void AssertIs(string dir, string version, string? before = null)
    {
        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var files in new[] { before == null ? [] : Files(before), Files(version), Mine })
            foreach (var (k, v) in files)
                expected[k] = v;
        Assert.Equal(expected, Read(dir));
    }
}
