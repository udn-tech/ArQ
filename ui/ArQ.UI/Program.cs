using System.Diagnostics;
using System.Globalization;
using System.Text;
using ArQ.UI.Core;

namespace ArQ.UI;

static class Program
{
    /// <summary>Starts the updater: the copy of ArQ-UI.exe in .arq-update, which replaces the files after ArQ UI has ended.</summary>
    const string UpdateArgument = "--apply-update";

    /// <summary>ArQ UI opened by the updater.</summary>
    const string UpdatedArgument = "--updated";

    const string UpdaterMutex = @"Local\ArQ-UI-updater";

    [STAThread]
    static void Main(string[] args) => Run(args, () => new MainForm());

    internal static void Run(string[] args, Func<MainForm> window)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        if (args is [UpdateArgument, var appDir])
        {
            Update(new UpdateFolder(appDir));
            return;
        }
        var data = DataFolder.In(AppContext.BaseDirectory);
        var log = new ErrorLog(data.ErrorLog);
        if (!args.Contains(UpdatedArgument) && UpdaterRuns())
        {
            MessageBox.Show(Words(data).T("updateRunning"), "ArQ UI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // one window per user: a second start just shows a message (two apps would fight over sd-server and the ports)
        using var single = new Mutex(true, @"Local\ArQ-UI-single-instance", out var first);
        if (!first)
        {
            MessageBox.Show("ArQ UI is already open. / ArQ UI はもう開いています。", "ArQ UI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        LogErrors(log);
        // before the window, so before the engine: an update cut short in the middle is put right first
        var outcome = UpdateStart.Read(new UpdateFolder(AppContext.BaseDirectory), (where, error) => log.Write(where, error));
        var main = window();
        main.ShowUpdateOutcome(outcome);
        Application.Run(main);
    }

    /// <summary>The updater: no window. Says something only when no ArQ UI could be opened again.</summary>
    static void Update(UpdateFolder folder)
    {
        // the folder of ArQ UI: this exe is a copy in .arq-update
        var data = DataFolder.In(folder.AppDir);
        var log = new ErrorLog(data.ErrorLog);
        using var only = new Mutex(true, UpdaterMutex, out var first);
        if (!first)
            return;
        var runner = new UpdateRunner(folder, exe => Process.Start(new ProcessStartInfo(exe, UpdatedArgument) { UseShellExecute = false, WorkingDirectory = folder.AppDir }),
            (where, error) => log.Write(where, error));
        if (!runner.Run())
            MessageBox.Show(Words(data).T("updateNoStart", folder.AppDir), "ArQ UI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    internal static bool UpdaterRuns()
    {
        if (!Mutex.TryOpenExisting(UpdaterMutex, out var mutex))
            return false;
        mutex.Dispose();
        return true;
    }

    internal static void StartUpdater(UpdateFolder folder)
    {
        // not started inside the folder of ArQ UI: Windows would keep that folder in use
        var start = new ProcessStartInfo(folder.UpdaterExe) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
        start.ArgumentList.Add(UpdateArgument);
        start.ArgumentList.Add(folder.AppDir);
        using var updater = Process.Start(start) ?? throw new InvalidOperationException(folder.UpdaterExe);
    }

    static Localizer Words(DataFolder data)
    {
        var language = AppSettings.Load(data, OldDataFolder.Default()).Settings.Language;
        return new Localizer(language.Length > 0 ? language : Localizer.DefaultLanguage(CultureInfo.CurrentUICulture));
    }

    /// <summary>Leaves the reason of an error nobody caught in the log. An error in the window's own code still shows the
    /// usual dialog (Continue / Quit); on another thread the app ends, as before.</summary>
    static void LogErrors(ErrorLog log)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            log.Write("window", e.Exception);
            using var dialog = new ThreadExceptionDialog(e.Exception);
            if (dialog.ShowDialog() == DialogResult.Abort)
                Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write("app", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => log.Write("task", e.Exception);
    }
}
