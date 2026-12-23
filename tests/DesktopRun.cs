using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;
using ServerPatch.Desktop;

namespace ServerPatch.Tests;

// Only the guarded, disposable Windows runner invokes this driver. The real form,
// service and worker own every proposal, approval and change to the machine.
internal static class DesktopRun
{
    private static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    private static IEnumerable<T> Visible<T>(Control parent) where T : Control =>
        Children(parent).OfType<T>().Where(c => c.Visible);

    private static void Click(Control parent, string caption)
    {
        var button = Visible<Button>(parent).SingleOrDefault(b => b.Text == caption);
        Check.True(button?.Enabled == true, "Unavailable UI action " + caption);
        Console.WriteLine("UI  " + caption);
        button.PerformClick();
    }

    // A native error message box is outside Application.OpenForms. Dismiss only
    // the active dialog on this thread, without accepting any other operation.
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);

    internal enum Scenario { Online, PrepareArchive, ArchiveInstall, ArchiveUpgrade }

    // Both windows in the archive case have their own session, watcher and controls.
    // Keep one STA message loop alive across the handoff between them.
    internal static string Run(Func<Task<string>> exercise)
    {
        Check.True(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "Desktop test requires STA.");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var context = new ApplicationContext();
        using var dispatcher = new Control();
        dispatcher.CreateControl();
        Exception failure = null;
        string verifiedTarget = null;
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { verifiedTarget = await exercise(); }
            catch (Exception error) { failure = error; }
            finally { context.ExitThread(); }
        }));
        Application.Run(context);
        if (failure != null) throw failure;
        Check.True(Versions.Valid(verifiedTarget), "Desktop message loop ended before verification.");
        return verifiedTarget;
    }

    internal static async Task<string> ExerciseAsync(IConsoleService service, string variantId, Func<Task> completed,
        AppInfo baseline, Scenario scenario = Scenario.Online)
    {
        bool archived = scenario is Scenario.ArchiveInstall or Scenario.ArchiveUpgrade;
        using var host = new Panel { Width = 1280, Height = 820 };
        host.CreateControl();
        using var form = new MainWindow(service)
        {
            TopLevel = false, Parent = host, Size = host.Size, ShowInTaskbar = false
        };
        var progress = Children(form).OfType<ProgressBar>().Single(p => p.Dock == DockStyle.Right);
        Exception failure = null;
        string expectedLine = null;
        bool accepted = false;

        void OnModal(object sender, EventArgs e)
        {
            host.BeginInvoke(new Action(() =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Modal);
                if (dialog == null)
                {
                    var status = progress.Parent.Controls.OfType<Label>().Single().Text;
                    failure = new InvalidOperationException("Unexpected dialog during WinForms automation. " + status);
                    const uint close = 0x0010;
                    var handle = GetActiveWindow();
                    if (handle == IntPtr.Zero || !PostMessage(handle, close, IntPtr.Zero, IntPtr.Zero))
                        Application.ExitThread();
                    return;
                }
                try
                {
                    Check.True(!accepted && expectedLine != null && dialog.Text == "Autorizza le modifiche a questo server",
                        "Unexpected confirmation dialog.");
                    var document = Visible<TextBox>(dialog).Single(t => t.ReadOnly && t.Multiline).Lines;
                    Check.True(document.Contains(expectedLine) && document.Contains("Riavvio    Non autorizzato") &&
                        document.Contains(archived ? "Origine    Archivio locale" : "Origine    WinGet online") &&
                        document.Contains("Applicazioni    1    Aggiornamenti Windows    0    Risultati    0"),
                        "Refusing an unexpected target, source, restart or additional update.");
                    accepted = true;
                    Click(dialog, "Installa ora senza riavviare");
                }
                catch (Exception error)
                {
                    failure = error;
                    dialog.DialogResult = DialogResult.Cancel;
                }
            }));
        }

        async Task Command(Action start, bool initial = false)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool started = false;
            void Changed(object sender, EventArgs e)
            {
                if (progress.Visible) started = true;
                else if (started) done.TrySetResult(true);
            }
            progress.VisibleChanged += Changed;
            try
            {
                start();
                Check.True(initial || started, "The selected UI command did not start.");
                await done.Task;
                if (failure != null) throw failure;
            }
            finally { progress.VisibleChanged -= Changed; }
        }

        async Task Submit(string from, string to, bool advanced)
        {
            var server = await service.InspectAsync();
            Console.WriteLine($"Host build {server.Build}, Hyper-V {server.HyperV}, VMs {server.Guests.Count}, available GiB {server.FreeBytes >> 30}, restart pending {server.PendingRestart}, forced restart {server.ForcedRestart}, busy {server.Busy}.");
            var previous = (await service.HistoryAsync()).Select(job => job.Id).ToList();
            Check.True(Visible<Label>(form).Any(l => l.Text == "Selezione    Windows Update 0    /    Applicazioni 1"),
                "Expected exactly one selected application and no Windows updates.");
            var checks = Visible<CheckBox>(form).ToList();
            Check.True(!checks.Any(c => c.Checked), "Consent was carried over from another action.");
            checks.Single(c => c.Text == "Ho verificato il backup e la possibilità di ripristinare il server.").Checked = true;
            Check.True(server.HyperV.HasValue, "Windows could not confirm Hyper-V status.");
            if (server.HyperV == true)
            {
                Check.True(server.Guests.Count == 0, "This lab requires an empty runner.");
                checks.Single(c => c.Text == "Autorizzo l’intervento su questo host Hyper-V.").Checked = true;
            }
            if (advanced)
                checks.Single(c => c.Text == "Approvo le modifiche avanzate alle applicazioni selezionate.").Checked = true;
            expectedLine = variantId + "    " + (from == "" ? "Versione " : from + " → ") + to;
            accepted = false;
            await Command(() => Click(form, "Verifica e autorizza…"));
            expectedLine = null;
            Check.True(accepted, "The UI did not request explicit authorization.");
            await completed();
            var saved = (await service.HistoryAsync()).Single(job => !previous.Contains(job.Id));
            Console.WriteLine($"Session  {variantId} {to}  {saved.Phase}  {saved.Status}");
            foreach (var result in saved.Results) Console.WriteLine($"Result {result.Code} {result.Message}");
            foreach (var warning in saved.Warnings) Console.WriteLine($"Warning {warning}");
            // A background service can stop on an otherwise fully verified runner.
            // Keep all warnings in the log and require the report and the exact installed result.
            Check.True(saved.Phase is Phase.Completed or Phase.Warnings && saved.Checked &&
                File.Exists(saved.ReportPath) && !saved.NeedsReview &&
                !saved.Deferred && !saved.RestartNeeded && saved.RestartUtc == 0 && saved.Updates.Count == 0 &&
                saved.BackupConfirmed && saved.AdvancedApproved == advanced, "Session did not finish as authorized.");
            var change = saved.Apps.Single();
            var outcome = saved.Results.Single();
            Check.True(change.IsInstall == (from == "") && change.Before.PackageId == variantId &&
                change.Before.Version == from && change.Target.Id == variantId && change.Target.Version == to &&
                change.Target.FromArchive == archived &&
                outcome.Id == variantId && outcome.Success && !outcome.RequiredReview && Versions.Same(outcome.Version, to),
                "Persisted outcome differs from the approved application change.");
        }

        async Task<string> FirstInstall()
        {
            Click(form, "Applicazioni");
            await Command(() => Click(form, archived ? "Installa da archivio…" : "Installa applicazione…"));
            var choices = Visible<ComboBox>(form).Single(c => c.AccessibleName == "Applicazione da installare");
            choices.SelectedValue = variantId;
            var product = choices.SelectedItem as AppInfo;
            Check.True(product?.PackageId == variantId, "Requested variant unavailable.");
            await Command(() => Click(form, "Aggiungi al piano"));
            var summary = Visible<Label>(form).Single(l => l.AccessibleName == "Riepilogo aggiornamenti").Text;
            var fields = summary.Split(new[] { "    " }, StringSplitOptions.None);
            Check.True(fields.Length == 4 && fields[0] == (archived ? "Nuova installazione da archivio" : "Nuova installazione") && fields[1] == product.Name &&
                Versions.Valid(fields[2]) && fields[3] == product.Architecture, "Unexpected new installation summary.");
            await Submit("", fields[2], product.Advanced);
            return fields[2];
        }

        async Task<string> Exercise()
        {
            await Command(form.Show, initial: true);
            string installed = baseline == null ? await FirstInstall() : baseline.Version;
            if (scenario == Scenario.ArchiveInstall) return installed;
            if (scenario == Scenario.PrepareArchive)
            {
                await Command(() => Click(form, "Archivio"));
                var packages = Visible<DataGridView>(form).Single();
                var choice = packages.Rows.Cast<DataGridViewRow>().Single(r => (r.Tag as ArchiveRow)?.App.PackageId == variantId);
                var selected = (ArchiveRow)choice.Tag;
                Check.True(selected.CanDownload && selected.Version == "" && Versions.Same(installed, selected.Installed),
                    "Expected the installed variant and an empty archive.");
                choice.Cells[0].Value = true;
                await Command(() => Click(form, "Scarica selezionati"));
                Console.WriteLine("Archive download  " + Visible<TextBox>(form)
                    .Single(t => t.AccessibleName == "Esito operazione archivio").Text);
                return installed;
            }
            Click(form, "Applicazioni");
            await Command(() => Click(form, archived ? "Cerca in archivio" : "Cerca online"));
            var grid = Visible<DataGridView>(form).Single();
            var row = grid.Rows.Cast<DataGridViewRow>().Single(r => (r.Tag as AppRow)?.App.PackageId == variantId);
            var item = (AppRow)row.Tag;
            Check.True(!row.Cells[0].ReadOnly && !item.LookupFailed && item.Offer?.IsInstall == false &&
                item.Offer.Target.Id == variantId && item.Offer.Target.FromArchive == archived &&
                Versions.Same(item.App.Version, installed) &&
                (baseline == null || item.App.Key == baseline.Key) &&
                Versions.Compare(item.Offer.Target.Version, item.App.Version) > 0,
                $"Expected a newer offer for {variantId} {installed}. {item.Status}");
            var target = item.Offer.Target.Version;
            if (baseline != null) Console.WriteLine($"{(archived ? "Archive" : "WinGet")} {variantId} · {installed} -> {target}");
            row.Cells[0].Value = true;
            Click(form, "Rivedi piano");
            await Submit(item.App.Version, target, item.App.Advanced);
            return target;
        }

        Application.EnterThreadModal += OnModal;
        try { return await Exercise(); }
        finally { Application.EnterThreadModal -= OnModal; }
    }
}
