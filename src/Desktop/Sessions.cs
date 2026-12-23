using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Sessions
{
    private readonly MainWindow window;
    private readonly ItemTable<Job> sessions = new("Sessioni di manutenzione");
    private readonly TextBox summary = Ui.Output("Dettagli intervento");
    private readonly TextBox log = Ui.Output("Registro della sessione");
    private readonly ProgressBar meter = new() { Height = 15, Dock = DockStyle.Bottom };
    private readonly CheckBox cbs = Ui.Check("CBS");
    private readonly CheckBox errors = Ui.Check("Avvisi ed errori");
    private readonly CheckBox pause = Ui.Check("Pausa");
    private readonly CheckBox follow = Ui.Check("Segui ultime righe");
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
        sessions.Column("Ultima modifica", 150, j => Summary.When(j.UpdatedUtc)).Column("Durata", 90, Summary.Elapsed)
            .Column("Stato", 145, j => DisplayText.PhaseName(j.Phase))
            .Column("Dettagli", 240, j => j.Status).Column("Sessione", 145, j => j.Id);
        sessions.SelectionChanged += () =>
        {
            if (binding) return;
            focused = sessions.Current?.Id;
            Display(sessions.Current);
        };
        sessions.Activated += () => _ = window.Run("Registro della sessione", ViewLog);
        var split = new SplitContainer { Orientation = Orientation.Horizontal, Height = 480, SplitterDistance = 200, SplitterWidth = 7 };
        split.Panel1.Controls.Add(sessions);
        split.Panel2.Controls.Add(Ui.Layout(summary, null, meter));
        History = Ui.Layout(split, Ui.Row(
            window.Command("Aggiorna", Refresh),
            window.Command("Apri registro", ViewLog, true),
            window.Command("Annulla azione", Cancel),
            window.Command("Esamina interruzione", Recover),
            window.Command("Esporta rapporto", () => Export(false)),
            window.Command("ZIP diagnostico", () => Export(true))));

        follow.Checked = true;
        cbs.CheckedChanged += (_, _) => Notify();
        errors.CheckedChanged += (_, _) => Notify();
        pause.CheckedChanged += (_, _) => { if (!pause.Checked) Notify(); };
        Logs = Ui.Layout(log, Ui.Row(window.Command("Aggiorna", Refresh),
            window.Command("Copia", () =>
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
                    string text = focused == null ? "Scegli una sessione nella scheda Sessioni." :
                        await window.Service.LogsAsync(focused, cbs.Checked, errors.Checked);
                    if (window.IsDisposed) return;
                    sessionLabel.Text = focused == null ? "" : "Sessione    " + focused;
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
        summary.Text = job == null ? "Nessuna sessione selezionata." : Ui.Lines(Summary.Session(job));
        meter.Visible = job != null && job.Percent >= 0;
        if (meter.Visible) meter.Value = Math.Min(100, job.Percent);
    }

    private async Task Cancel()
    {
        var job = sessions.RequireRow();
        if (!Dialogs.Review(window, "Annullare l’azione in attesa?",
            $"Sessione {job.Id}\n{DisplayText.PhaseName(job.Phase)}    {job.Status}\nLe modifiche già applicate resteranno in vigore. Non è possibile arrestare un’installazione in corso.",
            "Conferma annullamento", "Mantieni azione")) return;
        await window.Service.CancelAsync(job.Id);
        await Refresh();
    }

    private async Task Recover()
    {
        var job = sessions.RequireRow();
        if (!Dialogs.Review(window, "Verifica intervento interrotto",
            "Prima di procedere, verifica le installazioni in corso, le attività pianificate, i servizi e gli eventuali riavvii in sospeso su questo server.\n\n" +
            Summary.Session(job), "Ho verificato il server. Risolvi l’interruzione")) return;
        await window.Service.RecoverAsync(job.Id);
        await Refresh();
    }

    private async Task Export(bool diagnostic)
    {
        var job = sessions.RequireRow();
        string path = Dialogs.Folder(window, "Scegli una cartella riservata per questa sessione");
        if (path == null) return;
        await window.Service.ExportReportAsync(job.Id, path, diagnostic);
        Dialogs.Review(window, "Esportazione completata", $"File salvati in {path}\nVerifica il contenuto prima di condividerlo.");
    }
}
