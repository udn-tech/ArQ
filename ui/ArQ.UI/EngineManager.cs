using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ArQ.UI.Core;

namespace ArQ.UI;

public enum EngineState
{
    NotStarted,
    Starting,
    Ready,
    External,
    Failed,
}

/// <summary>Starts the bundled sd-server (127.0.0.1 only) and stops only the one it started, by pid. The process is
/// also put in a job object that kills it when ArQ UI goes away, so no sd-server is left behind.</summary>
public sealed class EngineManager : IDisposable
{
    Process? process;
    int ownPid;
    DateTime ownStart;
    IntPtr job;
    readonly object logLock = new();
    readonly LinkedList<string> tail = new();

    readonly Dictionary<QwenRuntime, string?> exePaths;

    /// <summary>The sd-server of a runtime, or null when it is not next to ArQ-UI.exe.</summary>
    public string? ExePathFor(QwenRuntime runtime) => exePaths[runtime];

    /// <summary>Any sd-server (both list the same GPUs).</summary>
    public string? ExePath => exePaths[QwenRuntime.Qwen25xx] ?? exePaths[QwenRuntime.Qwen21];

    /// <summary>The runtime of the sd-server started last.</summary>
    public QwenRuntime Runtime { get; private set; }

    public string WorkDir { get; }
    public string LogPath { get; }
    public EngineState State { get; private set; } = EngineState.NotStarted;
    public int Port { get; private set; }
    public string ModelRoot { get; private set; } = "";
    public bool Owns => process != null && ownPid != 0;

    /// <summary>The sd-server this app started, while it has it.</summary>
    public ProcessRef? OwnProcess => Owns ? new ProcessRef(ownPid, ownStart.ToUniversalTime()) : null;

    public event Action<string>? LogLine;
    public event Action? Exited;

    public EngineManager(string appDir)
    {
        exePaths = Enum.GetValues<QwenRuntime>().ToDictionary(r => r, r =>
            EngineLaunch.ExeFolders.Select(f => Path.GetFullPath(Path.Combine(appDir, f, EngineLaunch.ExeNameFor(r)))).FirstOrDefault(File.Exists));
        WorkDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArQ-UI", "work");
        LogPath = Path.Combine(WorkDir, "sd-server.log");
    }

    public string Tail(int lines = 12)
    {
        lock (logLock)
            return string.Join(Environment.NewLine, tail.Skip(Math.Max(0, tail.Count - lines)));
    }

    public void AddLog(string line)
    {
        lock (logLock)
        {
            tail.AddLast(line);
            while (tail.Count > 400)
                tail.RemoveFirst();
            try
            {
                File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException)
            {
            }
        }
        LogLine?.Invoke(line);
    }

    ProcessStartInfo StartInfo(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = WorkDir,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        foreach (var (k, v) in EngineLaunch.Environment)
            psi.Environment[k] = v;
        var dir = Path.GetDirectoryName(exe)!;
        psi.Environment["PATH"] = dir + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
        return psi;
    }

    /// <summary>`sd-server --list-devices`: the GPU sd-server will use as SYCL0.</summary>
    public async Task<(GpuInfo? Gpu, string Output)> ListDevicesAsync()
    {
        if (ExePath == null)
            return (null, "sd-server.exe not found");
        Directory.CreateDirectory(WorkDir);
        using var p = new Process { StartInfo = StartInfo(ExePath, EngineLaunch.ListDevicesArguments()) };
        var output = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
        }
        string text;
        lock (output)
            text = output.ToString();
        return (EngineLaunch.ParseListDevices(text), text);
    }

    /// <summary>Uses a sd-server that already answers on the port (and then never stops it), or starts ours for the runtime.
    /// Only one of ours runs at a time: the caller stops the other one first.</summary>
    public async Task StartAsync(QwenRuntime runtime, int port, string modelRoot, string outputDir, int maxRam, int maxVram, string? preload, IProgress<string> status, CancellationToken ct)
    {
        Port = port;
        Runtime = runtime;
        var client = SdServerClient.ForPort(port);
        if (await client.IsAliveAsync(ct))
        {
            State = EngineState.External;
            ModelRoot = "";
            return;
        }
        var exe = ExePathFor(runtime);
        if (exe == null)
        {
            State = EngineState.Failed;
            throw new EngineException($"{EngineLaunch.ExeNameFor(runtime)} not found next to ArQ-UI.exe");
        }
        if (Owns)
            throw new InvalidOperationException("the sd-server started before is still running");
        Directory.CreateDirectory(WorkDir);
        Directory.CreateDirectory(outputDir);
        State = EngineState.Starting;
        var args = EngineLaunch.Arguments(port, modelRoot, outputDir, maxRam, maxVram, preload);
        if (string.IsNullOrEmpty(modelRoot))
        {
            var i = args.IndexOf("--model-dir");
            args.RemoveRange(i, 2);
        }
        AddLog($"[ArQ UI] start {exe} {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        var p = new Process { StartInfo = StartInfo(exe, args), EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) AddLog(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) AddLog(e.Data); };
        p.Exited += (_, _) =>
        {
            AddLog($"[ArQ UI] sd-server exited ({SafeExitCode(p)})");
            if (ReferenceEquals(process, p))
            {
                State = EngineState.Failed;
                Exited?.Invoke();
            }
        };
        if (!p.Start())
            throw new EngineException("sd-server did not start");
        process = p;
        ownPid = p.Id;
        ownStart = p.StartTime;
        ModelRoot = modelRoot;
        AttachToJob(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        var started = DateTime.UtcNow;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (p.HasExited)
            {
                State = EngineState.Failed;
                throw new EngineException("sd-server stopped while starting:" + Environment.NewLine + Tail());
            }
            if (await client.IsAliveAsync(ct))
            {
                State = EngineState.Ready;
                return;
            }
            status.Report(LastLine());
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(3))
            {
                State = EngineState.Failed;
                throw new EngineException("sd-server did not answer in 3 minutes:" + Environment.NewLine + Tail());
            }
            await Task.Delay(500, ct);
        }
    }

    string LastLine()
    {
        lock (logLock)
            return tail.Last?.Value ?? "";
    }

    static string SafeExitCode(Process p)
    {
        try
        {
            return "code " + p.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }

    /// <summary>Stops the sd-server this app started (checked by pid and start time). Never touches others.
    /// True when one was running and has been stopped.</summary>
    public bool Stop()
    {
        var p = process;
        process = null;
        if (p == null || ownPid == 0)
            return false;
        var stopped = false;
        try
        {
            if (!p.HasExited && p.Id == ownPid && p.StartTime == ownStart)
            {
                AddLog($"[ArQ UI] stop sd-server pid {ownPid}");
                p.Kill(entireProcessTree: true);
                stopped = p.WaitForExit(10000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
        }
        finally
        {
            ownPid = 0;
            p.Dispose();
            if (State != EngineState.External)
                State = EngineState.NotStarted;
        }
        return stopped;
    }

    public void Dispose()
    {
        Stop();
        if (job != IntPtr.Zero)
        {
            CloseHandle(job);
            job = IntPtr.Zero;
        }
    }

    // ---- job object: the child dies with ArQ UI even if ArQ UI is killed ----

    void AttachToJob(Process p)
    {
        try
        {
            if (job == IntPtr.Zero)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                var len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                var ptr = Marshal.AllocHGlobal(len);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)len);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            AssignProcessToJobObject(job, p.Handle);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or EntryPointNotFoundException)
        {
            AddLog("[ArQ UI] job object: " + e.Message);
        }
    }

    const int JobObjectExtendedLimitInformation = 9;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
