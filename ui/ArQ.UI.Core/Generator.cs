using System.Diagnostics;
using System.Globalization;

namespace ArQ.UI.Core;

/// <summary>One image that was made and saved, with what it was made from (shown when the thumbnail is opened).</summary>
public sealed record GeneratedImage(string Path, long Seed, int Width, int Height, int Steps, byte[] Png)
{
    public Mode Mode { get; init; } = Mode.T2I;
    public string Prompt { get; init; } = "";
    public string NegativePrompt { get; init; } = "";

    /// <summary>The source of an edit: its file (empty when it came through the API) and its bytes (null for T2I).</summary>
    public string SourcePath { get; init; } = "";

    public byte[]? SourceImage { get; init; }

    /// <summary>Made in fast mode.</summary>
    public bool Fast { get; init; }

    /// <summary>The precision sd-server held the weights in, and why. Null when it did not say.</summary>
    public WeightsPick? Weights { get; init; }

    /// <summary>A video: its frames and its frames a second. Path is then the video and Png its first frame.</summary>
    public VideoPlan? Video { get; init; }

    /// <summary>How long sd-server took for this image (from sending the job to the saved file).</summary>
    public TimeSpan Elapsed { get; init; }
}

/// <summary>Where a run is: image Index of Count, and the job's stage / step.</summary>
public sealed record GenerationProgress(int Index, int Count, JobProgress Job, bool Waiting = false);

/// <summary>Runs requests one after another (the window and the API share one queue), one sd-server job per image.
/// ready is called when it is a request's turn: it starts the sd-server the request's model needs (stopping the other one,
/// which by then has no job of ours) and gives the client for it.</summary>
public sealed class Generator(Func<GenerationRequest, CancellationToken, Task<SdServerClient>> ready)
{
    public Generator(Func<SdServerClient> client) : this((_, _) => Task.FromResult(client()))
    {
    }

    readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>The largest seed handed out at random (sd.cpp takes 0 or more).</summary>
    public const long MaxRandomSeed = int.MaxValue;

    public bool Busy => gate.CurrentCount == 0;

    /// <summary>Seeds for count images: the given seed, +1, +2… or random ones.</summary>
    public static long[] Seeds(long? seed, int count, Random? random = null)
    {
        if (count < 1)
            throw new ArgumentException("count must be 1 or more");
        var start = seed ?? (random ?? Random.Shared).NextInt64(0, MaxRandomSeed - 64);
        if (start < 0)
            throw new ArgumentException("the seed must be 0 or more");
        return Enumerable.Range(0, count).Select(i => start + i).ToArray();
    }

    /// <summary>The file name keeps the settings: ArQ_20261223-213000_t2i_seed42_steps8_1024x1024.png (steps8_fast in fast mode)</summary>
    public static string FileName(Mode mode, long seed, int steps, int width, int height, DateTime time, bool fast = false)
    {
        var speed = fast ? "_fast" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"ArQ_{time:yyyyMMdd-HHmmss}_{(mode == Mode.Edit ? "edit" : "t2i")}_seed{seed}_steps{steps}{speed}_{width}x{height}.png");
    }

    /// <summary>The same for a video: ArQ_20261227-213000_t2v_14b_seed42_steps4_832x480_81f_16fps.mp4 (i2v: from an image; steps4_fast in fast mode).</summary>
    public static string VideoFileName(VideoPlan v, bool fromImage, long seed, int steps, int width, int height, DateTime time, string mimeType, bool fast = false) =>
        string.Create(CultureInfo.InvariantCulture,
            $"ArQ_{time:yyyyMMdd-HHmmss}_{(fromImage ? "i2v" : "t2v")}_{(Videos.Is14B(v.Way) ? "14b" : "5b")}_seed{seed}_steps{steps}{(fast ? "_fast" : "")}_{width}x{height}_{v.Frames}f_{v.Fps}fps{MediaExtension(mimeType)}");

    /// <summary>The extension of what sd-server made: MP4, or AVI where Windows has no H.264 encoder.</summary>
    public static string MediaExtension(string mimeType) => mimeType switch
    {
        "video/mp4" => ".mp4",
        "video/x-msvideo" => ".avi",
        "video/webm" => ".webm",
        _ => ".png",
    };

    /// <summary>A path in dir that does not exist yet (adds _2, _3… before the extension).</summary>
    public static string UniquePath(string dir, string name)
    {
        var path = System.IO.Path.Combine(dir, name);
        var stem = System.IO.Path.GetFileNameWithoutExtension(name);
        for (var n = 2; File.Exists(path); n++)
            path = System.IO.Path.Combine(dir, $"{stem}_{n}{System.IO.Path.GetExtension(name)}");
        return path;
    }

    public async Task<List<GeneratedImage>> RunAsync(GenerationRequest r, string outputDir, IProgress<GenerationProgress>? progress,
        Action<GeneratedImage>? onImage, CancellationToken ct)
    {
        var seeds = Seeds(r.Seed, Math.Clamp(r.Count, 1, 100));
        progress?.Report(new GenerationProgress(0, seeds.Length, new JobProgress("queued", "queued", null, null, null), Waiting: Busy));
        await gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(outputDir);
            var client = await ready(r, ct);
            var done = new List<GeneratedImage>();
            for (var i = 0; i < seeds.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var index = i;
                var body = WorkflowBuilder.RequestBody(r, seeds[i]);
                var watch = Stopwatch.StartNew();
                var made = await client.RunAsync(body, new SyncProgress<JobProgress>(p => progress?.Report(new GenerationProgress(index + 1, seeds.Length, p))), ct);
                var (data, weights) = made;
                if (r.Video != null && !made.MimeType.StartsWith("video/", StringComparison.Ordinal))
                    throw new EngineException("sd-server returned no video");
                var png = r.Video == null ? data : made.Poster ?? [];
                // the size of the image itself: an edit comes out in the source's exact ratio (Sizes.EditOutput)
                var size = ImageInfo.Size(png) ?? new ImageSize(r.Width, r.Height);
                var path = UniquePath(outputDir, r.Video == null
                    ? FileName(r.Mode, seeds[i], r.Steps, size.Width, size.Height, DateTime.Now, r.Fast)
                    : VideoFileName(r.Video, r.SourceImage != null, seeds[i], r.Steps, size.Width, size.Height, DateTime.Now, made.MimeType, r.Fast));
                await File.WriteAllBytesAsync(path, data, CancellationToken.None);
                var image = new GeneratedImage(path, seeds[i], size.Width, size.Height, r.Steps, png)
                {
                    Mode = r.Mode,
                    Prompt = r.Prompt,
                    NegativePrompt = r.NegativePrompt,
                    SourcePath = r.Mode != Mode.T2I ? r.SourcePath : "",
                    SourceImage = r.Mode != Mode.T2I ? r.SourceImage : null,
                    Video = r.Video,
                    Fast = r.Fast,
                    Weights = weights,
                    Elapsed = watch.Elapsed,
                };
                done.Add(image);
                onImage?.Invoke(image);
            }
            return done;
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>IProgress that calls back on the reporting thread (the caller marshals to the UI itself).</summary>
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
