using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Sessions
{
    private readonly MainWindow window;
    private readonly ItemTable<Job> sessions = new("Maintenance sessions");
    private readonly TextBox summary = Ui.Output("Maintenance details");
    private readonly TextBox log = Ui.Output("Session log");
    private readonly ProgressBar meter = new() { Height = 15, Dock = DockStyle.Bottom };
    private readonly CheckBox cbs = Ui.Check("CBS");
    private readonly CheckBox errors = Ui.Check("Warnings and errors");
    private readonly CheckBox pause = Ui.Check("Pause live updates");
    private readonly CheckBox follow = Ui.Check("Follow tail");
    private readonly Label sessionLabel = Ui.Caption("");
    private string focused;
    private bool refreshing;
    private bool changed;
    private bool binding;

    public Control History { get; }
    public Control Logs { get; }

    public Sessions(MainWindow window)
    {
        this.window = window;
        sessions.Column("Updated", 150, j => Summary.When(j.UpdatedUtc)).Column("Elapsed", 90, Summary.Elapsed)
            .Column("State", 125, j => j.Phase)
            .Column("Status", 240, j => j.Status).Column("Session", 145, j => j.Id);
        sessions.SelectionChanged += () =>
        {
            if (binding) return;
            focused = sessions.Current?.Id;
            Display(sessions.Current);
        };
        sessions.Activated += () => _ = window.Run("Session log", ViewLog);
        var split = new SplitContainer { Orientation = Orientation.Horizontal, Height = 480, SplitterDistance = 200, SplitterWidth = 7 };
        split.Panel1.Controls.Add(sessions);
        split.Panel2.Controls.Add(Ui.Layout(summary, null, meter));
        History = Ui.Layout(split, Ui.Row(
            window.Command("Refresh", Refresh),
            window.Command("View log", ViewLog, true),
            window.Command("Cancel pending action", Cancel),
            window.Command("Review interruption", Recover),
            window.Command("Export report", () => Export(false)),
            window.Command("Diagnostic ZIP", () => Export(true))));

        follow.Checked = true;
        cbs.CheckedChanged += (_, _) => Notify();
        errors.CheckedChanged += (_, _) => Notify();
        pause.CheckedChanged += (_, _) => { if (!pause.Checked) Notify(); };
        Logs = Ui.Layout(log, Ui.Row(window.Command("Refresh", Refresh),
            window.Command("Copy", () =>
            {
                string text = log.SelectionLength > 0 ? log.SelectedText : log.Text;
                if (text.Length != 0) Clipboard.SetText(text);
                return Task.CompletedTask;
            }), cbs, errors, pause, follow), Ui.Row(sessionLabel));
    }

    public async Task Open(string id)
    {
        sessions.ClearFilter();
        focused = id;
        window.ShowPage(Page.History);
        await Refresh();
    }

    private Task ViewLog()
    {
        focused = sessions.RequireRow().Id;
        window.ShowPage(Page.Logs);
        return Refresh();
    }

    // The store notifies after durable changes. Collapse bursts while awaiting a previous read.
    public async void Notify()
    {
        if (window.CurrentPage is not (Page.History or Page.Server) &&
            (window.CurrentPage != Page.Logs || pause.Checked)) return;
        try { await Refresh(); }
        catch (Exception e) { window.SetStatus(e.Message, true); }
    }

    public async Task Refresh()
    {
        changed = true;
        if (refreshing) return;
        refreshing = true;
        try
        {
            while (changed)
            {
                changed = false;
                if (window.CurrentPage == Page.Server) await window.UpdateNotice();
                else if (window.CurrentPage == Page.History)
                {
                    var rows = await window.Service.HistoryAsync();
                    if (window.IsDisposed) return;
                    binding = true;
                    try
                    {
                        sessions.LoadRows(rows);
                        sessions.FocusRow(j => j.Id == focused);
                    }
                    finally { binding = false; }
                    focused = sessions.Current?.Id;
                    Display(sessions.Current);
                }
                else if (window.CurrentPage == Page.Logs)
                {
                    focused ??= (await window.Service.HistoryAsync()).FirstOrDefault()?.Id;
                    if (window.IsDisposed) return;
                    string text = focused == null ? "Choose a session in Sessions." :
                        await window.Service.LogsAsync(focused, cbs.Checked, errors.Checked);
                    if (window.IsDisposed) return;
                    sessionLabel.Text = "Session    " + focused;
                    int at = log.SelectionStart;
                    log.Text = text;
                    log.Select(follow.Checked ? log.TextLength : Math.Min(at, log.TextLength), 0);
                    log.ScrollToCaret();
                }
            }
        }
        finally { refreshing = false; }
    }

    private void Display(Job job)
    {
        summary.Text = job == null ? "No session selected." : Ui.Lines(Summary.Session(job));
        meter.Visible = job != null && job.Percent >= 0;
        if (meter.Visible) meter.Value = Math.Min(100, job.Percent);
    }

    private async Task Cancel()
    {
        var job = sessions.RequireRow();
        if (!Dialogs.Review(window, "Cancel the pending action?",
            $"Session {job.Id}\n{job.Phase}    {job.Status}\nCompleted changes remain installed. An active installer cannot be stopped.",
            "Cancel pending action")) return;
        await window.Service.CancelAsync(job.Id);
        await Refresh();
    }

    private async Task Recover()
    {
        var job = sessions.RequireRow();
        if (!Dialogs.Review(window, "Review interrupted maintenance",
            "First verify installer processes, scheduled tasks, services and restart status on this machine.\n\n" +
            Summary.Session(job), "I verified the machine. Resolve interruption")) return;
        await window.Service.RecoverAsync(job.Id);
        await Refresh();
    }

    private async Task Export(bool diagnostic)
    {
        var job = sessions.RequireRow();
        string path = Dialogs.Folder(window, "Choose a private destination for this session");
        if (path == null) return;
        await window.Service.ExportReportAsync(job.Id, path, diagnostic);
        Dialogs.Review(window, "Export complete", $"Saved to {path}\nCheck the contents before sharing.");
    }
}
