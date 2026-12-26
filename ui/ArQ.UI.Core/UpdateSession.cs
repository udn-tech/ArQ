namespace ArQ.UI.Core;

/// <summary>Lets an update begin only while no image is being made, and no image once it has begun (from the window or
/// the API).</summary>
public sealed class RunGate
{
    readonly object gate = new();
    int runs;
    bool closed;

    public bool Closed
    {
        get
        {
            lock (gate)
                return closed;
        }
    }

    /// <summary>One more run (made or waiting its turn). Dispose it at the end. Refused with 503 after TryClose.</summary>
    public IDisposable Enter()
    {
        lock (gate)
        {
            if (closed)
                throw new ApiException("ArQ UI is about to close for an update", 503);
            runs++;
        }
        return new Run(this);
    }

    /// <summary>False while there are runs.</summary>
    public bool TryClose()
    {
        lock (gate)
        {
            if (runs > 0)
                return false;
            return closed = true;
        }
    }

    public void Open()
    {
        lock (gate)
            closed = false;
    }

    sealed class Run(RunGate owner) : IDisposable
    {
        RunGate? owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is { } o)
                lock (o.gate)
                    o.runs--;
        }
    }
}

public enum UpdateStep
{
    /// <summary>Nothing was asked yet.</summary>
    Idle,
    Checking,
    Latest,
    /// <summary>There is a newer version. Nothing is downloaded before ApplyAsync.</summary>
    Available,
    Downloading,
    Unpacking,
    /// <summary>Ready to replace the files; waits for the images being made.</summary>
    Waiting,
    /// <summary>The updater is started and ArQ UI closes.</summary>
    Closing,
    Failed,
    Cancelled,
}

/// <summary>What an update needs from the window.</summary>
public interface IUpdateHost
{
    /// <summary>ArQ UI and the sd-server it started.</summary>
    List<ProcessRef> Processes();

    /// <summary>Starts the updater. Throws when it does not start.</summary>
    void StartUpdater(UpdateFolder folder);

    /// <summary>Closes ArQ UI, and with it the sd-server it started.</summary>
    void Close();
}

/// <summary>The update as the window shows it: asked for with one button, made with the other. It does nothing by itself.</summary>
public sealed class UpdateSession(UpdateClient client, UpdateFolder folder, RunGate runs, IUpdateHost host, ReleaseVersion? current = null)
{
    readonly ReleaseVersion current = current ?? ReleaseVersion.Current;
    CancellationTokenSource? cts;
    Task work = Task.CompletedTask;

    public UpdateStep Step { get; private set; } = UpdateStep.Idle;

    /// <summary>The newest release, once a check has found it.</summary>
    public UpdateRelease? Release { get; private set; }

    public bool HasNewer => Release != null && Release.Version.CompareTo(current) > 0;
    public long Downloaded { get; private set; }
    public UpdateException? Error { get; private set; }

    /// <summary>True while something runs; both buttons are off then.</summary>
    public bool Busy => Step is UpdateStep.Checking or UpdateStep.Downloading or UpdateStep.Unpacking or UpdateStep.Waiting or UpdateStep.Closing;

    public bool CanCancel => Step is UpdateStep.Checking or UpdateStep.Downloading or UpdateStep.Unpacking or UpdateStep.Waiting;

    /// <summary>Raised where CheckAsync and ApplyAsync were called from (the window).</summary>
    public event Action? Changed;

    /// <summary>Work on .arq-update that has to end before an update may use it (the clean-up after the last one).</summary>
    public Task Before { get; set; } = Task.CompletedTask;

    void Go(UpdateStep step, UpdateException? error = null)
    {
        (Step, Error) = (step, error);
        Changed?.Invoke();
    }

    /// <summary>Asks GitHub for the newest version. Downloads nothing.</summary>
    public Task CheckAsync() => RunAsync(async ct =>
    {
        Release = null;
        Go(UpdateStep.Checking);
        var release = await client.LatestAsync(ct);
        Release = release;
        if (HasNewer && !release.HasFiles)
        {
            Release = null;
            throw new UpdateException(UpdateProblem.NoFiles, release.ZipName);
        }
        Go(HasNewer ? UpdateStep.Available : UpdateStep.Latest);
    });

    /// <summary>Downloads the version the check found, checks and unzips it, waits for the images being made, starts the
    /// updater and closes ArQ UI. Until then every failure leaves ArQ UI as it is.</summary>
    public Task ApplyAsync() => !HasNewer ? Task.CompletedTask : RunAsync(async ct =>
    {
        var release = Release!;
        Downloaded = 0;
        Go(UpdateStep.Downloading);
        await Before;
        var closed = false;
        try
        {
            // before the download: a folder that cannot be written needs no 200 MB to find out
            await Task.Run(folder.Prepare, ct);
            var progress = new Progress<long>(n =>
            {
                if (Step == UpdateStep.Downloading)
                {
                    Downloaded = n;
                    Changed?.Invoke();
                }
            });
            await Task.Run(() => client.DownloadAsync(release, folder.Zip, new Sparse(progress, release.Bytes), ct), ct);
            Go(UpdateStep.Unpacking);
            await Task.Run(() => Unpack(release, ct), ct);
            while (!(closed = runs.TryClose()))
            {
                if (Step != UpdateStep.Waiting)
                    Go(UpdateStep.Waiting);
                await Task.Delay(300, ct);
            }
            ct.ThrowIfCancellationRequested();
            Go(UpdateStep.Closing);
            Launch(release);
        }
        catch
        {
            if (closed)
                runs.Open();
            await Task.Run(TryDelete);
            throw;
        }
        host.Close();
    });

    void Unpack(UpdateRelease release, CancellationToken ct)
    {
        folder.Unpack(release, ct);
        try
        {
            File.Delete(folder.Zip);
            File.Copy(Path.Combine(folder.AppDir, UpdateFolder.ExeName), folder.UpdaterExe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateProblem.Disk, e.Message, e);
        }
    }

    void Launch(UpdateRelease release)
    {
        try
        {
            new UpdatePlan { From = current.ToString(), To = release.Version.ToString(), Processes = host.Processes() }.Save(folder.PlanFile);
            host.StartUpdater(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new UpdateException(UpdateProblem.Start, e.Message, e);
        }
    }

    void TryDelete()
    {
        try
        {
            // half-done updates of the past keep their old files
            if (UpdatePlan.Load(folder.PlanFile) is not { Phase: UpdatePhase.Swapping })
                folder.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Cancel()
    {
        if (CanCancel)
            cts?.Cancel();
    }

    /// <summary>For closing the window: cancels and waits until the download is gone from the disk.</summary>
    public async Task StopAsync(TimeSpan time)
    {
        if (Step == UpdateStep.Closing)
            return;
        cts?.Cancel();
        await Task.WhenAny(work, Task.Delay(time));
    }

    Task RunAsync(Func<CancellationToken, Task> step) => Busy ? Task.CompletedTask : work = GuardedAsync(step);

    async Task GuardedAsync(Func<CancellationToken, Task> step)
    {
        using var mine = cts = new CancellationTokenSource();
        try
        {
            await step(mine.Token);
        }
        catch (OperationCanceledException)
        {
            Go(UpdateStep.Cancelled);
        }
        catch (UpdateException e)
        {
            Go(UpdateStep.Failed, e);
        }
        finally
        {
            cts = null;
        }
    }

    /// <summary>Reports a step of 1/200 of the download at a time (the window need not draw every block).</summary>
    sealed class Sparse(IProgress<long> to, long total) : IProgress<long>
    {
        long next;

        public void Report(long value)
        {
            if (value < next && value < total)
                return;
            next = value + total / 200;
            to.Report(value);
        }
    }
}
