using System.Text;
using ArQ.UI.Core;

namespace ArQ.UI;

static class Program
{
    [STAThread]
    static void Main()
    {
        // one window per user: a second start just shows a message (two apps would fight over sd-server and the ports)
        using var single = new Mutex(true, @"Local\ArQ-UI-single-instance", out var first);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        if (!first)
        {
            MessageBox.Show("ArQ UI is already open. / ArQ UI はもう開いています。", "ArQ UI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        LogErrors(new ErrorLog(ErrorLog.DefaultPath()));
        Application.Run(new MainForm());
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
