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
        // fast mode shortens the attention, and leaves out steps where there are enough of them
        TimeSpan Fast(VideoWay w) => VideoTime.Estimate(w, size, 81, Videos.Steps(w), true);
        Assert.InRange(Fast(VideoWay.Quick14B) / Of(VideoWay.Quick14B, 81), 0.7, 0.85);
        foreach (var w in new[] { VideoWay.Full14B, VideoWay.Small5B })
            Assert.InRange(Fast(w) / Of(w, 81), 0.45, 0.7);
        var about = TimeSpan.FromMinutes(10);
        Assert.Equal(0.5, VideoTime.Learn(1, about, TimeSpan.FromMinutes(5)));
        Assert.Equal(0.75, VideoTime.Learn(0.5, about, TimeSpan.FromMinutes(10)));
        Assert.Equal(VideoTime.MaxPace, VideoTime.Learn(1, about, TimeSpan.FromDays(9)));
        // the low noise model counts on from the high noise one
        Assert.Equal([0, 2, 2, 4], new[] { (0, 0), (0, 2), (1, 0), (1, 2) }.Select(p => VideoTime.StepsDone(VideoWay.Quick14B, 4, p.Item1, p.Item2)));
        Assert.Equal(7, VideoTime.StepsDone(VideoWay.Small5B, 20, 0, 7));
    }

    /// <summary>tests/test_wan_workflow.py has the same numbers for fast_skips.</summary>
    [Theory]
    [InlineData(VideoWay.Quick14B, 4, 0)]
    [InlineData(VideoWay.Full14B, 15, 0)]
    [InlineData(VideoWay.Full14B, 16, 6)]
    [InlineData(VideoWay.Full14B, 20, 8)]
    [InlineData(VideoWay.Full14B, 40, 16)]
    [InlineData(VideoWay.Small5B, 12, 0)]
    [InlineData(VideoWay.Small5B, 20, 9)]
    [InlineData(VideoWay.Small5B, 30, 14)]
    public void FastModeLeavesOutTheStepsInTheMiddle(VideoWay way, int steps, int skipped) => Assert.Equal(skipped, Videos.Skipped(way, steps));

    [Theory]
    [InlineData(VideoWay.Quick14B, 4, 0)]
    [InlineData(VideoWay.Quick14B, 20, 0)] // CFG 1 all along
    [InlineData(VideoWay.Full14B, 15, 0)]
    [InlineData(VideoWay.Full14B, 20, 3)]
    [InlineData(VideoWay.Small5B, 20, 2)]
    public void FastModeEndsAtCfg1(VideoWay way, int steps, int unguided) => Assert.Equal(unguided, Videos.Unguided(way, steps));

    /// <summary>tests/test_wan_workflow.py has the same numbers for fast_full_steps.</summary>
    [Theory]
    [InlineData(VideoWay.Quick14B, 4, 1)]
    [InlineData(VideoWay.Full14B, 20, 7)]
    [InlineData(VideoWay.Small5B, 12, 4)]
    [InlineData(VideoWay.Small5B, 20, 6)]
    [InlineData(VideoWay.Small5B, 30, 9)]
    public void FastModeStartsWithStepsThatSeeAllFrames(VideoWay way, int steps, int full) => Assert.Equal(full, Videos.FullSteps(way, steps));

    /// <summary>The estimate against videos measured on the Arc Pro B50, in seconds.</summary>
    [Theory]
    [InlineData(VideoWay.Quick14B, 832, 480, 81, false, 281)]
    [InlineData(VideoWay.Quick14B, 832, 480, 81, true, 222)]
    [InlineData(VideoWay.Quick14B, 736, 560, 81, false, 304)]
    [InlineData(VideoWay.Quick14B, 736, 560, 81, true, 233)]
    [InlineData(VideoWay.Full14B, 640, 368, 49, false, 521)]
    [InlineData(VideoWay.Full14B, 640, 368, 49, true, 279)]
    [InlineData(VideoWay.Full14B, 832, 480, 81, false, 2013)]
    [InlineData(VideoWay.Full14B, 832, 480, 81, true, 1011)]
    [InlineData(VideoWay.Small5B, 640, 352, 33, false, 47)]
    [InlineData(VideoWay.Small5B, 640, 352, 33, true, 34)]
    [InlineData(VideoWay.Small5B, 1280, 704, 121, false, 763)]
    [InlineData(VideoWay.Small5B, 1280, 704, 121, true, 410)]
    public void TheEstimateIsNearTheMeasuredTime(VideoWay way, int width, int height, int frames, bool fast, double measured)
    {
        var estimate = VideoTime.Estimate(way, new ImageSize(width, height), frames, Videos.Steps(way), fast).TotalSeconds;
        Assert.InRange(estimate / measured, 0.95, 1.05);
    }

    /// <summary>tests/test_arqui_workflows.py has sd-server's reader build the same files.</summary>
    [Fact]
    public void GoldenWorkflows()
    {
        using var t = new TempDir();
        var scan = Scan(t);
        var update = Environment.GetEnvironmentVariable("ARQUI_UPDATE_GOLDEN") == "1";
        GenerationRequest Case(VideoWay way, bool fromImage, int seconds, VideoSize size, string negative = "", bool fast = false) => Videos.Request(
            scan.Video.Find(way, fromImage)!, "a cat walks on the grass", negative,
            fromImage ? Videos.SizeFor(way, size, new ImageSize(1600, 1200)) : Videos.Size(way, size, VideoShape.Wide),
            seconds, fromImage ? Photo : null, "photo.png", 7, 1, fast: fast);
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
        // fast mode changes the options alone, not the workflow
        var (plain, quick) = (WorkflowBuilder.RequestBody(Case(VideoWay.Small5B, true, 3, VideoSize.Small), 7),
            WorkflowBuilder.RequestBody(Case(VideoWay.Small5B, true, 3, VideoSize.Small, fast: true), 7));
        Assert.Equal("""{"fast":true}""", quick["options"]!.ToJsonString());
        Assert.Equal(plain["workflow"]!.ToJsonString(), quick["workflow"]!.ToJsonString());
        // at CFG 1 a negative prompt would do nothing: it is not sent as if it did
        Assert.Equal("", Case(VideoWay.Quick14B, false, 5, VideoSize.Small, "snow").NegativePrompt);
    }

    [Fact]
    public async Task AVideoIsSavedWithItsFirstFrame()
    {
        await using var server = new FakeSdServer();
        using var t = new TempDir();
        var scan = Scan(t);
        GenerationRequest One(int count = 1, bool fast = false) => Videos.Request(scan.Video.Find(VideoWay.Quick14B, true)!, "a cat", "", new ImageSize(640, 480), 2, Photo, "photo.png", 5, count, fast: fast);
        var gen = new Generator(() => SdServerClient.ForPort(server.Port));
        var made = await gen.RunAsync(One(2), t.Path, null, null, default);
        Assert.Equal(2, made.Count);
        Assert.Matches(@"ArQ_\d{8}-\d{6}_i2v_14b_seed5_steps4_4x3_33f_16fps(_\d)?\.mp4$", Path.GetFileName(made[0].Path));
        Assert.Equal(FakeSdServer.Mp4, File.ReadAllBytes(made[0].Path));
        Assert.Equal(FakeSdServer.Png, made[0].Png);
        Assert.Equal((Mode.Video, 33, 16), (made[0].Mode, made[0].Video!.Frames, made[0].Video!.Fps));
        Assert.Contains("_steps4_fast_", Path.GetFileName((await gen.RunAsync(One(fast: true), t.Path, null, null, default))[0].Path));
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

        // fast mode of videos is a setting of its own
        Assert.False(plain.Fast);
        Assert.True(Parse(scan, """{"prompt": "a cat", "fast": true}""").Fast);
        Assert.True(Parse(scan, """{"prompt": "a cat"}""", new VideoSettings { Fast = true }).Fast);
        Assert.False(Parse(scan, """{"prompt": "a cat", "fast": false}""", new VideoSettings { Fast = true }).Fast);

        void Refused(string json, string why) => Assert.Contains(why, Assert.Throws<ApiException>(() => Parse(scan, json)).Message);
        Refused("{}", "prompt or image");
        Refused("""{"prompt": "a", "model": "x"}""", "model must be");
        Refused("""{"prompt": "a", "model": "14b-4steps", "negative_prompt": "snow"}""", "no effect");
        Refused("""{"prompt": "a", "seconds": 9}""", "seconds must be");
        Refused("""{"prompt": "a", "size": "1024x1024"}""", "small or standard");
        Refused("""{"prompt": "a", "fast": "yes"}""", "fast");
        Refused("""{"prompt": "a", "precision": "8bit"}""", "unknown field precision");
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
