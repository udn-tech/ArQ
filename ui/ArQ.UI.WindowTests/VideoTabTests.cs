using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ArQ.UI.Core;
using ArQ.UI.Tests;

namespace ArQ.UI.WindowTests;

/// <summary>The video tab of the main window and the window that plays a made video. The main window is not shown, so it
/// starts no engine and opens no port.</summary>
public class VideoTabTests
{
    [Fact]
    public void ItStartsWithTheValuesOfTheOfficialWorkflowAndKeepsWhatIsChosen() => WithMain("en", (dir, open) =>
    {
        using (var main = open())
        {
            var way = Find<ComboBox>(main, "videoWay");
            Assert.Equal(Array.IndexOf(Videos.Ways, Videos.DefaultWay), way.SelectedIndex);
            Assert.Equal(Array.IndexOf(Videos.Seconds, Videos.DefaultSeconds), Find<ComboBox>(main, "videoSeconds").SelectedIndex);
            Assert.Equal((int)Videos.DefaultSize, Find<ComboBox>(main, "videoSize").SelectedIndex);
            Assert.False(Find<CheckBox>(main, "videoDetails").Checked);
            Find<TabControl>(main, "tabs").SelectedTab = Find<TabPage>(main, "videoTab");
            way.SelectedIndex = Array.IndexOf(Videos.Ways, VideoWay.Small5B);
            Find<ComboBox>(main, "videoSeconds").SelectedIndex = 0;
            Find<ComboBox>(main, "videoShape").SelectedIndex = (int)VideoShape.Tall;
            Find<TextBox>(main, "videoPrompt").Text = "a cat";
            Assert.False(Find<CheckBox>(main, "videoFast").Checked);
            Find<CheckBox>(main, "videoFast").Checked = true;
            Find<CheckBox>(main, "videoDetails").Checked = true;
        }
        var saved = AppSettings.Load(Path.Combine(dir, "settings.json"));
        Assert.Equal(("video", "5b", Videos.Seconds[0], "9:16", "a cat", true),
            (saved.Tab, saved.Video.Way, saved.Video.Seconds, saved.Video.Shape, saved.Video.Prompt, saved.Video.Details));
        Assert.Equal((true, false), (saved.Video.Fast, saved.Fast)); // apart from that of images
        using var again = open();
        Assert.Equal("videoTab", Find<TabControl>(again, "tabs").SelectedTab!.Name);
        Assert.Equal("a cat", Find<TextBox>(again, "videoPrompt").Text);
        Assert.True(Find<CheckBox>(again, "videoFast").Checked);
        Assert.Equal(Array.IndexOf(Videos.Ways, VideoWay.Small5B), Find<ComboBox>(again, "videoWay").SelectedIndex);
    });

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void APromptOrAnImageIsAllItNeeds(string language) => WithMain(language, (dir, open) =>
    {
        using var main = open();
        var (tab, outcome) = (Find<VideoTab>(main, "videoRows"), Find<Label>(main, "videoOutcome"));
        // no file yet: it says which
        Assert.Contains("wan2.2_t2v_high_noise_14B_fp8_scaled.safetensors", Find<Label>(main, "videoMissing").Text);
        tab.SetFiles(ModelScanner.Scan(FakeModels.WithWan(FakeModels.WithQwen21(dir))));
        Assert.Equal("", Find<Label>(main, "videoMissing").Text);
        // the time and the size, without a word left out
        Assert.Contains("832", outcome.Text);
        Assert.DoesNotContain("{", outcome.Text);
        Assert.Throws<UserError>(() => tab.BuildRequest(_ => 1));

        Find<TextBox>(main, "videoPrompt").Text = "a cat";
        var text = tab.BuildRequest(_ => 1);
        Assert.Equal((Mode.Video, "a cat", 832, 480, 4, 81), (text.Mode, text.Prompt, text.Width, text.Height, text.Steps, text.Video!.Frames));
        Assert.Null(text.SourceImage);

        // from an image: its shape, and no list for one
        var photo = Path.Combine(dir, "photo.png");
        using (var picture = new Bitmap(1200, 1600))
            picture.Save(photo, System.Drawing.Imaging.ImageFormat.Png);
        tab.Open(photo, quiet: false);
        Find<TextBox>(main, "videoPrompt").Text = "";
        var image = tab.BuildRequest(_ => 1);
        Assert.Equal((560, 736, photo), (image.Width, image.Height, image.SourcePath));
        Assert.Equal((Videos.ImagePrompt, true), (image.Prompt, image.SourceImage != null));
        Assert.Contains("560", outcome.Text);
        Assert.NotNull(Find<PictureBox>(main, "videoPicture").Image);
        Assert.False(VisibleIn(Find<ComboBox>(main, "videoShape")));
        // and back
        Raise(Find<Button>(main, "videoImageClear"), "OnClick");
        Assert.True(VisibleIn(Find<ComboBox>(main, "videoShape")));
        Assert.Throws<UserError>(() => tab.BuildRequest(_ => 1));
    });

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void FastModeShortensTheTimeOrSaysThatNoStepIsLeftOut(string language) => WithMain(language, (dir, open) =>
    {
        using var main = open();
        var (tab, fast, outcome) = (Find<VideoTab>(main, "videoRows"), Find<CheckBox>(main, "videoFast"), Find<Label>(main, "videoOutcome"));
        tab.SetFiles(ModelScanner.Scan(FakeModels.WithWan(FakeModels.WithQwen21(dir))));
        Find<TextBox>(main, "videoPrompt").Text = "a cat";
        foreach (var way in Videos.Ways)
        {
            Find<ComboBox>(main, "videoWay").SelectedIndex = Array.IndexOf(Videos.Ways, way);
            fast.Checked = false;
            var plain = outcome.Text;
            Assert.False(tab.BuildRequest(_ => 1).Fast);
            fast.Checked = true;
            Assert.True(tab.BuildRequest(_ => 1).Fast);
            Assert.NotEqual(plain, outcome.Text);
            Assert.Equal(way == VideoWay.Quick14B, outcome.Text.Contains('\n'));
        }
    });

    [Fact]
    public void AVideoTakesItsOwnFilesAsTheyAre() => WithMain("en", (_, open) =>
    {
        using var main = open();
        var tabs = Find<TabControl>(main, "tabs");
        Assert.NotEqual(0, tabs.Handle); // created, so that the pages change
        foreach (var (page, enabled) in new[] { ("videoTab", false), ("t2iTab", true), ("videoTab", false), ("editTab", true) })
        {
            tabs.SelectedTab = Find<TabPage>(main, page);
            Assert.Equal((enabled, enabled), (Find<CheckBox>(main, "fast").Enabled, Find<ComboBox>(main, "precision").Enabled));
        }
    });

    [Fact]
    public void AMadeVideoIsAmongTheThumbnailsAndTeachesTheTime() => WithMain("en", (dir, open) =>
    {
        using (var main = open())
        {
            var video = Made(Path.Combine(dir, "made.mp4"));
            Call(main, "AddThumb", video);
            var thumb = Assert.Single(Find<FlowLayoutPanel>(main, "thumbs").Controls.Cast<Control>());
            Assert.Same(video, thumb.Tag);
            // the arrows of the image window do not go to it
            Assert.Empty((List<GeneratedImage>)Call(main, "MadeImages")!);
        }
        Assert.NotEqual(1, AppSettings.Load(Path.Combine(dir, "settings.json")).Video.Pace);
    });

    [Fact]
    public void WindowsPlaysAnMp4AndLetsGoOfTheFile() => WithDir(dir =>
    {
        var path = Path.Combine(dir, "made.mp4");
        File.WriteAllBytes(path, Convert.FromBase64String(Mp4));
        using (var main = new Form { ShowInTaskbar = false })
        {
            main.Show();
            using var player = Open(main, Made(path));
            // longer than the video (1 second): it begins again
            Wait(TimeSpan.FromSeconds(2.5));
            // MF_E_CANNOT_CREATE_SINK: a session without a screen (a service, or ssh) has nothing to draw a video on
            if (player.Failure == unchecked((int)0xC00D36FA) && Process.GetCurrentProcess().SessionId == 0)
                return;
            Assert.False(player.CannotPlay, $"cannot play: 0x{player.Failure:X8}");
            Assert.True(player.Playing);
            var play = (Button)player.Controls.Find("videoPlay", true).Single();
            Raise(play, "OnClick");
            Assert.Equal((false, "play"), (player.Playing, play.Text));
            Raise(play, "OnClick");
            Assert.Equal((true, "pause"), (player.Playing, play.Text));
            player.Close();
        }
        File.Delete(path);
        Assert.False(File.Exists(path));
    });

    [Fact]
    public void WhatWindowsCannotPlayShowsItsFirstFrame() => WithDir(dir =>
    {
        var path = Path.Combine(dir, "broken.mp4");
        File.WriteAllBytes(path, new byte[2000]);
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        using var player = Open(main, Made(path));
        var clock = Stopwatch.StartNew();
        while (!player.CannotPlay && clock.Elapsed < TimeSpan.FromSeconds(20))
            Wait(TimeSpan.FromMilliseconds(50));
        Assert.True(player.CannotPlay);
        Assert.False(player.Playing);
        var poster = (PictureBox)player.Controls.Find("videoPoster", true).Single();
        Assert.Equal((true, 64), (poster.Visible, poster.Image!.Width));
        Assert.False(((Button)player.Controls.Find("videoPlay", true).Single()).Enabled);
        player.Close();
    });

    // the owner as in VideoPlayer.ShowOver; Form.Show(owner) itself needs a desktop somebody is logged on to
    static VideoPlayer Open(Form main, GeneratedImage video)
    {
        var player = new VideoPlayer(video, new VideoPlayer.Texts("title", "prompt", "info", "play", "pause", "open", "close", "cannot play"))
        {
            Owner = main, Size = new Size(500, 500), Visible = true,
        };
        return player;
    }

    static GeneratedImage Made(string path)
    {
        using var frame = new Bitmap(64, 64);
        using var png = new MemoryStream();
        frame.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        return new GeneratedImage(path, 1, 64, 64, 4, png.ToArray())
        {
            Mode = Mode.Video, Prompt = "a cat", Elapsed = TimeSpan.FromSeconds(300), Video = new VideoPlan(VideoWay.Quick14B, 17, 16),
        };
    }

    /// <summary>What Control.Visible would be if the window were shown.</summary>
    static bool VisibleIn(Control c) =>
        (bool)typeof(Control).GetMethod("GetState", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, [Enum.ToObject(
            typeof(Control).GetMethod("GetState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetParameters()[0].ParameterType, 2)])!;

    static void Wait(TimeSpan time)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < time)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    static object? Call(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    static void Raise(Control control, string method) =>
        control.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance, [typeof(EventArgs)])!.Invoke(control, [EventArgs.Empty]);

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    static void WithDir(Action<string> test) => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-video-");
        try
        {
            test(dir.FullName);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });

    static void WithMain(string language, Action<string, Func<MainForm>> test) => WithDir(dir =>
    {
        File.WriteAllText(Path.Combine(dir, "settings.json"), JsonSerializer.Serialize(new { language, outputFolder = dir }));
        test(dir, () => new MainForm(new DataFolder(dir)));
    });

    /// <summary>One second of 64 × 64 (H.264, 16 frames a second; the test picture of ffmpeg).</summary>
    const string Mp4 = """
        AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAANqbW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAA+gAAQAAAQAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAA
        AAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAApV0cmFrAAAAXHRraGQAAAADAAAAAAAAAAAAAAABAAAAAAAAA+gAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAA
        AAAAAAAAAAAAAABAAAAAAEAAAABAAAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAAPoAAAAAAABAAAAAAINbWRpYQAAACBtZGhkAAAAAAAAAAAAAAAAAABAAAAAQABVxAAAAAAALWhkbHIAAAAAAA
        AAAHZpZGUAAAAAAAAAAAAAAABWaWRlb0hhbmRsZXIAAAABuG1pbmYAAAAUdm1oZAAAAAEAAAAAAAAAAAAAACRkaW5mAAAAHGRyZWYAAAAAAAAAAQAAAAx1cmwgAAAAAQAAAXhzdGJsAAAAwHN0c2QA
        AAAAAAAAAQAAALBhdmMxAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAEAAQABIAAAASAAAAAAAAAABFExhdmM2My4xLjEwMiBsaWJ4MjY0AAAAAAAAAAAAAAAAGP//AAAANmF2Y0MBZAAK/+EAGGdkAA
        qsTCIhNgIgAAADACAAAAQB4kTCMAEAB2joQwOSyLD9+PgAAAAAEHBhc3AAAAABAAAAAQAAABRidHJ0AAAAAAAAKwAAAAAAAAAAGHN0dHMAAAAAAAAAAQAAABAAAAQAAAAAFHN0c3MAAAAAAAAAAQAA
        AAEAAAAcc3RzYwAAAAAAAAABAAAAAQAAABAAAAABAAAAVHN0c3oAAAAAAAAAAAAAABAAAAPOAAAAEwAAABgAAAAYAAAAFQAAABsAAAAYAAAAIQAAABoAAAAfAAAAHwAAABoAAAAfAAAAHAAAACIAAA
        AXAAAAFHN0Y28AAAAAAAAAAQAAA5oAAABhdWR0YQAAAFltZXRhAAAAAAAAACFoZGxyAAAAAAAAAABtZGlyYXBwbAAAAAAAAAAAAAAAACxpbHN0AAAAJKl0b28AAAAcZGF0YQAAAAEAAAAATGF2ZjYz
        LjEuMTAyAAAACGZyZWUAAAVobWRhdAAAAnMGBf//b9xF6b3m2Ui3lizYINkj7u94MjY0IC0gY29yZSAxNjUgcjMyMjIgYjM1NjA1YSAtIEguMjY0L01QRUctNCBBVkMgY29kZWMgLSBDb3B5bGVmdC
        AyMDAzLTIwMjUgLSBodHRwOi8vd3d3LnZpZGVvbGFuLm9yZy94MjY0Lmh0bWwgLSBvcHRpb25zOiBjYWJhYz0xIHJlZj0xNiBkZWJsb2NrPTE6MDowIGFuYWx5c2U9MHgzOjB4MTMzIG1lPXVtaCBz
        dWJtZT0xMCBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0xIG1lX3JhbmdlPTI0IGNocm9tYV9tZT0xIHRyZWxsaXM9MiA4eDhkY3Q9MSBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3
        Bza2lwPTEgY2hyb21hX3FwX29mZnNldD0tMiB0aHJlYWRzPTIgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVjaW1hdGU9MSBpbnRlcmxhY2VkPTAgYmx1cmF5X2Nv
        bXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0wIHdlaWdodHA9MiBrZXlpbnQ9MjUwIGtleWludF9taW49MTYgc2NlbmVjdXQ9NDAgaW50cmFfcmVmcmVzaD0wIHJjX2xvb2thaGVhZD
        02MCByYz1jcmYgbWJ0cmVlPTEgY3JmPTQwLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAFTZYiCE//SHaRhVou2HPyfg3Dm
        PfXOemMPp30UEpgyA32gUzXRDbJ8GlHXQPLEDy7DZBtzAg0oQBEqmoBQXCsCgcrrVF9VSHHDS/6t+Z/ps1ZjKFidAx+DjCw1Y6Mh9p4t03peDF2Wmix938k0EtAN4Xzp6jGZE1toms//S01iTuYFw+
        XYgNgwY57eOu3lbkUPxZs9nqi1Qogz3bwZ9rbAi+vjoHBIIALpOnVrmPAQz/iHCaHC8cyv+IgP7MwQFPm/MVUmZ9nOHFtOI/0EnryA+0MM0SW4+XkewywiavKnIT66Fr7Y+LpQeNCzdboO8otfkwAC
        XYPBfaYSUAnokarFJV2YDJALBN9kk1heX9QSASdQvMX9qGSsgWK08nGqFglLtV2+uhzyuV8onzqUXUCY1UNItadHh4dLzhB9oJ1w9DOkAKurvKUtDpIjPuh94v7ClC3xAAAAD0GaHYk/WySCC5LMYu
        lUoAAAABRBmivwQZMphN9X/bJ5SNYHKMEGQQAAABRBmjk8EHkymBN/T4xoatTwWmHq8AAAABFBmkl8EH5MpgE3VKvkeIVC4QAAABdBmlm8EH+TKYATf1f9sQiwwSPxT12qdQAAABRBmmn8EH/kymAB
        Ef9Y9lnKZuoWMQAAAB1BmniPBB/+TKYABEdhFRVy1f+Nxy4Q4OfnJ8dgIQAAABZBmoifBB//kymAAER/W4me0im0tjBgAAAAG0GamK8EH//kymAABFdyuttX2aQI+nLXpZj/gAAAABtBmqi/BB//+T
        KYAABFf2A7DHCxF9qT92KljnEAAAAWQZq4zwQf//5MpgAABGdr1DkG6XkJGAAAABtBmsjfBB///5MpgAAARn9r0+YeisPIiU8QRqcAAAAYQZrY7wQf///kymAAAAR3bxuQhHZF7GLxAAAAHkGa6P8E
        H///+TKYAAADAEIfd6pfizLsy8SuxSuj0QAAABNBmveCD////yZTAAADAAIU/3LB
        """;
}
