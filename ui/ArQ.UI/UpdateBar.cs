using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The line with the version of ArQ UI, "Check for updates", and once there is a newer version "Update", the
/// progress and "Cancel". Under it, what came of it. GitHub is asked only by these two buttons.</summary>
sealed class UpdateBar : FlowLayoutPanel
{
    readonly Localizer L;
    readonly UpdateSession session;
    UpdateOutcome? outcome;

    readonly Label version = new() { Name = "updateVersion", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 6, 3) };
    readonly Button check = new() { Name = "updateCheck", AutoSize = true };
    readonly Button apply = new() { Name = "updateApply", AutoSize = true, Visible = false };
    readonly Button cancel = new() { Name = "updateCancel", AutoSize = true, Visible = false };
    readonly ProgressBar bar = new() { Name = "updateProgress", Width = 180, Height = 20, Anchor = AnchorStyles.Left, Visible = false };
    readonly Label note = new() { Name = "updateNote", AutoSize = true, Visible = false };

    readonly FlowLayoutPanel row = new() { AutoSize = true, Margin = new Padding(0) };

    public UpdateBar(Localizer localizer, UpdateSession updates)
    {
        L = localizer;
        session = updates;
        AutoSize = true;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        Margin = new Padding(0);
        row.Controls.AddRange([version, check, apply, cancel, bar]);
        Controls.Add(row);
        Controls.Add(note);
        check.Click += async (_, _) =>
        {
            outcome = null;
            await session.CheckAsync();
        };
        apply.Click += async (_, _) => await session.ApplyAsync();
        cancel.Click += (_, _) => session.Cancel();
        session.Changed += ShowState;
    }

    /// <summary>What the last update came to (after ArQ UI has opened again).</summary>
    public void ShowOutcome(UpdateOutcome? last)
    {
        outcome = last;
        ShowState();
    }

    /// <summary>Wraps the buttons and the note at this width.</summary>
    public void FitWidth(int width) => row.MaximumSize = note.MaximumSize = new Size(width, 0);

    string T(string key, params object?[] args) => args.Length == 0 ? L.T(key) : L.T(key, args);

    static string MB(long bytes) => (bytes / 1e6).ToString("0", CultureInfo.InvariantCulture);

    string Reason(UpdateProblem problem, string detail) =>
        T("updateProblem" + problem) + (detail.Length > 0 ? $" ({detail})" : "");

    /// <summary>Writes everything again (also after the language changed).</summary>
    public void ShowState()
    {
        version.Text = $"ArQ UI {AppVersion.Version}";
        check.Text = T("updateCheck");
        apply.Text = T("updateApply");
        cancel.Text = T("updateCancel");
        check.Enabled = !session.Busy;
        apply.Visible = session.HasNewer && !session.Busy;
        cancel.Visible = session.CanCancel;
        bar.Visible = session.Step is UpdateStep.Downloading or UpdateStep.Unpacking;
        bar.Style = session.Step == UpdateStep.Unpacking ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
        var to = session.Release;
        if (session.Step == UpdateStep.Downloading && to != null)
            bar.Value = (int)Math.Clamp(session.Downloaded * 100 / to.Bytes, 0, 100);
        var available = to == null ? "" : T("updateAvailable", to.Version, MB(to.Bytes));
        var (text, color) = session.Step switch
        {
            UpdateStep.Checking => (T("updateChecking"), SystemColors.ControlText),
            UpdateStep.Latest => (T("updateLatest", to!.Version), Color.ForestGreen),
            UpdateStep.Available => (available, Color.DarkOrange),
            UpdateStep.Downloading => (T("updateDownloading", to!.Version, MB(session.Downloaded), MB(to.Bytes)), SystemColors.ControlText),
            UpdateStep.Unpacking => (T("updateUnpacking"), SystemColors.ControlText),
            UpdateStep.Waiting => (T("updateWaiting"), Color.DarkOrange),
            UpdateStep.Closing => (T("updateClosing"), SystemColors.ControlText),
            UpdateStep.Cancelled => (to == null ? T("updateCancelled") : T("updateCancelled") + " " + available, SystemColors.ControlText),
            UpdateStep.Failed => (T(to == null ? "updateCheckFailed" : "updateFailed", Reason(session.Error!.Problem, session.Error.Detail)), Color.Firebrick),
            _ when outcome is { Problem: { } problem } o => (T("updateWentBack", o.To, Reason(problem, o.Detail)), Color.Firebrick),
            _ when outcome is { } o => (T("updateDone", o.To), Color.ForestGreen),
            _ => ("", SystemColors.ControlText),
        };
        note.Text = text;
        note.ForeColor = color;
        note.Visible = text.Length > 0;
    }
}
