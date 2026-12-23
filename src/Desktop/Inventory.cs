using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Inventory
{
    private readonly MainWindow window;
    private readonly ItemTable<UpdateEvent> events = new("Cronologia di Windows Update");
    private readonly Control inventory, installer, policies;
    private readonly ComboBox variants = new()
    {
        AccessibleName = "Applicazione da installare", Width = 475, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(AppInfo.Name), ValueMember = nameof(AppInfo.PackageId), FormattingEnabled = true
    };
    private readonly Label instruction = Ui.Caption("");
    private readonly CheckBox replace = Ui.Check("Sostituisci le selezioni di Windows e applicazioni con questa installazione.");
    private readonly Button add;
    private string windowsResult, appsResult;
    private bool windowsFailed, appsFailed;
    private bool archiveResults, installFromArchive;
    public string ScanSummary => string.Join(Environment.NewLine,
        new[] { windowsResult, appsResult }.Where(text => !string.IsNullOrEmpty(text)));
    public bool Incomplete => windowsFailed || appsFailed;
    public ItemTable<AppRow> Apps { get; } = new("Inventario delle applicazioni", r => r.Offer != null && !r.LookupFailed);
    public ItemTable<Patch> Patches { get; } = new("Aggiornamenti di Windows", p => p.Allowed);
    public Control Windows { get; }
    public Control Applications { get; }
    public Control Diagnostics { get; }

    public Inventory(MainWindow window)
    {
        this.window = window;
        Patches.Column("KB", 85, p => p.Kb).Column("Aggiornamento", 330, p => p.Title)
            .Column("Categoria", 110, p => Italian.Category(p.Category)).Column("Disponibilità", 165, p => p.Reason)
            .Column("Revisione", 90, p => p.Revision);
        Patches.Activated += PatchDetail;
        Windows = Ui.Layout(Patches, Ui.Row(
            window.Command("Scansiona Windows", () => Scan(combined: false), true),
            Ui.Button("Seleziona visibili non SQL", () => Patches.CheckVisible(p => !p.Sql)),
            Ui.Button("Deseleziona tutto", Patches.UncheckAll), Ui.Button("Dettagli e condizioni", PatchDetail),
            Ui.Button("Rivedi piano", () => window.ShowPage(Page.Plan))));

        Apps.Column("Applicazione", 185, r => r.App.Name)
            .Column("Installata", 94, r => r.Offer?.IsInstall == true ? "Assente" : r.App.Version, version: true)
            .Column("Disponibile", 108, r => r.Available, version: true).Column("Arch.", 65, r => Architecture(r.App))
            .Column("Stato", 190, r => r.Status).Column("Produttore", 125, r => r.App.Publisher)
            .Column("Confermata", 112, r => r.Good, version: true);
        Apps.Activated += AppDetail;
        policies = Ui.Row(window.Command("Conferma versione", () => Rule(RuleAction.Confirm)),
            window.Command("Sospendi versione", () => Rule(RuleAction.Suspend)),
            window.Command("Riprendi aggiornamenti", () => Rule(RuleAction.Resume)));
        inventory = Ui.Layout(Apps, Ui.Row(
            window.Command("Cerca online", () => Discover(), true, true),
            SearchArchiveButton(),
            window.Command("Installa applicazione…", () => ChooseApplication(false)),
            InstallFromArchiveButton(),
            Ui.Button("Seleziona standard visibili", () => Apps.CheckVisible(Standard)),
            Ui.Button("Deseleziona tutto", Apps.UncheckAll), Ui.Button("Dettagli", AppDetail),
            Ui.Button("Rivedi piano", () => window.ShowPage(Page.Plan))), policies);
        variants.Format += (_, e) =>
        {
            if (e.ListItem is AppInfo app)
                e.Value = string.Join("  ·  ", new[] { app.Name, app.Architecture, app.Installer.ToUpperInvariant(),
                    app.Locale, app.Publisher }.Where(s => !string.IsNullOrWhiteSpace(s)));
        };
        add = window.Command("Aggiungi al piano", AddInstall, true, true);
        replace.CheckedChanged += (_, _) => add.Enabled = replace.Checked;
        installer = Ui.Stack(Ui.Heading("Nuova installazione"), instruction, variants, replace,
            Ui.Row(add, Ui.Button("Annulla", CloseInstaller)));
        installer.Visible = false;
        Applications = new Panel { Dock = DockStyle.Fill };
        Applications.Controls.AddRange(new[] { inventory, installer });
        Applications.VisibleChanged += (_, _) => { if (!Applications.Visible) CloseInstaller(); };

        events.Column("Ora locale", 145, e => Summary.When(e.Utc)).Column("Aggiornamento", 285, e => e.Title)
            .Column("Operazione", 132, e => DisplayText.Operation(e.Operation)).Column("Esito", 125, e => DisplayText.Result(e.Result))
            .Column("Risolto il", 145, e => Summary.When(e.LaterSuccessUtc))
            .Column("Codice", 95, e => e.Code).Column("Client", 140, e => e.Client);
        events.Activated += () => _ = window.Run("Dettagli evento", EventDetail);
        var hideDefinitions = Ui.Check("Nascondi aggiornamenti di Defender (KB2267602, KB4052623)");
        var history = new List<UpdateEvent>();
        void DisplayHistory() => events.LoadRows(history.Where(e => !hideDefinitions.Checked || !e.DefinitionUpdate));
        hideDefinitions.CheckedChanged += (_, _) => DisplayHistory();
        Diagnostics = Ui.Layout(events, Ui.Row(
            window.Command("Carica cronologia", async () =>
            {
                history = await window.Service.UpdateHistoryAsync();
                DisplayHistory();
            }, true),
            window.Command("Dettagli evento", EventDetail),
            window.Command("Diagnostica riavvio", async () => Dialogs.Review(window, "Diagnostica del riavvio",
                string.Join(Environment.NewLine, await window.Service.DiagnoseAsync()))), hideDefinitions));
    }

    private static string Architecture(AppInfo app) =>
        app.Architecture is "unknown" or "" ? "N/D" : app.Architecture;

    public void Clear()
    {
        CloseInstaller();
        ClearApplications();
        windowsResult = null;
        windowsFailed = false;
        Patches.LoadRows(Array.Empty<Patch>());
    }

    private void ClearApplications()
    {
        policies.Visible = true;
        appsResult = null;
        appsFailed = archiveResults = false;
        Apps.LoadRows(Array.Empty<AppRow>());
    }

    public void ArchiveChanged()
    {
        if (archiveResults) ClearApplications();
    }

    public Button SearchArchiveButton() => window.Command("Cerca in archivio", () =>
    {
        if (window.CurrentPage != Page.Applications) window.ShowPage(Page.Applications);
        return Discover(fromArchive: true);
    }, cancellable: true);

    public Button InstallFromArchiveButton() => window.Command("Installa da archivio…", () =>
    {
        if (window.CurrentPage != Page.Applications) window.ShowPage(Page.Applications);
        return ChooseApplication(true);
    });

    private void CloseInstaller()
    {
        installer.Visible = false;
        inventory.Visible = true;
    }

    private async Task ChooseApplication(bool fromArchive)
    {
        var choices = await window.Service.InstallableAsync(fromArchive);
        installFromArchive = fromArchive;
        variants.DataSource = choices;
        variants.Enabled = choices.Count > 0;
        if (choices.Count > 0) variants.SelectedIndex = 0;
        string source = fromArchive ? "Archivio locale" : "WinGet online";
        instruction.Text = source + "  ·  " + (choices.Count == 0
            ? "Nessuna applicazione disponibile per questo server."
            : "Scegli una variante e verifica la versione nel piano.");
        replace.Checked = false;
        bool conflict = Apps.Selected.Count > 0 || Patches.Selected.Count > 0;
        replace.Visible = choices.Count > 0 && conflict;
        add.Enabled = choices.Count > 0 && !conflict;
        inventory.Visible = false;
        installer.Visible = true;
    }

    private async Task AddInstall()
    {
        if (variants.SelectedItem is not AppInfo variant) return;
        var change = await window.Service.FindInstallAsync(variant.PackageId, window.Token, installFromArchive);
        window.Token.ThrowIfCancellationRequested();
        if (!change.IsInstall || change.Before.PackageId != variant.PackageId || change.Target.Id != variant.PackageId ||
            change.Target.FromArchive != installFromArchive)
            throw new InvalidOperationException("La proposta ricevuta non corrisponde all’applicazione scelta.");

        // Only replace an existing selection after the user agreed and lookup succeeded.
        Clear();
        Apps.ClearFilter();
        Patches.ClearFilter();
        policies.Visible = false;
        archiveResults = change.Target.FromArchive;
        string status = archiveResults ? "Nuova installazione da archivio" : "Nuova installazione";
        appsResult = $"{status}    {change.Before.Name}    {change.Target.Version}    {change.Before.Architecture}";
        Apps.LoadRows(new[] { new AppRow { App = change.Before, Available = change.Target.Version,
            Status = status, Offer = change } });
        Apps.CheckVisible(_ => true);
        window.ShowPage(Page.Plan);
    }

    private static bool Standard(AppRow row) => !row.App.Advanced && !row.App.LocalOnly;

    public async Task CheckAll()
    {
        // A combined scan replaces both previous lists. No old filters or approvals apply.
        Patches.ClearFilter();
        Apps.ClearFilter();
        var windows = Scan(combined: true);
        await Discover(combined: true);
        if (!windows.IsCompleted)
            window.Progress.Report(new ProgressEvent { Stage = "Windows Update", Message = "Verifica dell’origine configurata" });
        await windows;
        Patches.CheckVisible(p => !p.Sql && !p.Exclusive);
        Apps.CheckVisible(Standard);
        window.ShowPage(Page.Plan);
    }

    private async Task Scan(bool combined)
    {
        windowsResult = null;
        windowsFailed = false;
        Patches.LoadRows(Array.Empty<Patch>());
        List<Patch> patches;
        try { patches = await window.Service.ScanAsync(); }
        catch (Exception ex) when (combined && ex is not OutOfMemoryException)
        {
            windowsFailed = true;
            windowsResult = "Ricerca di Windows Update non riuscita. " + ex.Message;
            return;
        }
        Patches.LoadRows(patches);
        int eligible = patches.Count(p => p.Allowed);
        int separate = patches.Count(p => p.Allowed && (p.Sql || p.Exclusive));
        windowsResult = $"Windows Update    Installabili {eligible} (di cui SQL o esclusivi {separate})    Bloccati {patches.Count - eligible}";
    }

    private async Task Discover(bool combined = false, bool fromArchive = false)
    {
        ClearApplications();
        archiveResults = fromArchive;
        List<AppRow> rows;
        try
        {
            rows = fromArchive
                ? await window.Service.ArchivedAppsAsync(window.Progress, window.Token)
                : await window.Service.AppsAsync(window.Progress, window.Token);
        }
        catch (Exception ex) when (combined && ex is not OutOfMemoryException)
        {
            appsFailed = true;
            appsResult = "Verifica delle applicazioni non riuscita. " + ex.Message;
            return;
        }
        Apps.LoadRows(rows);
        int failed = rows.Count(r => r.LookupFailed);
        appsFailed = failed > 0;
        var offered = rows.Where(r => r.Offer != null && !r.LookupFailed).ToList();
        string source = fromArchive ? "Archivio locale" : "WinGet online";
        appsResult = $"Applicazioni ({source})    Disponibili {offered.Count} (di cui avanzati {offered.Count(r => r.App.Advanced)})    App rilevate {rows.Count}";
        if (appsFailed) appsResult += $"\nRicerche non riuscite    {failed}. Vedi i dettagli in Applicazioni.";
    }

    private async Task Rule(RuleAction action)
    {
        var row = Apps.RequireRow();
        if (row.Offer?.IsInstall == true)
            throw new InvalidOperationException("Le regole sulle versioni si applicano solo ad applicazioni già installate.");
        var app = row.App;
        var label = Italian.RuleActionName(action);
        var message = action switch
        {
            RuleAction.Confirm => "Contrassegna la versione installata come verificata e riattiva gli aggiornamenti.",
            RuleAction.Suspend => "Segnala questa versione come problematica e sospendi gli aggiornamenti dell’applicazione.",
            RuleAction.Resume => "Riattiva gli aggiornamenti. Le versioni segnalate restano escluse.",
            _ => throw new ArgumentOutOfRangeException(nameof(action), "Azione non riconosciuta.")
        };
        if (!Dialogs.Review(window, $"{label} · {app.Name}",
            $"{message}\n\nPacchetto    {app.PackageId}\nVersione installata    {app.Version}", label)) return;
        await window.Service.SetPolicyAsync(app, action);
        await Discover(fromArchive: archiveResults);
    }

    private void AppDetail()
    {
        var row = Apps.Current;
        if (row == null) return;
        var a = row.App;
        var channel = a.Channel switch { "stable" => "Stabile", "esr" => "ESR", _ => a.Channel };
        var details = new List<string> { row.Status };
        if (a.Note.Length > 0 && !row.Status.Contains(a.Note)) details.Add(a.Note);
        details.Add("");
        void Field(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) details.Add($"{label}    {value}");
        }
        Field("Produttore", a.Publisher);
        if (row.Offer == null) Field("Ricerca", archiveResults ? "Archivio locale" : "WinGet online");
        Field("Versione installata", a.Version);
        Field("Versione disponibile", row.Available);
        Field("Versione confermata", row.Good);
        Field("Installazione", a.PerUser ? "Utente corrente" : "Tutti gli utenti");
        Field("Architettura", Architecture(a));
        Field("Lingua", a.Locale);
        Field("Canale", channel);
        Field("Formato", a.Installer.ToUpperInvariant());
        Field("Prodotto", a.ProductId);
        Field("Pacchetto", a.PackageId);
        if (a.ProductId != "") Field("Modifica avanzata", DisplayText.YesNo(a.Advanced));
        if (row.Offer != null) details.Add("\n" + Summary.Change(row.Offer));
        Dialogs.Review(window, a.Name, string.Join("\n", details));
    }

    private void PatchDetail()
    {
        var p = Patches.Current;
        if (p == null) return;
        Dialogs.Review(window, p.Kb + "  " + p.Title, $"{Summary.Patch(p)}\n{p.Reason}\n\n{p.License}");
    }

    private async Task EventDetail()
    {
        var item = events.RequireRow();
        Dialogs.Review(window, item.Title, await window.Service.ExplainAsync(item));
    }
}
