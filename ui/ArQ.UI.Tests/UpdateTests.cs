using System.Diagnostics;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("v1.10.0", "1.9.0", 1)]
    [InlineData("1.9.0", "v1.10.0", -1)]
    [InlineData("v2.0.0", "1.99.99", 1)]
    [InlineData("v1.9.10", "1.9.9", 1)]
    [InlineData("v1.9.0", "1.9.0", 0)]
    public void ComparesAsNumbers(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(ReleaseVersion.Parse(a)!.CompareTo(ReleaseVersion.Parse(b))));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1.9")]
    [InlineData("v1.9.0-beta")]
    [InlineData("v1.9.0\n")]
    [InlineData("../1.9.0")]
    [InlineData("v99999999999.0.0")]
    public void OtherFormsAreNotVersions(string? text) => Assert.Null(ReleaseVersion.Parse(text));

    [Fact]
    public void TheOwnVersionCanBeRead() => Assert.Equal(AppVersion.Version, ReleaseVersion.Current.ToString());
}

/// <summary>The check and the update up to the point where ArQ UI closes, against the fake GitHub.</summary>
public class UpdateSessionTests : IDisposable
{
    readonly TempDir temp = new();
    readonly FakeGitHub hub = new();
    readonly RunGate runs = new();
    readonly Host host = new();
    readonly UpdateFolder folder;
    readonly List<UpdateStep> steps = [];

    public UpdateSessionTests() => folder = Install.Make(temp.Path, "1.9.0");

    public void Dispose()
    {
        hub.Dispose();
        temp.Dispose();
    }

    sealed class Host : IUpdateHost
    {
        public int Started, Closed;
        public Exception? Fails;

        public List<ProcessRef> Processes() => [new(1, DateTime.UtcNow)];

        public void StartUpdater(UpdateFolder folder)
        {
            if (Fails != null)
                throw Fails;
            Started++;
        }

        public void Close() => Closed++;
    }

    UpdateSession Session(UpdateClient? client = null)
    {
        var s = new UpdateSession(client ?? hub.Client(), folder, runs, host, ReleaseVersion.Parse("1.9.0"));
        s.Changed += () =>
        {
            lock (steps)
                if (steps.Count == 0 || steps[^1] != s.Step)
                    steps.Add(s.Step);
        };
        return s;
    }

    /// <summary>Failed for this reason; nothing was started, and the folder is as it was, without .arq-update.</summary>
    void AssertUntouched(UpdateSession s, UpdateProblem? problem)
    {
        Assert.Equal((problem == null ? UpdateStep.Cancelled : UpdateStep.Failed, problem), (s.Step, s.Error?.Problem));
        Assert.Equal((0, 0), (host.Started, host.Closed));
        Install.AssertIs(temp.Path, "1.9.0");
        Assert.False(folder.Exists);
        Assert.False(runs.Closed);
    }

    [Fact]
    public async Task NothingIsAskedBeforeTheButton()
    {
        hub.Release("1.10.0");
        var s = Session();
        await Task.Delay(300);
        await s.ApplyAsync(); // without a check there is nothing to download either
        Assert.Empty(hub.Asked);
        Assert.Equal((UpdateStep.Idle, false), (s.Step, s.HasNewer));
    }

    [Fact]
    public async Task ACheckOnlyAsksForTheVersion()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        Assert.Equal((UpdateStep.Available, "1.10.0", (long)hub.Zip.Length), (s.Step, s.Release!.Version.ToString(), s.Release.Bytes));
        var asked = Assert.Single(hub.Asked);
        Assert.StartsWith("/latest | ", asked);
        // nothing about the PC, the user or the version
        Assert.Contains("User-Agent: ArQ-UI |", asked + " |");
        Assert.DoesNotContain(Environment.UserName, asked);
        Assert.DoesNotContain("1.9.0", asked);
        Assert.False(folder.Exists);
    }

    [Theory]
    [InlineData("1.9.0")]
    [InlineData("1.8.5")]
    public async Task TheSameOrAnOlderOneIsTheNewest(string version)
    {
        hub.Release(version, withSha: false);
        var s = Session();
        await s.CheckAsync();
        Assert.Equal((UpdateStep.Latest, false), (s.Step, s.HasNewer));
        await s.ApplyAsync();
        Assert.Single(hub.Asked);
        Assert.Equal(0, host.Closed);
    }

    [Theory]
    [InlineData(404, "{}", UpdateProblem.Network)]
    [InlineData(500, "", UpdateProblem.Network)]
    [InlineData(403, "{}", UpdateProblem.Limited)]
    [InlineData(429, "{}", UpdateProblem.Limited)]
    [InlineData(200, "<html>", UpdateProblem.BadAnswer)]
    [InlineData(200, "[]", UpdateProblem.BadAnswer)]
    [InlineData(200, """{"tag_name": "nightly", "assets": []}""", UpdateProblem.BadAnswer)]
    [InlineData(200, """{"tag_name": "v1.10.0", "assets": []}""", UpdateProblem.NoFiles)]
    public async Task ACheckThatFailsSaysWhy(int status, string body, UpdateProblem expected)
    {
        hub.Page("/latest", body, status);
        var s = Session();
        await s.CheckAsync();
        Assert.False(s.HasNewer);
        AssertUntouched(s, expected);
    }

    [Fact]
    public async Task WithoutANetworkTheCheckFails()
    {
        var client = hub.Client();
        hub.Dispose();
        var s = Session(client);
        await s.CheckAsync();
        AssertUntouched(s, UpdateProblem.Network);
    }

    [Fact]
    public async Task AnUpdateIsReadyAndClosesArQUI()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        Assert.Equal([UpdateStep.Checking, UpdateStep.Available, UpdateStep.Downloading, UpdateStep.Unpacking, UpdateStep.Closing], steps);
        Assert.Equal((1, 1), (host.Started, host.Closed));
        Assert.True(runs.Closed); // no image begins any more
        Assert.Equal(["/latest", "/dl/v1.10.0/ArQ-UI-v1.10.0-windows-x64.zip.sha256", "/dl/v1.10.0/ArQ-UI-v1.10.0-windows-x64.zip"], hub.Asked.Select(a => a.Split(" | ")[0]));
        // the files of ArQ UI are still the ones from before; the new ones lie ready
        Install.AssertIs(temp.Path, "1.9.0");
        Assert.Equal(new SortedDictionary<string, string>(Install.Files("1.10.0"), StringComparer.Ordinal), Install.Read(folder.New));
        Assert.Equal("exe 1.9.0", File.ReadAllText(folder.UpdaterExe));
        Assert.False(File.Exists(folder.Zip));
        var plan = UpdatePlan.Load(folder.PlanFile)!;
        Assert.Equal(("1.9.0", "1.10.0", UpdatePhase.Ready, 1), (plan.From, plan.To, plan.Phase, plan.Processes.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AZipWithAnotherSha256IsThrownAway(bool alsoInTheDigest)
    {
        var wrong = new string('a', 64);
        hub.Release("1.10.0", sha: wrong, digest: alsoInTheDigest ? null : new string('b', 64));
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        AssertUntouched(s, UpdateProblem.Sha256);
        Assert.True(s.HasNewer); // the button stays, to try again
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123  ArQ-UI-v1.10.0-windows-x64.zip")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  ArQ-UI-v1.9.0-windows-x64.zip")]
    public async Task AnUnreadableSha256FileIsNotTrusted(string text)
    {
        hub.Release("1.10.0");
        hub.Page("/dl/v1.10.0/ArQ-UI-v1.10.0-windows-x64.zip.sha256", text);
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        AssertUntouched(s, UpdateProblem.Sha256);
    }

    [Fact]
    public async Task ADownloadCutOffCanBeTriedAgain()
    {
        hub.Release("1.10.0", send: 100_000);
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        AssertUntouched(s, UpdateProblem.CutOff);
        hub.Release("1.10.0");
        await s.ApplyAsync();
        Assert.Equal((UpdateStep.Closing, 1), (s.Step, host.Closed));
    }

    [Fact]
    public async Task ASilentDownloadIsCutOff()
    {
        hub.Release("1.10.0");
        hub.Hold = new();
        var s = Session(new UpdateClient(null, hub.Url + "/latest", hub.Url + "/dl", TimeSpan.FromSeconds(1)));
        await s.CheckAsync();
        await s.ApplyAsync();
        hub.Hold.SetResult();
        AssertUntouched(s, UpdateProblem.CutOff);
    }

    [Fact]
    public async Task CancellingADownloadLeavesNothing()
    {
        hub.Release("1.10.0");
        hub.Hold = new();
        var s = Session();
        await s.CheckAsync();
        var update = s.ApplyAsync();
        await Until(() => s.Downloaded > 0);
        Assert.True(s.CanCancel);
        s.Cancel();
        await update;
        hub.Hold.SetResult();
        AssertUntouched(s, null);
        Assert.True(s.HasNewer);
    }

    [Fact]
    public async Task ItWaitsForTheImagesBeingMade()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        IDisposable first = runs.Enter(), second = runs.Enter();
        var update = s.ApplyAsync();
        await Until(() => s.Step == UpdateStep.Waiting);
        first.Dispose();
        first.Dispose(); // twice counts once
        await Task.Delay(700);
        Assert.Equal((UpdateStep.Waiting, 0), (s.Step, host.Started));
        runs.Enter().Dispose(); // more images can be made while it waits
        second.Dispose();
        await update;
        Assert.Equal((UpdateStep.Closing, 1, 1), (s.Step, host.Started, host.Closed));
        Assert.Equal(503, Assert.Throws<ApiException>(runs.Enter).Status);
    }

    [Fact]
    public async Task ClosingTheWindowWhileItWaitsCancels()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        using var image = runs.Enter();
        var update = s.ApplyAsync();
        await Until(() => s.Step == UpdateStep.Waiting);
        await s.StopAsync(TimeSpan.FromSeconds(5));
        await update;
        AssertUntouched(s, null);
    }

    [Fact]
    public async Task AFolderThatCannotBeWrittenStopsBeforeTheDownload()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        // a file where the folder has to go: it cannot be made, as in a folder without the rights
        File.WriteAllText(folder.Root, "");
        await s.ApplyAsync();
        File.Delete(folder.Root);
        AssertUntouched(s, UpdateProblem.NotWritable);
        Assert.Single(hub.Asked);
    }

    [Fact]
    public async Task ABuildForDevelopmentIsNotReplaced()
    {
        hub.Release("1.10.0");
        var s = Session();
        await s.CheckAsync();
        File.WriteAllText(Path.Combine(temp.Path, "ArQ-UI.dll"), "");
        await s.ApplyAsync();
        File.Delete(Path.Combine(temp.Path, "ArQ-UI.dll"));
        AssertUntouched(s, UpdateProblem.NotPacked);
    }

    [Fact]
    public async Task AnUpdaterThatDoesNotStartLeavesArQUIOpen()
    {
        hub.Release("1.10.0");
        host.Fails = new System.ComponentModel.Win32Exception(5);
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        AssertUntouched(s, UpdateProblem.Start);
        runs.Enter().Dispose();
    }

    [Theory]
    [InlineData("ArQ-UI/../notes.txt")]
    [InlineData("ArQ-UI/engine/..\\..\\notes.txt")]
    [InlineData("ArQ-UI/C:/path/to/notes.txt")]
    [InlineData("ArQ-UI//notes.txt")]
    [InlineData("ArQ-UI/.arq-update/plan.json")]
    [InlineData("ArQ-UI/arq-ui.EXE")]
    [InlineData("notes.txt")]
    [InlineData("ArQ-UI")]
    [InlineData("ArQ-UI-2/notes.txt")]
    [InlineData("arq-ui/notes.txt")]
    [InlineData("/ArQ-UI/notes.txt")]
    [InlineData("../ArQ-UI/notes.txt")]
    [InlineData("ArQ-UI/data/settings.json")]
    [InlineData("ArQ-UI/DATA/settings.json")]
    public void AZipWithOtherPathsIsRefused(string path)
    {
        var name = "ArQ-UI/";
        AssertBadZip(FakeGitHub.MakeZip(new() { [name + "ArQ-UI.exe"] = "x", [name + "engine/sd-server.exe"] = "x", [path] = "evil" }));
        Assert.DoesNotContain(Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories), f => File.ReadAllText(f) == "evil");
    }

    /// <summary>Only the name without a version is taken, also not the one of the zips up to v1.12.1.</summary>
    [Theory]
    [InlineData("ArQ-UI-v1.10.0-windows-x64")]
    [InlineData("ArQ")]
    public async Task AZipWithAnotherTopFolderIsRefused(string top)
    {
        hub.Release("1.10.0", top: top);
        var s = Session();
        await s.CheckAsync();
        await s.ApplyAsync();
        AssertUntouched(s, UpdateProblem.BadZip);
    }

    [Theory]
    [InlineData("ArQ-UI.exe")]
    [InlineData("engine/sd-server.exe")]
    public void AZipWithoutArQUIOrAnEngineIsRefused(string only) =>
        AssertBadZip(FakeGitHub.MakeZip(new() { ["ArQ-UI/" + only] = "x" }));

    [Fact]
    public void SomethingElseThanAZipIsRefused() => AssertBadZip("not a zip"u8.ToArray());

    void AssertBadZip(byte[] zip)
    {
        folder.Prepare();
        File.WriteAllBytes(folder.Zip, zip);
        var e = Assert.Throws<UpdateException>(() => folder.Unpack(default));
        Assert.Equal(UpdateProblem.BadZip, e.Problem);
        Install.AssertIs(temp.Path, "1.9.0");
    }

    static async Task Until(Func<bool> yes)
    {
        for (var i = 0; i < 500 && !yes(); i++)
            await Task.Delay(20);
        Assert.True(yes());
    }
}

/// <summary>Replacing the files and going back, in a folder of its own. The programs opened are short commands of the OS.</summary>
public class UpdateSwapTests : IDisposable
{
    readonly TempDir temp = new();
    readonly UpdateFolder folder;
    readonly List<string> opened = [];
    readonly List<Process> processes = [];
    readonly List<string> errors = [];

    public UpdateSwapTests()
    {
        folder = Install.Make(temp.Path, "1.9.0");
        folder.Prepare();
        foreach (var (name, text) in Install.Files("1.10.0"))
            Install.Write(folder.New, name, text);
    }

    public void Dispose()
    {
        foreach (var p in processes)
        {
            if (!p.HasExited)
                p.Kill();
            p.Dispose();
        }
        temp.Dispose();
    }

    void Plan(params ProcessRef[] wait) =>
        new UpdatePlan { From = "1.9.0", To = "1.10.0", Processes = [.. wait] }.Save(folder.PlanFile);

    UpdatePlan Now => UpdatePlan.Load(folder.PlanFile)!;

    Process Command(bool stays)
    {
        var p = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", stays ? "-n 60 127.0.0.1" : "-n 1 127.0.0.1") { RedirectStandardOutput = true }
            : new ProcessStartInfo("sleep", stays ? "60" : "0"))!;
        if (stays)
            processes.Add(Process.GetProcessById(p.Id)); // the updater disposes its own
        return p;
    }

    /// <summary>The updater. A version in opens opens its window, one in ends ends at once.</summary>
    UpdateRunner Runner(string opens = "", string ends = "", TimeSpan? start = null) => new(folder, exe =>
    {
        var version = File.ReadAllText(exe)["exe ".Length..];
        opened.Add(version);
        if (version != opens)
            return version == ends ? Command(stays: false) : throw new System.ComponentModel.Win32Exception(193);
        UpdateStart.SayStarted(folder);
        return Command(stays: true);
    }, (_, e) => errors.Add(e?.ToString() ?? ""))
    {
        ExitTime = TimeSpan.FromSeconds(1), LockTime = TimeSpan.FromSeconds(1), StartTime = start ?? TimeSpan.FromSeconds(20),
    };

    UpdateOutcome? Read() => UpdateStart.Read(folder, (_, e) => errors.Add(e?.ToString() ?? ""), TimeSpan.FromSeconds(1));

    [Fact]
    public async Task TheNewVersionTakesThePlaceAndOpens()
    {
        Plan();
        Assert.True(Runner(opens: "1.10.0").Run());
        Assert.Equal(["1.10.0"], opened);
        // what the zip does not have is still there, also a file that only the version before had
        Install.AssertIs(temp.Path, "1.10.0", before: "1.9.0");
        Assert.Equal(UpdatePhase.Done, Now.Phase);
        Assert.Equal(new UpdateOutcome("1.10.0", null, ""), Read());
        await UpdateStart.CleanUpAsync(folder, () => false, default);
        Assert.False(folder.Exists);
        Assert.Null(Read());
        Install.AssertIs(temp.Path, "1.10.0", before: "1.9.0");
        Assert.Empty(errors);
    }

    [Fact]
    public void ItWaitsForArQUIAndTheServerToEnd()
    {
        var running = Command(stays: true);
        Plan(ProcessRef.Of(running));
        Assert.True(Runner(opens: "1.10.0").Run());
        // it is neither stopped nor replaced under its feet
        Assert.False(running.HasExited);
        Assert.Empty(opened);
        Install.AssertIs(temp.Path, "1.9.0");
        Assert.Equal((UpdatePhase.Ready, UpdateProblem.StillRunning), (Now.Phase, Now.Problem));
        Assert.Equal(UpdateProblem.StillRunning, Read()!.Problem);
        running.Kill();
        running.WaitForExit();
        Assert.True(Runner(opens: "1.10.0").Run());
        Assert.Equal(["1.10.0"], opened);
    }

    [Fact]
    public void AnotherProcessWithTheSameIdIsNotWaitedFor()
    {
        var other = Command(stays: true);
        Assert.False(ProcessRef.Of(other).WaitForExit(TimeSpan.Zero));
        Assert.True(new ProcessRef(other.Id, DateTime.UtcNow.AddHours(-1)).WaitForExit(TimeSpan.Zero));
    }

    [Fact]
    public void AFileThatCannotBeReplacedBringsEverythingBack()
    {
        Plan();
        // a folder of the user where the new version has a file
        File.Delete(Path.Combine(temp.Path, "filler.bin"));
        Install.Write(temp.Path, "filler.bin/notes.txt", "mine");
        var before = Install.Read(temp.Path);
        Assert.True(Runner(opens: "1.9.0").Run());
        Assert.Equal(["1.9.0"], opened);
        Assert.Equal(before, Install.Read(temp.Path));
        Assert.Equal((UpdatePhase.RolledBack, UpdateProblem.Swap), (Now.Phase, Now.Problem));
        Assert.Equal(("1.10.0", UpdateProblem.Swap), (Read()!.To, Read()!.Problem));
    }

    /// <summary>A DLL that another program has open (only Windows keeps it from being moved).</summary>
    [Fact]
    public void AFileInUseBringsEverythingBack()
    {
        if (!OperatingSystem.IsWindows())
            return;
        foreach (var file in new[] { "engine/sd-server.exe", "ArQ-UI.exe" })
        {
            Plan();
            using (File.Open(Path.Combine(temp.Path, file), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.True(Runner(opens: "1.9.0").Run());
            Install.AssertIs(temp.Path, "1.9.0");
            Assert.Equal((UpdatePhase.RolledBack, UpdateProblem.Swap), (Now.Phase, Now.Problem));
        }
        Assert.Equal(["1.9.0", "1.9.0"], opened);
    }

    [Fact]
    public void AFileInUseForAMomentIsWaitedFor()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Plan();
        var file = File.Open(Path.Combine(temp.Path, "engine/dnnl.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Delay(400).ContinueWith(_ => file.Dispose());
        Assert.True(Runner(opens: "1.10.0").Run());
        Assert.Equal(["1.10.0"], opened);
    }

    [Theory]
    [InlineData("1.10.0")] // it ends without a window
    [InlineData("")] // Windows refuses to start it
    public void ANewVersionThatDoesNotStartGoesBack(string ends)
    {
        Plan();
        Assert.True(Runner(opens: "1.9.0", ends: ends).Run());
        Assert.Equal(["1.10.0", "1.9.0"], opened);
        Install.AssertIs(temp.Path, "1.9.0");
        Assert.Equal(new UpdateOutcome("1.10.0", UpdateProblem.Start, "ArQ UI 1.10.0"), Read());
    }

    [Fact]
    public void WhenNothingCanBeOpenedItSaysSo()
    {
        Plan();
        Assert.False(Runner().Run());
        Install.AssertIs(temp.Path, "1.9.0");
    }

    /// <summary>The PC goes off after any number of files: the next start of ArQ UI puts it right.</summary>
    [Fact]
    public void AnUpdateCutShortIsPutRightAtTheNextStart()
    {
        var all = UpdateSwap.ListFiles(folder);
        Assert.Equal("ArQ-UI.exe", all[^1]);
        for (var done = 0; done <= all.Count; done++)
        {
            using var t = new TempDir();
            var f = Install.Make(t.Path, "1.9.0");
            f.Prepare();
            foreach (var (name, text) in Install.Files("1.10.0"))
                Install.Write(f.New, name, text);
            new UpdatePlan { To = "1.10.0", Files = all, Phase = UpdatePhase.Swapping }.Save(f.PlanFile);
            new UpdateSwap(f, TimeSpan.Zero).Replace(all.Take(done));
            // ... and between the two renames of the next file
            if (done < all.Count - 1 && File.Exists(Path.Combine(t.Path, all[done])))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(f.Old, all[done]))!);
                File.Move(Path.Combine(t.Path, all[done]), Path.Combine(f.Old, all[done]));
            }
            Assert.True(File.Exists(Path.Combine(t.Path, "ArQ-UI.exe")));
            var outcome = UpdateStart.Read(f, (_, _) => { }, TimeSpan.Zero);
            if (done == all.Count)
            {
                Assert.Null(outcome!.Problem);
                Install.AssertIs(t.Path, "1.10.0", before: "1.9.0");
            }
            else
            {
                Assert.Equal(UpdateProblem.Swap, outcome!.Problem);
                Install.AssertIs(t.Path, "1.9.0");
            }
        }
    }

    [Fact]
    public async Task OldFilesThatCouldNotBePutBackAreKept()
    {
        new UpdatePlan { To = "1.10.0", Files = ["engine/dnnl.dll"], Phase = UpdatePhase.Swapping, Problem = UpdateProblem.Swap }.Save(folder.PlanFile);
        // the old file waits in "old", and a folder is in its place
        Install.Write(folder.Old, "engine/dnnl.dll", "dnnl 1.9.0");
        File.Delete(Path.Combine(folder.New, "engine/dnnl.dll"));
        File.Delete(Path.Combine(temp.Path, "engine/dnnl.dll"));
        Install.Write(temp.Path, "engine/dnnl.dll/x", "");
        var outcome = Read()!;
        Assert.Equal(UpdateProblem.Swap, outcome.Problem);
        Assert.Contains("engine/dnnl.dll", outcome.Detail);
        await UpdateStart.CleanUpAsync(folder, () => false, default);
        Assert.Equal(UpdateProblem.Swap, Assert.Throws<UpdateException>(folder.Prepare).Problem);
        Assert.True(File.Exists(Path.Combine(folder.Old, "engine/dnnl.dll")));
        // once the way is free, the next start puts it back
        Directory.Delete(Path.Combine(temp.Path, "engine/dnnl.dll"), true);
        Read();
        Install.AssertIs(temp.Path, "1.9.0");
    }

    [Fact]
    public async Task TheCleanUpWaitsForTheUpdater()
    {
        Plan();
        var asked = 0;
        var clean = UpdateStart.CleanUpAsync(folder, () => ++asked < 3, default);
        Assert.True(folder.Exists);
        await clean;
        Assert.False(folder.Exists);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void WithoutTheFolderNothingHappens()
    {
        folder.Delete();
        Assert.Null(Read());
        UpdateStart.SayStarted(folder);
        Assert.False(folder.Exists);
        Install.AssertIs(temp.Path, "1.9.0");
    }
}
