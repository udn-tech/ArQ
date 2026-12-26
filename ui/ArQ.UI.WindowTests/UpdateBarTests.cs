using ArQ.UI.Core;
using ArQ.UI.Tests;

namespace ArQ.UI.WindowTests;

/// <summary>The line for updates in the main window, against a GitHub on a loopback port.</summary>
public class UpdateBarTests
{
    [Fact]
    public void TheWindowAsksNothingByItself() => WithWindow((main, hub) =>
    {
        Pump(() => false, 1500);
        Find<ComboBox>(main, "language").SelectedIndex = 1;
        Find<CheckBox>(main, "fast").Checked = true;
        Pump(() => false, 500);
        Assert.Empty(hub.Asked);
        Assert.Equal("ArQ UI " + AppVersion.Version, Find<Label>(main, "updateVersion").Text);
        Assert.Equal((new Localizer("ja").T("updateCheck"), ""), (Find<Button>(main, "updateCheck").Text, Find<Label>(main, "updateNote").Text));
    });

    [Theory]
    [InlineData("newer", "updateAvailable")]
    [InlineData("same", "updateLatest")]
    [InlineData("older", "updateLatest")]
    [InlineData("none", "updateCheckFailed")]
    public void TheButtonSaysWhatThereIs(string release, string key) => WithWindow((main, hub) =>
    {
        var me = ReleaseVersion.Current;
        var there = release switch { "newer" => me with { Minor = me.Minor + 1 }, "older" => new ReleaseVersion(0, 9, 0), _ => me };
        if (release != "none")
            hub.Release(there.ToString());
        Click(main, "updateCheck");
        Assert.False(Find<Button>(main, "updateCheck").Enabled);
        Pump(() => Find<Button>(main, "updateCheck").Enabled);
        Assert.Single(hub.Asked);
        foreach (var (language, i) in Localizer.Languages.Select((l, i) => (l, i)))
        {
            Find<ComboBox>(main, "language").SelectedIndex = i;
            var words = new Localizer(language);
            Assert.Equal(key switch
            {
                "updateAvailable" => words.T(key, there, "0"),
                "updateLatest" => words.T(key, there),
                _ => words.T(key, words.T("updateProblemNetwork") + " (HTTP 404)"),
            }, Find<Label>(main, "updateNote").Text);
        }
        Assert.Equal(release == "newer", Shown(main, "updateApply"));
        Assert.False(Shown(main, "updateCancel"));
    });

    /// <summary>The tests run from a build with its DLLs, which is not a folder an update may replace.</summary>
    [Fact]
    public void AFailureIsInTheWindowAndTheButtonStays() => WithWindow((main, hub) =>
    {
        hub.Release("99.0.0");
        Click(main, "updateCheck");
        Pump(() => Shown(main, "updateApply"));
        Click(main, "updateApply");
        var why = new Localizer("en").T("updateProblemNotPacked");
        // the button comes back a moment before the note is written
        Pump(() => Find<Button>(main, "updateCheck").Enabled && Find<Label>(main, "updateNote").Text.Contains(why));
        Assert.Contains(why, Find<Label>(main, "updateNote").Text);
        Assert.True(Find<Button>(main, "updateCheck").Enabled);
        Assert.True(Shown(main, "updateApply"));
        Assert.Single(hub.Asked);
        Assert.False(main.IsDisposed);
    });

    [Fact]
    public void WhatTheLastUpdateCameToIsShown() => WithWindow((main, hub) =>
    {
        var words = new Localizer("en");
        main.ShowUpdateOutcome(new UpdateOutcome("1.2.3", null, ""));
        Assert.Equal(words.T("updateDone", "1.2.3"), Find<Label>(main, "updateNote").Text);
        main.ShowUpdateOutcome(new UpdateOutcome("1.2.3", UpdateProblem.Swap, "x.dll"));
        Assert.Equal(words.T("updateWentBack", "1.2.3", words.T("updateProblemSwap") + " (x.dll)"), Find<Label>(main, "updateNote").Text);
        Assert.Empty(hub.Asked);
    });

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    static void Click(MainForm main, string name) =>
        typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Find<Button>(main, name), [EventArgs.Empty]);

    /// <summary>Whether it would show: Visible is false for everything in a window that is not open.</summary>
    static bool Shown(MainForm main, string name) =>
        (bool)typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(Find<Control>(main, name), [Enum.ToObject(typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetParameters()[0].ParameterType, 2)])!;

    static void Pump(Func<bool> until, int ms = 10000)
    {
        for (var t = Environment.TickCount64; !until() && Environment.TickCount64 - t < ms; Thread.Sleep(10))
            Application.DoEvents();
    }

    /// <summary>The main window in English, not shown: it starts no engine and opens no port.</summary>
    static void WithWindow(Action<MainForm, FakeGitHub> test) => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-update-");
        try
        {
            var file = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(file, """{"language": "en"}""");
            using var hub = new FakeGitHub();
            using var main = new MainForm(new DataFolder(dir.FullName), hub.Client());
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            test(main, hub);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
