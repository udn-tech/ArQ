using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

/// <summary>The folder "data" in the folder of ArQ UI, and what the version before left in %LOCALAPPDATA%.</summary>
public sealed class DataFolderTests : IDisposable
{
    readonly TempDir temp = new();
    readonly DataFolder data;
    readonly OldDataFolder old;
    readonly string oldRoot;

    public DataFolderTests()
    {
        data = DataFolder.In(Path.Combine(temp.Path, "app"));
        oldRoot = Path.Combine(temp.Path, "local", "ArQ-UI");
        old = new OldDataFolder(oldRoot);
    }

    public void Dispose() => temp.Dispose();

    static readonly string[] OldFiles =
    [
        "settings.json", "settings.json.tmp", "work/sd-server.log", "work/preload.json", "work/arq-ui-error.log", "work/arq-ui-error.log.old",
    ];

    void MakeOld()
    {
        foreach (var file in OldFiles)
            Install.Write(oldRoot, file, "x");
        Directory.CreateDirectory(Path.Combine(oldRoot, "work", "output"));
        new AppSettings { Language = "ja", ModelFolder = "models", ApiKey = "arq_before" }.Save(old.Settings);
    }

    [Fact]
    public void EverythingIsInTheFolderOfArQUI()
    {
        var app = Path.Combine(temp.Path, "app");
        Assert.Equal(Path.Combine(app, "data"), data.Root);
        Assert.All(new[] { data.Settings, data.EngineLog, data.ErrorLog, data.Preload, data.Output }, p => Assert.Equal(data.Root, Path.GetDirectoryName(p)));
        Assert.True(data.CanWrite);
        Assert.True(data.TryMake("gpu-cache"));
        // looking whether it can be written leaves no file
        Assert.Empty(Directory.GetFiles(app, "*", SearchOption.AllDirectories));
    }

    /// <summary>Only the place of the version before may be looked for in %LOCALAPPDATA%.</summary>
    [Fact]
    public void NothingElseAsksForLocalAppData()
    {
        var files = new[] { "ArQ.UI", "ArQ.UI.Core" }
            .SelectMany(p => Directory.GetFiles(Path.Combine(Repo.Root, "ui", p), "*.cs"))
            .Where(f => File.ReadAllText(f).Contains("LocalApplicationData")).Select(Path.GetFileName);
        Assert.Equal(["DataFolder.cs"], files);
    }

    [Fact]
    public void AFolderThatCannotBeWrittenSaysWhy()
    {
        Install.Write(temp.Path, "app/data", "a file where the folder should be");
        Assert.False(data.CanWrite);
        Assert.NotEqual("", data.Problem);
        Assert.False(data.TryMake("gpu-cache"));
        Assert.False(new ErrorLog(data.ErrorLog).Write("window", "x"));
        new RollingLog(data.EngineLog).Add("x");
        // the settings of the version before are used, and stay where they are
        MakeOld();
        Assert.Equal("arq_before", AppSettings.Load(data, old).Settings.ApiKey);
        old.CleanUp(data);
        Assert.True(File.Exists(old.Settings));
    }

    [Fact]
    public void TheCachesOfSdServerFollow()
    {
        var on = EngineLaunch.CacheEnvironment(true);
        Assert.Equal(["ARQ_MOD_CACHE_DIR", "NEO_CACHE_DIR"], on.Keys.Order());
        // relative to the working directory, so that no letter of the user's path goes through the environment
        Assert.All(on.Values, v => Assert.Matches("^[a-z-]+$", v));
        var off = EngineLaunch.CacheEnvironment(false);
        Assert.Equal(("0", "0"), (off["ARQ_MOD_DISK"], off["NEO_CACHE_PERSISTENT"]));
    }

    [Fact]
    public void TheSettingsOfTheVersionBeforeAreInheritedOnce()
    {
        Assert.False(AppSettings.Load(data, old).Inherited);
        MakeOld();
        var (s, inherited) = AppSettings.Load(data, old);
        Assert.True(inherited);
        Assert.Equal(("ja", "models", "arq_before"), (s.Language, s.ModelFolder, s.ApiKey));
        // reading writes nothing: the version before still has its own if the update goes back
        Assert.False(File.Exists(data.Settings));
        old.CleanUp(data);
        Assert.True(File.Exists(old.Settings));
        Assert.False(AppSettings.Load(data, null).Inherited);

        s.Language = "en";
        s.Save(data.Settings);
        (s, inherited) = AppSettings.Load(data, old);
        Assert.Equal((false, "en"), (inherited, s.Language));
    }

    [Fact]
    public void OnlyTheFilesOfArQUIAreCleanedUp()
    {
        MakeOld();
        new AppSettings().Save(data.Settings);
        Install.Write(temp.Path, "local/ArQ/mod-cache/a.arqmod", "other programs use it");
        old.CleanUp(data);
        Assert.False(Directory.Exists(oldRoot));
        Assert.True(File.Exists(Path.Combine(temp.Path, "local", "ArQ", "mod-cache", "a.arqmod")));
        old.CleanUp(data); // nothing there

        MakeOld();
        Install.Write(oldRoot, "notes.txt", "mine");
        Install.Write(oldRoot, "work/output/a_2.png", "mine");
        old.CleanUp(data);
        Assert.Equal(["notes.txt", "work/output/a_2.png"], Install.Read(oldRoot).Keys);
    }
}

public sealed class RollingLogTests : IDisposable
{
    readonly TempDir temp = new();
    readonly string path;

    public RollingLogTests() => path = Path.Combine(temp.Path, "sd-server.log");

    public void Dispose() => temp.Dispose();

    string[] Lines() => new[] { path + ".old", path }.Where(File.Exists).SelectMany(File.ReadAllLines).ToArray();

    [Fact]
    public void NoLineIsLostWhereANewFileBegins()
    {
        const int max = 1000;
        var log = new RollingLog(path, max);
        for (var i = 1; i <= 500; i++)
        {
            log.Add(i.ToString(CultureInfo.InvariantCulture) + " \u884C");
            var numbers = Lines().Select(l => int.Parse(l.Split(' ')[0], CultureInfo.InvariantCulture)).ToArray();
            // the newest lines, without a gap
            Assert.Equal(Enumerable.Range(i - numbers.Length + 1, numbers.Length), numbers);
            Assert.InRange(new FileInfo(path).Length, 1, max);
        }
        Assert.InRange(new FileInfo(path + ".old").Length, max / 2, max);
        Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
    }

    [Fact]
    public void ThirtyMegabytesLeaveTen()
    {
        var log = new RollingLog(path);
        var line = new string('x', 20_000);
        for (var i = 0; i < 1500; i++)
            log.Add(line);
        log.Add("the last line");
        Assert.InRange(Directory.GetFiles(temp.Path).Sum(f => new FileInfo(f).Length), RollingLog.MaxBytes, 2 * RollingLog.MaxBytes);
        Assert.Equal("the last line", Lines()[^1]);
    }

    /// <summary>A program that shows the older file keeps it from being replaced (on Windows): the lines still come.</summary>
    [Fact]
    public void AFileInUseLosesNoLine()
    {
        var log = new RollingLog(path, 100);
        for (var i = 0; i < 20; i++)
            log.Add("before " + i);
        using (File.Open(path + ".old", FileMode.Open, FileAccess.Read, FileShare.Read))
            for (var i = 0; i < 50; i++)
                log.Add("in use " + i);
        Assert.Equal("in use 49", Lines()[^1]);
        if (OperatingSystem.IsWindows())
            Assert.Equal(50, Lines().Count(l => l.StartsWith("in use", StringComparison.Ordinal)));
        log.Add("after");
        log.Add("after");
        Assert.InRange(new FileInfo(path).Length, 1, 100);
    }
}
