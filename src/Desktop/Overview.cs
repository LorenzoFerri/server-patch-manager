using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Overview
{
    private readonly MainWindow window;
    private readonly Label hostName = Ui.Heading("");
    private readonly Label alerts = Ui.Caption("");
    private readonly Button pending;
    private string pendingId;
    private readonly ItemTable<Fact> facts = new("Inventario del server");
    private HostSnapshot host;
    private sealed class Fact
    {
        public string Name { get; }
        public string Value { get; }
        public Fact(string name, object value)
        {
            Name = name;
            Value = value switch
            {
                bool flag => DisplayText.YesNo(flag),
                -1 or "unknown" => "Dato non disponibile",
                _ => Convert.ToString(value)
            };
        }
    }

    public Control Content { get; }
    public bool Loaded => host != null;

    public Overview(MainWindow window)
    {
        this.window = window;
        var commands = Ui.Row(
            window.Command("Cerca aggiornamenti", window.Selection.CheckAll, true),
            window.Command("Aggiorna dati", Refresh),
            window.Command("Verifica Acronis", Backup, cancellable: true),
            window.Command("Genera rapporto", async () => await window.Sessions.Open((await window.Service.AuditAsync()).Id)),
            window.Command("Impostazioni", Edit),
            window.Command("Importa profilo", Import),
            window.Command("Esporta profilo", Export));
        facts.Column("Proprietà", 200, f => f.Name).Column("Valore", 520, f => f.Value);
        facts.Activated += () => Dialogs.Review(window, facts.Current.Name, facts.Current.Value);
        alerts.MaximumSize = new System.Drawing.Size(570, 0);
        hostName.Margin = new Padding(0, 5, 14, 8);
        pending = window.Command("Interventi in sospeso", () => window.Sessions.Open(pendingId));
        pending.Visible = false;
        pending.ForeColor = Ui.Warning;
        var hostBar = Ui.Row(hostName, alerts, pending);
        Content = Ui.Layout(Ui.Layout(facts, hostBar), commands);
    }

    public async Task Refresh()
    {
        host = await window.Service.InspectAsync();
        var settings = await window.Service.SettingsAsync();
        window.Text = $"{host.Host}  |  Server Patch Manager";
        hostName.Text = host.Host;
        alerts.ForeColor = host.Issues.Count == 0 ? Ui.Muted : Ui.Warning;
        alerts.Text = host.Issues.Count == 0 ? "Doppio clic su una riga per vedere i dettagli."
            : $"Verifiche da completare    {host.Issues.Count}";
        var rows = new List<Fact>();
        rows.AddRange(host.Issues.Select(s => new Fact("Attenzione", s)));
        rows.AddRange(host.Notes.Select(s => new Fact("Nota", s)));
        rows.AddRange(new Fact[]
        {
            new("Sistema operativo", $"{host.OS}  /  build {host.Build}"),
            new("Ruolo", host.Role switch
            {
                0 or 1 => "Postazione di lavoro",
                2 => "Server autonomo",
                3 => "Server membro del dominio",
                4 or 5 => "Controller di dominio",
                _ => $"Sconosciuto ({host.Role})"
            }),
            new("Cluster", host.Cluster), new("Hyper-V", host.HyperV),
            new("Disco di sistema", $"{host.FreeBytes / 1073741824d:N1} GiB liberi   /   riserva minima di {settings.ReserveGb} GiB"),
            new("Identificativo di avvio", host.BootId), new("Fuso orario", host.Zone), new("Origine Windows Update", host.Source),
            new("Aggiornamenti app", "Catalogo WinGet e download diretto dai produttori"),
            new("Riavvio in sospeso", host.PendingRestart), new("Riavvio forzato da criterio", host.ForcedRestart),
            new("Installazione in corso", host.Busy), new("Sessioni attive", host.ActiveSessions),
            new("Sessioni RDP disconnesse", host.DisconnectedRdp), new("File SMB aperti", host.OpenFiles),
            new("Servizi in esecuzione", string.Join(", ", host.RunningServices)), new("Condivisioni", string.Join(", ", host.Shares)),
            new("Chocolatey (facoltativo)", string.IsNullOrEmpty(host.ApplicationIssue)
                ? "Per verificare Chocolatey, scegli «Cerca nell’archivio» in Applicazioni." : host.ApplicationIssue),
            new("Archivio pacchetti", settings.CachePath.Length == 0 ? "Percorso predefinito del server" : settings.CachePath),
            new("Origine Chocolatey", settings.OnlineSource.Length == 0 ? "Non configurata" : settings.OnlineSource),
            new("Esclusioni del profilo", string.Join(", ", settings.Exclusions))
        });
        if (host.Role is 4 or 5) rows.AddRange(new Fact[]
        {
            new("Dominio", host.Domain), new("Dominio integro", host.DomainHealthy),
            new("Controller di dominio", host.DomainControllers), new("PDC", host.Pdc), new("Controller partner", host.Partner)
        });
        rows.AddRange(host.Guests.Select(g => new Fact(g.Name, Summary.Guest(g))));
        facts.LoadRows(rows);
        window.Configure(settings);
        await LoadNotice();
    }

    public async Task LoadNotice()
    {
        var unfinished = (await window.Service.HistoryAsync()).Where(job => Safety.Active(job.Phase)).ToList();
        if (window.IsDisposed) return;
        pendingId = unfinished.FirstOrDefault()?.Id;
        pending.Visible = pendingId != null;
        pending.Text = $"Interventi in sospeso ({unfinished.Count})";
    }

    private async Task Backup()
    {
        var request = Dialogs.Backup(window, host?.Host ?? "");
        if (request == null) return;
        try
        {
            var report = await window.Service.CheckBackupAsync(request, window.Token);
            Dialogs.Review(window, report.Healthy ? "Backup recente rilevato" : "Backup da verificare", report.Summary);
        }
        finally { request.Token = ""; }
    }

    private async Task Import()
    {
        string file = Dialogs.JsonFile(window, "Importa profilo");
        if (file == null || !Dialogs.Review(window, "Sostituire il profilo attuale?",
            $"Controlla i parametri di manutenzione, le associazioni dei pacchetti, gli ID monitorati e le esclusioni in {Path.GetFileName(file)}. " +
            "Il server conserva l’archivio, l’origine Chocolatey e le regole sulle versioni.",
            "Importa profilo")) return;
        await window.Service.ImportSettingsAsync(file);
        await Refresh();
    }

    private async Task Export()
    {
        string file = Dialogs.JsonFile(window, "Esporta profilo", true);
        if (file != null) await window.Service.ExportSettingsAsync(file);
    }

    private async Task Edit()
    {
        var settings = await window.Service.SettingsAsync();
        if (!Dialogs.EditProfile(window, settings)) return;
        await window.Service.SaveSettingsAsync(settings);
        await Refresh();
    }
}
