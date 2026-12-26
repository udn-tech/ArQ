using System.Text.Json.Nodes;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class VideoTests
{
    static ScanResult Scan(TempDir t, bool textPair = true) => ModelScanner.Scan(FakeModels.WithWan(FakeModels.WithQwen21(t.Path), textPair));

    static readonly byte[] Photo = Photos.Jpeg(1600, 1200, null);

    [Fact]
    public void TheWanFilesAreToldApart()
    {
        using var t = new TempDir();
        var scan = Scan(t);
        foreach (var way in Videos.Ways)
            foreach (var fromImage in new[] { false, true })
                Assert.All(scan.Video.Needs(way, fromImage), f => Assert.Equal(f.ExampleFile, Path.GetFileName(f.Found!.Name)));
        Assert.DoesNotContain(scan.Video.Files, f => f.Name.Contains("wan2.1_", StringComparison.Ordinal) || f.Name.Contains("style", StringComparison.Ordinal));
        // the images go on as if they were not there
        using var other = new TempDir();
        var plain = ModelScanner.Scan(FakeModels.WithQwen21(other.Path));
        static string[] Names(IEnumerable<ModelFile> all) => all.Select(f => f.Name).ToArray();
        Assert.Equal(Names(plain.T2IModels), Names(scan.T2IModels));
        Assert.Equal(Names(plain.EditModels), Names(scan.EditModels));
        Assert.Equal(Names(plain.TextEncoders), Names(scan.TextEncoders));
        Assert.Equal(Names(plain.Vaes), Names(scan.Vaes));
        Assert.Equal(Names(plain.Loras), Names(scan.Loras).Where(n => !n.Contains("wan2.2", StringComparison.Ordinal)));
        Assert.False(plain.Video.Any);
    }

    [Fact]
    public void AMissingFileIsNamed()
    {
        using var t = new TempDir();
        var scan = Scan(t, textPair: false);
        Assert.True(scan.Video.Has(VideoWay.Quick14B, fromImage: true));
        Assert.Null(scan.Video.Find(VideoWay.Quick14B, fromImage: false));
        Assert.Equal(4, scan.Video.Needs(VideoWay.Quick14B, fromImage: false).Count(f => f.Found == null));
        Assert.True(scan.Video.Has(VideoWay.Small5B, fromImage: false));
        // nothing about videos is reported as missing to someone who makes images
        Assert.DoesNotContain(scan.Missing, m => m.Kind is ModelKind.VideoModel or ModelKind.VideoLora or ModelKind.VideoTextEncoder or ModelKind.VideoVae);
    }

    [Fact]
    public void SizesAndFramesAreThoseWanTakes()
    {
        foreach (var way in Videos.Ways)
        {
            var step = Videos.Step(way);
            foreach (var size in Enum.GetValues<VideoSize>())
            {
                foreach (var shape in Enum.GetValues<VideoShape>())
                {
                    var s = Videos.Size(way, size, shape);
                    Assert.Equal((0, 0), (s.Width % step, s.Height % step));
                }
                var area = (double)Videos.Size(way, size, VideoShape.Square).Pixels;
                foreach (var image in new[] { new ImageSize(4000, 3000), new ImageSize(1080, 1920), new ImageSize(5000, 500), new ImageSize(64, 64) })
                {
                    var s = Videos.SizeFor(way, size, image);
                    Assert.Equal((0, 0), (s.Width % step, s.Height % step));
                    Assert.InRange(s.Pixels / area, 0.9, 1.1);
                    Assert.InRange(s.Width / (double)s.Height, 0.45, 2.2);
                }
            }
            foreach (var n in Videos.Seconds)
                Assert.Equal(1, Videos.Frames(way, n) % 4);
        }
        // the official workflows
        Assert.Equal(81, Videos.Frames(VideoWay.Quick14B, 5));
        Assert.Equal(121, Videos.Frames(VideoWay.Small5B, 5));
        Assert.Equal(new ImageSize(640, 640), Videos.Size(VideoWay.Quick14B, VideoSize.Standard, VideoShape.Square));
        Assert.Equal(new ImageSize(1280, 704), Videos.Size(VideoWay.Small5B, VideoSize.Standard, VideoShape.Wide));
    }

    [Fact]
    public void TheTimeGrowsWithSizeLengthAndSteps()
    {
        var size = new ImageSize(640, 640);
        TimeSpan Of(VideoWay w, int frames, ImageSize? s = null) => VideoTime.Estimate(w, s ?? size, frames, Videos.Steps(w));
        Assert.True(Of(VideoWay.Quick14B, 33) < Of(VideoWay.Quick14B, 81));
        Assert.True(Of(VideoWay.Quick14B, 81, new ImageSize(480, 480)) < Of(VideoWay.Quick14B, 81));
        Assert.True(Of(VideoWay.Full14B, 81) > 6 * Of(VideoWay.Quick14B, 81));
        var about = TimeSpan.FromMinutes(10);
        Assert.Equal(0.5, VideoTime.Learn(1, about, TimeSpan.FromMinutes(5)));
        Assert.Equal(0.75, VideoTime.Learn(0.5, about, TimeSpan.FromMinutes(10)));
        Assert.Equal(VideoTime.MaxPace, VideoTime.Learn(1, about, TimeSpan.FromDays(9)));
        // the low noise model counts on from the high noise one
        Assert.Equal([0, 2, 2, 4], new[] { (0, 0), (0, 2), (1, 0), (1, 2) }.Select(p => VideoTime.StepsDone(VideoWay.Quick14B, 4, p.Item1, p.Item2)));
        Assert.Equal(7, VideoTime.StepsDone(VideoWay.Small5B, 20, 0, 7));
    }

    /// <summary>The estimate against videos measured on the Arc Pro B50, in seconds.</summary>
    [Theory]
    [InlineData(VideoWay.Quick14B, 640, 640, 81, 342)]
    [InlineData(VideoWay.Small5B, 1280, 704, 121, 936)]
    [InlineData(VideoWay.Small5B, 640, 352, 33, 70)]
    public void TheEstimateIsNearTheMeasuredTime(VideoWay way, int width, int height, int frames, double measured)
    {
        var estimate = VideoTime.Estimate(way, new ImageSize(width, height), frames, Videos.Steps(way)).TotalSeconds;
        Assert.InRange(estimate / measured, 0.9, 1.1);
    }

    /// <summary>tests/test_arqui_workflows.py has sd-server's reader build the same files.</summary>
    [Fact]
    public void GoldenWorkflows()
    {
        using var t = new TempDir();
        var scan = Scan(t);
        var update = Environment.GetEnvironmentVariable("ARQUI_UPDATE_GOLDEN") == "1";
        GenerationRequest Case(VideoWay way, bool fromImage, int seconds, VideoSize size, string negative = "") => Videos.Request(
            scan.Video.Find(way, fromImage)!, "a cat walks on the grass", negative,
            fromImage ? Videos.SizeFor(way, size, new ImageSize(1600, 1200)) : Videos.Size(way, size, VideoShape.Wide),
            seconds, fromImage ? Photo : null, "photo.png", 7, 1);
        var cases = new Dictionary<string, GenerationRequest>
        {
            ["video_14b_4steps_t2v.json"] = Case(VideoWay.Quick14B, false, 5, VideoSize.Standard),
            ["video_14b_4steps_i2v.json"] = Case(VideoWay.Quick14B, true, 5, VideoSize.Standard),
            ["video_14b_20steps_t2v.json"] = Case(VideoWay.Full14B, false, 3, VideoSize.Small, "snow"),
            ["video_14b_20steps_i2v.json"] = Case(VideoWay.Full14B, true, 2, VideoSize.Small),
            ["video_5b_t2v.json"] = Case(VideoWay.Small5B, false, 5, VideoSize.Standard),
            ["video_5b_i2v.json"] = Case(VideoWay.Small5B, true, 3, VideoSize.Small, "snow"),
        };
        foreach (var (name, r) in cases)
        {
            var text = WorkflowBuilder.Build(r, 7).ToJsonString(WorkflowBuilder.Pretty).Replace("\r\n", "\n") + "\n";
            var path = Repo.Golden(name);
            if (update)
                File.WriteAllText(path, text);
            Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), text);
            var body = WorkflowBuilder.RequestBody(r, 7);
            Assert.Null(body["options"]);
            Assert.Equal(r.SourceImage != null, body["images"]!["image"] != null);
        }
        // at CFG 1 a negative prompt would do nothing: it is not sent as if it did
        Assert.Equal("", Case(VideoWay.Quick14B, false, 5, VideoSize.Small, "snow").NegativePrompt);
    }

    [Fact]
    public async Task AVideoIsSavedWithItsFirstFrame()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var scan = Scan(t);
        GenerationRequest One(int count = 1) => Videos.Request(scan.Video.Find(VideoWay.Quick14B, true)!, "a cat", "", new ImageSize(640, 480), 2, Photo, "photo.png", 5, count);
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var made = await gen.RunAsync(One(2), t.Path, null, null, default);
        Assert.Equal(2, made.Count);
        Assert.Matches(@"ArQ_\d{8}-\d{6}_i2v_14b_seed5_steps4_4x3_33f_16fps(_\d)?\.mp4$", Path.GetFileName(made[0].Path));
        Assert.Equal(FakeSdServer.Mp4, File.ReadAllBytes(made[0].Path));
        Assert.Equal(FakeSdServer.Png, made[0].Png);
        Assert.Equal((Mode.Video, 33, 16), (made[0].Mode, made[0].Video!.Frames, made[0].Video!.Fps));
        // without an H.264 encoder sd-server makes an AVI
        server.VideoType = "video/x-msvideo";
        Assert.EndsWith(".avi", (await gen.RunAsync(One(), t.Path, null, null, default))[0].Path);
        server.VideoType = "image/png";
        await Assert.ThrowsAsync<EngineException>(() => gen.RunAsync(One(), t.Path, null, null, default));
    }

    static GenerationRequest Parse(ScanResult scan, string json, VideoSettings? set = null) =>
        ApiRequests.Parse(JsonNode.Parse(json)!.AsObject(), Mode.Video, new ApiContext(scan, "", "", "", "", 8, 20, 1024L * 1024, Video: set), Photos.TurnedPng);

    [Fact]
    public void TheApiTakesAPromptOrAnImage()
    {
        using var t = new TempDir();
        var scan = Scan(t);
        var plain = Parse(scan, """{"prompt": "a cat"}""");
        Assert.Equal((Videos.DefaultWay, Videos.Frames(Videos.DefaultWay, Videos.DefaultSeconds)), (plain.Video!.Way, plain.Video.Frames));
        Assert.Equal(QwenRuntime.Qwen21, plain.Runtime);
        var image = Convert.ToBase64String(Photo);
        var moved = Parse(scan, $$"""{"image": "{{image}}", "model": "5b", "seconds": 2, "size": "small", "negative_prompt": "snow", "seed": 3, "count": 2}""");
        Assert.Equal((Videos.ImagePrompt, "snow", 3L, 2), (moved.Prompt, moved.NegativePrompt, moved.Seed, moved.Count));
        Assert.Equal(new ImageSize(736, 544), new ImageSize(moved.Width, moved.Height));
        // what is left out is what the tab has
        var tab = Parse(scan, """{"prompt": "a cat"}""", new VideoSettings { Way = "14b-20steps", Size = "small", Shape = "9:16", Seconds = 3 });
        Assert.Equal((VideoWay.Full14B, 49, 368, 640), (tab.Video!.Way, tab.Video.Frames, tab.Width, tab.Height));

        void Refused(string json, string why) => Assert.Contains(why, Assert.Throws<ApiException>(() => Parse(scan, json)).Message);
        Refused("{}", "prompt or image");
        Refused("""{"prompt": "a", "model": "x"}""", "model must be");
        Refused("""{"prompt": "a", "model": "14b-4steps", "negative_prompt": "snow"}""", "no effect");
        Refused("""{"prompt": "a", "seconds": 9}""", "seconds must be");
        Refused("""{"prompt": "a", "size": "1024x1024"}""", "small or standard");
        Refused("""{"prompt": "a", "fast": true}""", "unknown field fast");
        Refused($$"""{"image": "{{image}}", "aspect": "1:1"}""", "aspect");
        using var u = new TempDir();
        var lacks = Scan(u, textPair: false);
        Assert.Contains("wan2.2_t2v_high_noise_14B_fp8_scaled", Assert.Throws<ApiException>(() => Parse(lacks, """{"prompt": "a", "model": "14b-4steps"}""")).Message);
    }

    [Fact]
    public void ModelsAreListedWithWhatTheyLack()
    {
        using var t = new TempDir();
        var scan = Scan(t, textPair: false);
        var video = ApiRequests.Catalog(new ApiContext(scan, "", "", "", "", 8, 20, 1024L * 1024))["video"]!;
        var quick = video["models"]!.AsArray().Single(m => m!["name"]!.ToString() == "14b-4steps")!;
        Assert.Equal((false, true), ((bool)quick["from_text"]!, (bool)quick["from_image"]!));
        Assert.Equal(4, quick["missing_files"]!.AsArray().Count);
    }

    [Fact]
    public void BrokenSettingsGoBackToTheDefaults()
    {
        var v = new VideoSettings { Way = "x", Shape = "x", Size = "x", Seconds = 99, Count = 0, Pace = double.NaN };
        v.Normalize();
        Assert.Equal((Videos.Key(Videos.DefaultWay), "16:9", Videos.Key(Videos.DefaultSize), Videos.DefaultSeconds, 1, 1.0), (v.Way, v.Shape, v.Size, v.Seconds, v.Count, v.Pace));
    }
}
