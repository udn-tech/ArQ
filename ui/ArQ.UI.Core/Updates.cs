using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArQ.UI.Core;

/// <summary>Why an update could not be checked or made. The window has the words of each under "updateProblem" + the name.</summary>
public enum UpdateProblem
{
    /// <summary>GitHub was not reached, or answered with an error.</summary>
    Network,
    /// <summary>GitHub asked to wait (too many questions from this address).</summary>
    Limited,
    /// <summary>The answer has no release, or is not what was asked for.</summary>
    BadAnswer,
    /// <summary>The release does not have the zip of ArQ UI and its .sha256.</summary>
    NoFiles,
    /// <summary>This ArQ UI does not run from the unzipped folder of a release.</summary>
    NotPacked,
    /// <summary>The folder of ArQ UI cannot be written.</summary>
    NotWritable,
    /// <summary>The download ended before all of it came.</summary>
    CutOff,
    /// <summary>The zip is not the one the .sha256 was made from.</summary>
    Sha256,
    BadZip,
    /// <summary>Writing the download or the unzipped files failed (a full disk...).</summary>
    Disk,
    /// <summary>ArQ UI or its sd-server did not end, so nothing was replaced.</summary>
    StillRunning,
    /// <summary>A file could not be replaced.</summary>
    Swap,
    /// <summary>The new version, or the program that replaces the files, did not start.</summary>
    Start,
}

public sealed class UpdateException(UpdateProblem problem, string detail = "", Exception? inner = null) : Exception($"{problem}: {detail}", inner)
{
    public UpdateProblem Problem { get; } = problem;
    public string Detail { get; } = detail;
}

/// <summary>The version of a release, compared as numbers (1.10.0 is newer than 1.9.0).</summary>
public sealed partial record ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    public static ReleaseVersion Current => Parse(AppVersion.Version)!;

    /// <summary>Reads "1.9.0" or "v1.9.0". Null for anything else (also "1.9" and "1.9.0-beta").</summary>
    public static ReleaseVersion? Parse(string? text)
    {
        var m = Form().Match(text ?? "");
        return m.Success && int.TryParse(m.Groups[1].Value, out var a) && int.TryParse(m.Groups[2].Value, out var b) && int.TryParse(m.Groups[3].Value, out var c)
            ? new ReleaseVersion(a, b, c) : null;
    }

    public int CompareTo(ReleaseVersion? other) =>
        other is null ? 1 : (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    [GeneratedRegex(@"\Av?([0-9]+)\.([0-9]+)\.([0-9]+)\z")]
    private static partial Regex Form();
}

/// <summary>The newest public release: its version and, when it has them, the size and the digest of the ArQ UI zip.</summary>
/// <param name="Bytes">The size of the zip; 0 when the zip or its .sha256 is missing.</param>
/// <param name="Digest">The sha256 GitHub itself worked out; empty when it did not say.</param>
public sealed record UpdateRelease(ReleaseVersion Version, long Bytes, string Digest)
{
    public string ZipName => $"ArQ-UI-v{Version}-windows-x64.zip";
    public bool HasFiles => Bytes > 0;

    /// <summary>Reads the answer of /releases/latest.</summary>
    public static UpdateRelease Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var version = ReleaseVersion.Parse(doc.RootElement.GetProperty("tag_name").GetString())
                ?? throw new UpdateException(UpdateProblem.BadAnswer, "tag_name");
            var release = new UpdateRelease(version, 0, "");
            var assets = doc.RootElement.GetProperty("assets").EnumerateArray()
                .Where(a => a.GetProperty("state").GetString() == "uploaded")
                .ToDictionary(a => a.GetProperty("name").GetString() ?? "");
            if (!assets.TryGetValue(release.ZipName, out var zip) || !assets.ContainsKey(release.ZipName + ".sha256"))
                return release;
            var digest = zip.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
            return release with
            {
                Bytes = zip.GetProperty("size").GetInt64(),
                Digest = digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest[7..].ToLowerInvariant() : "",
            };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new UpdateException(UpdateProblem.BadAnswer, e.Message, e);
        }
    }

    /// <summary>The hash for the zip in the text of its .sha256 file ("hash  name").</summary>
    public string ReadSha256(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == ZipName && parts[0].Length == 64 && parts[0].All(char.IsAsciiHexDigit))
                return parts[0].ToLowerInvariant();
        }
        throw new UpdateException(UpdateProblem.Sha256, ZipName + ".sha256");
    }
}

/// <summary>Asks GitHub for the newest release and downloads it. This is the only code that talks to GitHub, and it does so
/// only inside LatestAsync and DownloadAsync, which the two buttons call.</summary>
public sealed class UpdateClient(HttpMessageHandler? handler = null, string api = UpdateClient.Api, string downloads = UpdateClient.Downloads, TimeSpan? patience = null)
{
    public const string Api = "https://api.github.com/repos/udn-tech/ArQ/releases/latest";
    public const string Downloads = "https://github.com/udn-tech/ArQ/releases/download";

    // how long GitHub may stay silent (also in the middle of a download)
    readonly TimeSpan patience = patience ?? TimeSpan.FromSeconds(60);
    HttpClient? http;

    /// <summary>Made at the first question. It says it is ArQ UI and nothing about the PC or the version.</summary>
    HttpClient Http
    {
        get
        {
            if (http == null)
            {
                http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
                http.Timeout = Timeout.InfiniteTimeSpan;
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ArQ-UI");
            }
            return http;
        }
    }

    public async Task<UpdateRelease> LatestAsync(CancellationToken ct) =>
        UpdateRelease.Read(await TextAsync(api, "application/vnd.github+json", ct));

    /// <summary>Downloads the zip to path and checks it against the .sha256 (and against GitHub's own digest). A zip that
    /// does not match is deleted.</summary>
    public async Task DownloadAsync(UpdateRelease release, string path, IProgress<long>? progress, CancellationToken ct)
    {
        if (!release.HasFiles)
            throw new UpdateException(UpdateProblem.NoFiles, release.ZipName);
        var zip = $"{downloads}/v{release.Version}/{release.ZipName}";
        var expected = release.ReadSha256(await TextAsync(zip + ".sha256", null, ct));
        if (release.Digest.Length > 0 && release.Digest != expected)
            throw new UpdateException(UpdateProblem.Sha256, release.ZipName);
        try
        {
            var actual = await FileAsync(zip, release.Bytes, path, progress, ct);
            if (actual != expected)
                throw new UpdateException(UpdateProblem.Sha256, release.ZipName);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    async Task<string> FileAsync(string url, long bytes, string path, IProgress<long>? progress, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(patience);
        using var answer = await SendAsync(url, null, quiet.Token, ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 17];
        long done = 0;
        try
        {
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await using var body = await Reading(() => answer.Content.ReadAsStreamAsync(quiet.Token), ct);
            while (true)
            {
                quiet.CancelAfter(patience);
                var n = await Reading(() => body.ReadAsync(buffer, quiet.Token).AsTask(), ct);
                if (n == 0)
                    break;
                done += n;
                if (done > bytes)
                    throw new UpdateException(UpdateProblem.Sha256, $"more than {bytes} bytes");
                hash.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), ct);
                progress?.Report(done);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateProblem.Disk, e.Message, e);
        }
        if (done != bytes)
            throw new UpdateException(UpdateProblem.CutOff, $"{done} / {bytes}");
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>An error while reading the network is a download cut off; the disk has its own.</summary>
    static async Task<T> Reading<T>(Func<Task<T>> read, CancellationToken ct)
    {
        try
        {
            return await read();
        }
        catch (Exception e) when (e is IOException or HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateProblem.CutOff, e.Message, e);
        }
    }

    async Task<string> TextAsync(string url, string? accept, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(patience);
        using var answer = await SendAsync(url, accept, quiet.Token, ct);
        try
        {
            return await answer.Content.ReadAsStringAsync(quiet.Token);
        }
        catch (Exception e) when (e is IOException or HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateProblem.Network, e.Message, e);
        }
    }

    async Task<HttpResponseMessage> SendAsync(string url, string? accept, CancellationToken quiet, CancellationToken ct)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept != null)
            ask.Headers.Accept.ParseAdd(accept);
        HttpResponseMessage answer;
        try
        {
            answer = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, quiet);
        }
        catch (Exception e) when (e is IOException or HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateProblem.Network, e.Message, e);
        }
        if (answer.IsSuccessStatusCode)
            return answer;
        var status = answer.StatusCode;
        answer.Dispose();
        throw new UpdateException(status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests ? UpdateProblem.Limited : UpdateProblem.Network,
            $"HTTP {(int)status}");
    }

    static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The folder .arq-update inside the folder of ArQ UI. An update is downloaded, unzipped and kept ready there, so
/// that putting a file in place is only a rename on the same disk. ArQ UI makes it and deletes it; nothing else goes in.</summary>
public sealed class UpdateFolder(string appDir)
{
    public const string Name = ".arq-update";
    public const string ExeName = "ArQ-UI.exe";

    /// <summary>The one top folder of the zip. It has no version, because an update replaces what is in the folder of ArQ UI
    /// and never its name.</summary>
    public const string ZipFolder = "ArQ-UI";

    public string AppDir { get; } = Path.GetFullPath(appDir);
    public string Root => Path.Combine(AppDir, Name);
    public string Zip => Path.Combine(Root, "download.zip");

    /// <summary>The new files until they are put in place.</summary>
    public string New => Path.Combine(Root, "new");

    /// <summary>The files they replace, to go back to.</summary>
    public string Old => Path.Combine(Root, "old");

    /// <summary>A copy of the running ArQ-UI.exe that replaces the files after ArQ UI has ended.</summary>
    public string UpdaterExe => Path.Combine(Root, "updater", ExeName);

    public string PlanFile => Path.Combine(Root, "plan.json");

    /// <summary>Written by the new version when its window is open.</summary>
    public string StartedFile => Path.Combine(Root, "started");

    public bool Exists => Directory.Exists(Root);

    /// <summary>True for the unzipped folder of a release: one ArQ-UI.exe with everything in it (a build for
    /// development has its DLLs next to it).</summary>
    public bool IsPacked => File.Exists(Path.Combine(AppDir, ExeName)) && !File.Exists(Path.Combine(AppDir, "ArQ-UI.dll"));

    /// <summary>Makes the folder empty and sees that it can be written. Stops when an earlier update is half done.</summary>
    public void Prepare()
    {
        if (!IsPacked)
            throw new UpdateException(UpdateProblem.NotPacked, AppDir);
        if (UpdatePlan.Load(PlanFile) is { Phase: UpdatePhase.Swapping })
            throw new UpdateException(UpdateProblem.Swap, Old);
        try
        {
            Delete();
            Directory.CreateDirectory(Path.GetDirectoryName(UpdaterExe)!);
            File.WriteAllBytes(Zip, []); // an administrator can make folders where files are refused
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateProblem.NotWritable, AppDir, e);
        }
    }

    /// <summary>Deletes the folder, the plan first: without it the rest is only left-over files.</summary>
    public void Delete()
    {
        if (!Exists)
            return;
        File.Delete(PlanFile);
        Directory.Delete(Root, recursive: true);
    }

    /// <summary>Unzips the download into New, without the top folder of the zip. The zip must hold that one folder with
    /// ArQ-UI.exe and an engine, and no path that leads out of it or into the data folder. The folder of ArQ UI itself may
    /// have any name.</summary>
    public void Unpack(CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(Zip);
            const string top = ZipFolder + "/";
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!entry.FullName.StartsWith(top, StringComparison.Ordinal))
                    throw new UpdateException(UpdateProblem.BadZip, entry.FullName);
                var name = entry.FullName[top.Length..];
                if (name.Length == 0 || name.EndsWith('/'))
                    continue;
                var parts = name.Split('/');
                if (parts.Any(p => p.Length == 0 || p.Trim('.', ' ').Length == 0 || p.AsSpan().IndexOfAny('\\', ':') >= 0)
                    || parts[0].Equals(Name, StringComparison.OrdinalIgnoreCase)
                    || parts[0].Equals(DataFolder.Name, StringComparison.OrdinalIgnoreCase) || !files.Add(name))
                    throw new UpdateException(UpdateProblem.BadZip, entry.FullName);
                var path = Path.Combine([New, .. parts]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path);
            }
            if (!files.Contains(ExeName) || !files.Any(f => f.StartsWith("engine/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                throw new UpdateException(UpdateProblem.BadZip, ExeName);
        }
        catch (InvalidDataException e)
        {
            throw new UpdateException(UpdateProblem.BadZip, e.Message, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateProblem.Disk, e.Message, e);
        }
    }
}
