using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArQ.UI.Core;

/// <summary>How far an update has come. Kept in plan.json, so that a PC that went off in the middle can be put right.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UpdatePhase>))]
public enum UpdatePhase
{
    /// <summary>Everything is ready; no file of ArQ UI has been touched.</summary>
    Ready,
    /// <summary>Files are being replaced (or being put back).</summary>
    Swapping,
    /// <summary>All files are the new ones; the new version has not opened its window yet.</summary>
    Swapped,
    Done,
    /// <summary>The files are the ones from before; Problem says why.</summary>
    RolledBack,
}

/// <summary>A process to wait for. The start time tells it from a later one with the same id.</summary>
public sealed record ProcessRef(int Id, DateTime StartedUtc)
{
    public static ProcessRef Of(Process p) => new(p.Id, p.StartTime.ToUniversalTime());

    /// <summary>True when it has ended within the time. Never stops it.</summary>
    public bool WaitForExit(TimeSpan time)
    {
        try
        {
            using var p = Process.GetProcessById(Id);
            // the ticks of a start time do not survive JSON on every OS to the last digit
            return (p.StartTime.ToUniversalTime() - StartedUtc).Duration() > TimeSpan.FromMilliseconds(100) || p.WaitForExit(time);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>What the updater has to do and how far it is.</summary>
public sealed class UpdatePlan
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /// <summary>ArQ UI and the sd-server it started: they must have ended before a file is touched.</summary>
    public List<ProcessRef> Processes { get; set; } = [];
    public UpdatePhase Phase { get; set; } = UpdatePhase.Ready;

    /// <summary>The files of the new version, with / between folders. ArQ-UI.exe is the last one.</summary>
    public List<string> Files { get; set; } = [];
    public UpdateProblem? Problem { get; set; }
    public string Detail { get; set; } = "";

    public static UpdatePlan? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<UpdatePlan>(File.ReadAllText(path), AppSettings.Json) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, AppSettings.Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Puts the new files in place, and the old ones back. Only files that are in the new version are touched: settings,
/// images and whatever else lies in the folder stay. What has been done is read from where the files are, so both ways can
/// be run again after they were cut short.</summary>
/// <param name="patience">How long a file may stay locked (a virus scanner looking at it) before that is a failure.</param>
public sealed class UpdateSwap(UpdateFolder folder, TimeSpan patience)
{
    /// <summary>The files of the new version, ArQ-UI.exe last: while the exe is the old one, the update is not finished.</summary>
    public static List<string> ListFiles(UpdateFolder folder) =>
        Directory.EnumerateFiles(folder.New, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder.New, f).Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(IsExe).ThenBy(f => f, StringComparer.Ordinal).ToList();

    static bool IsExe(string file) => file.Equals(UpdateFolder.ExeName, StringComparison.OrdinalIgnoreCase);

    static string In(string root, string file) => Path.Combine([root, .. file.Split('/')]);

    public void Replace(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            string from = In(folder.New, file), to = In(folder.AppDir, file), old = In(folder.Old, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            if (IsExe(file))
            {
                // in one step, so that there is an ArQ-UI.exe to open at any moment
                Patiently(() => File.Copy(to, old, overwrite: true));
                Patiently(() => File.Move(from, to, overwrite: true));
                continue;
            }
            if (File.Exists(to))
                Patiently(() => File.Move(to, old));
            Patiently(() => File.Move(from, to));
        }
    }

    /// <summary>Puts every old file back. Goes on after a file that cannot be put back; those are returned.</summary>
    public List<string> PutBack(IEnumerable<string> files)
    {
        var left = new List<string>();
        foreach (var file in files.Reverse())
        {
            string from = In(folder.New, file), to = In(folder.AppDir, file), old = In(folder.Old, file);
            try
            {
                var replaced = !File.Exists(from);
                if (IsExe(file))
                {
                    if (replaced && File.Exists(old))
                        Patiently(() => File.Move(old, to, overwrite: true));
                    continue;
                }
                if (replaced && File.Exists(to))
                    Patiently(() => File.Move(to, from));
                if (File.Exists(old))
                    Patiently(() => File.Move(old, to));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add(file);
            }
        }
        return left;
    }

    void Patiently(Action move)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                move();
                return;
            }
            catch (Exception e) when (e is IOException and not (DirectoryNotFoundException or FileNotFoundException) or UnauthorizedAccessException)
            {
                if (watch.Elapsed >= patience)
                    throw;
                Thread.Sleep(250);
            }
        }
    }
}

/// <summary>What the updater does: the copy of ArQ-UI.exe in .arq-update, started by ArQ UI just before it closes.</summary>
/// <param name="start">Opens ArQ-UI.exe.</param>
public sealed class UpdateRunner(UpdateFolder folder, Func<string, Process?> start, Action<string, object?> log)
{
    /// <summary>For ArQ UI and its sd-server to end, for a locked file, and for the new version to open its window.</summary>
    public TimeSpan ExitTime { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan LockTime { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan StartTime { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Replaces the files and opens ArQ UI again: the new version, or the one from before when anything failed.
    /// False when no ArQ UI could be opened.</summary>
    public bool Run()
    {
        var plan = UpdatePlan.Load(folder.PlanFile);
        if (plan is not { Phase: UpdatePhase.Ready })
        {
            log("update", $"no plan in {folder.PlanFile}");
            return false;
        }
        if (!plan.Processes.All(p => p.WaitForExit(ExitTime)))
        {
            // it may still be open, so do not open another one
            Note(plan, UpdatePhase.Ready, UpdateProblem.StillRunning, string.Join(", ", plan.Processes.Select(p => p.Id)));
            return true;
        }
        var exe = Path.Combine(folder.AppDir, UpdateFolder.ExeName);
        try
        {
            plan.Files = UpdateSwap.ListFiles(folder);
            plan.Phase = UpdatePhase.Swapping;
            plan.Save(folder.PlanFile); // not a file is touched unless this is on the disk
            new UpdateSwap(folder, LockTime).Replace(plan.Files);
            Note(plan, UpdatePhase.Swapped);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log("update", e);
            PutBack(plan, UpdateProblem.Swap, e.Message);
            return TryStart(exe) != null;
        }
        using var app = TryStart(exe);
        if (app != null && Opened(app))
        {
            Note(plan, UpdatePhase.Done);
            return true;
        }
        PutBack(plan, UpdateProblem.Start, $"ArQ UI {plan.To}");
        return TryStart(exe) != null;
    }

    /// <summary>True when the new version has opened its window, or at least still runs after the time.</summary>
    bool Opened(Process app)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < StartTime)
        {
            if (File.Exists(folder.StartedFile))
                return true;
            if (app.WaitForExit(200))
                return File.Exists(folder.StartedFile);
        }
        return true;
    }

    Process? TryStart(string exe)
    {
        try
        {
            return start(exe);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            log("update", e);
            return null;
        }
    }

    void PutBack(UpdatePlan plan, UpdateProblem problem, string detail)
    {
        Note(plan, UpdatePhase.Swapping, problem, detail);
        var left = new UpdateSwap(folder, LockTime).PutBack(plan.Files);
        if (left.Count == 0)
            Note(plan, UpdatePhase.RolledBack, problem, detail);
        else
            log("update", "not put back: " + string.Join(", ", left));
    }

    void Note(UpdatePlan plan, UpdatePhase phase, UpdateProblem? problem = null, string detail = "")
    {
        (plan.Phase, plan.Problem, plan.Detail) = (phase, problem, detail);
        UpdateStart.TrySave(plan, folder, log);
    }
}

/// <summary>What the last update came to, for the window. Problem is null when To is running now.</summary>
public sealed record UpdateOutcome(string To, UpdateProblem? Problem, string Detail);

/// <summary>What ArQ UI does about an update when it opens.</summary>
public static class UpdateStart
{
    /// <summary>Before the engine starts: reads how the last update ended, and finishes going back when the updater was
    /// stopped in the middle (the PC went off). Null when there was none. Does nothing without the folder.</summary>
    public static UpdateOutcome? Read(UpdateFolder folder, Action<string, object?> log, TimeSpan? lockTime = null)
    {
        if (UpdatePlan.Load(folder.PlanFile) is not { } plan)
            return null;
        if (plan.Phase is UpdatePhase.Swapped or UpdatePhase.Done)
            return new UpdateOutcome(plan.To, null, "");
        var problem = plan.Problem ?? (plan.Phase == UpdatePhase.Ready ? UpdateProblem.Start : UpdateProblem.Swap);
        if (plan.Phase != UpdatePhase.Swapping)
            return new UpdateOutcome(plan.To, problem, plan.Detail);
        // ArQ-UI.exe is the last file: when it is in place and nothing had failed, the update was complete
        if (plan.Problem == null && plan.Files.Count > 0 && plan.Files.All(f => !File.Exists(Path.Combine([folder.New, .. f.Split('/')]))))
        {
            plan.Phase = UpdatePhase.Done;
            TrySave(plan, folder, log);
            return new UpdateOutcome(plan.To, null, "");
        }
        var left = new UpdateSwap(folder, lockTime ?? TimeSpan.FromSeconds(5)).PutBack(plan.Files);
        if (left.Count > 0)
        {
            log("update", "not put back: " + string.Join(", ", left));
            return new UpdateOutcome(plan.To, UpdateProblem.Swap, string.Join(", ", left) + " <- " + folder.Old);
        }
        (plan.Phase, plan.Problem) = (UpdatePhase.RolledBack, problem);
        TrySave(plan, folder, log);
        return new UpdateOutcome(plan.To, problem, plan.Detail);
    }

    /// <summary>Not being able to write it is no reason to stop: where the files are says the same.</summary>
    internal static void TrySave(UpdatePlan plan, UpdateFolder folder, Action<string, object?> log)
    {
        try
        {
            plan.Save(folder.PlanFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log("update", e);
        }
    }

    /// <summary>Tells the updater that the window is open.</summary>
    public static void SayStarted(UpdateFolder folder)
    {
        try
        {
            if (folder.Exists)
                File.WriteAllText(folder.StartedFile, AppVersion.Version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes .arq-update once the updater has ended. Keeps it while old files wait in it to be put back.</summary>
    public static async Task CleanUpAsync(UpdateFolder folder, Func<bool> updaterRuns, CancellationToken ct)
    {
        for (var i = 0; i < 240 && folder.Exists; i++)
        {
            if (!updaterRuns())
            {
                if (UpdatePlan.Load(folder.PlanFile) is { Phase: UpdatePhase.Swapping })
                    return;
                try
                {
                    folder.Delete();
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // the updater's exe is let go a moment after it ended
                }
            }
            await Task.Delay(500, ct);
        }
    }
}
