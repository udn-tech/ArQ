using System.Diagnostics;
using System.Reflection;
using ArQ.UI.Core;
using ArQ.UI.Tests;

namespace ArQ.UI.WindowTests;

/// <summary>The window and its data folder: the settings of the version before, and a folder that cannot be written.</summary>
public class DataFolderTests
{
    [Fact]
    public void TheSettingsMoveOnceTheWindowIsOpen() => WithFolders((data, old, oldRoot) =>
    {
        new AppSettings { Language = "en", ApiKey = "arq_before" }.Save(old.Settings);
        Install.Write(oldRoot, "work/sd-server.log", "x");
        Install.Write(oldRoot, "notes.txt", "mine");
        var cache = Path.Combine(oldRoot, "..", "ArQ");
        Install.Write(cache, "mod-cache/0123456789abcdef.arqmod", "x");
        using var main = new MainForm(data, oldData: old);
        // the window has not opened yet: the version before could still come back
        Assert.False(File.Exists(data.Settings));
        Assert.True(File.Exists(old.Settings));
        Assert.True(Directory.Exists(cache));
        Call(main, "MoveDataAsync");
        Assert.Equal(("en", "arq_before"), (AppSettings.Load(data.Settings).Language, AppSettings.Load(data.Settings).ApiKey));
        Assert.Equal(["notes.txt"], Install.Read(oldRoot).Keys);
        Assert.False(Directory.Exists(cache));
        Assert.Equal("", Find(main).Text);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public void AFolderThatCannotBeWrittenIsSaidInTheWindow(string language) => WithFolders((data, old, oldRoot) =>
    {
        new AppSettings { Language = language, ApiKey = "arq_before" }.Save(old.Settings);
        File.WriteAllText(data.Root, "a file where the folder should be");
        var cache = Path.Combine(oldRoot, "..", "ArQ");
        Install.Write(cache, "mod-cache/0123456789abcdef.arqmod", "x");
        using var main = new MainForm(data, oldData: old);
        var words = new Localizer(language).T("dataNotKept", data.Root, data.Problem);
        Assert.NotEqual("", data.Problem);
        Assert.Equal(words, Find(main).Text);
        // all of it can be read
        _ = main.Handle;
        main.WorkingArea = () => new Rectangle(0, 0, main.LogicalToDeviceUnits(1920), main.LogicalToDeviceUnits(1040));
        main.OpenAtContent();
        var note = Find(main);
        Assert.InRange(note.Right, 1, note.Parent!.ClientSize.Width);
        Assert.True(note.Height >= TextRenderer.MeasureText(words, note.Font, new Size(note.Width, 0), TextFormatFlags.WordBreak).Height, $"{note.Bounds}");
        // everything goes on: a choice, the engine's log, the move
        ((CheckBox)main.Controls.Find("fast", true).Single()).Checked = true;
        Call(main, "MoveDataAsync");
        using var engine = new EngineManager(AppContext.BaseDirectory, data);
        engine.AddLog("a line");
        Assert.Equal("a line", engine.Tail());
        Assert.Equal(["settings.json"], Install.Read(oldRoot).Keys);
        Assert.Equal("arq_before", AppSettings.Load(old.Settings).ApiKey);
        Assert.False(Directory.Exists(cache));
        // sd-server keeps no cache then, instead of keeping it elsewhere
        var start = StartInfo(engine);
        Assert.Equal(("0", "0"), (start.Environment["ARQ_MOD_DISK"], start.Environment["NEO_CACHE_PERSISTENT"]));
        Assert.True(Directory.Exists(start.WorkingDirectory));
    });

    [Fact]
    public void ADiskThatFillsUpLaterIsSaidUntilItIsWellAgain() => WithFolders((data, _, _) =>
    {
        using var main = new MainForm(data);
        var fast = (CheckBox)main.Controls.Find("fast", true).Single();
        Assert.Equal("", Find(main).Text);
        Directory.CreateDirectory(data.Settings); // the file cannot be written
        fast.Checked = true;
        Assert.Contains(data.Root, Find(main).Text);
        Directory.Delete(data.Settings);
        fast.Checked = false;
        Assert.Equal("", Find(main).Text);
        Assert.True(File.Exists(data.Settings));
    });

    [Fact]
    public void SdServerRunsInTheDataFolder() => WithFolders((data, _, _) =>
    {
        using var engine = new EngineManager(AppContext.BaseDirectory, data);
        var start = StartInfo(engine);
        Assert.Equal(data.Root, start.WorkingDirectory);
        // the driver does not make its folder
        Assert.True(Directory.Exists(Path.Combine(start.WorkingDirectory, start.Environment["NEO_CACHE_DIR"]!)));
        Assert.Equal("mod-cache", start.Environment["ARQ_MOD_CACHE_DIR"]);
        engine.AddLog("a line");
        Assert.Contains("a line", File.ReadAllText(data.EngineLog));
    });

    static Label Find(MainForm main) => (Label)main.Controls.Find("dataNote", true).Single();

    static void Call(MainForm main, string method)
    {
        // no message loop runs here, so what is awaited must not come back through the window
        SynchronizationContext.SetSynchronizationContext(null);
        var task = (Task)typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, [])!;
        Assert.True(task.Wait(TimeSpan.FromSeconds(20)));
    }

    static ProcessStartInfo StartInfo(EngineManager engine) =>
        (ProcessStartInfo)typeof(EngineManager).GetMethod("StartInfo", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(engine, [Path.Combine(AppContext.BaseDirectory, "sd-server.exe"), Array.Empty<string>()])!;

    static void WithFolders(Action<DataFolder, OldDataFolder, string> test) => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-data-");
        try
        {
            var local = Path.Combine(dir.FullName, "local");
            Directory.CreateDirectory(Path.Combine(dir.FullName, "app"));
            test(DataFolder.In(Path.Combine(dir.FullName, "app")), new OldDataFolder(local), Path.Combine(local, "ArQ-UI"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
