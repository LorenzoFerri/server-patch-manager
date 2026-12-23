using System;
using System.Collections.Generic;
using System.Linq;

namespace ServerPatch.Core;

public static class Safety
{
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] Services =
        { "NTDS", "Netlogon", "DFSR", "DNS", "DHCPServer", "W3SVC", "LanmanServer", "vmms" };

    public static bool Critical(string name) => Services.Contains(name, Id) ||
        new[] { "MSSQL", "SQLAgent", "Acronis" }.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase));

    public static bool Active(Phase phase) => phase is Phase.Scheduled or Phase.Running or Phase.WaitingRestart
        or Phase.RestartRequested or Phase.Verifying or Phase.ReviewRequired;

    public static void Require(bool valid, string detail)
    {
        if (!valid) throw new InvalidOperationException(detail);
    }

    public static void CheckPlan(Job job, long now)
    {
        Timing.Validate(job, now);
        Require(job.BackupConfirmed, "Verifica il backup e la possibilità di ripristino prima di continuare.");
        if (job.Backup != null)
            Require(job.Backup.Healthy && Id.Equals(job.Backup.Host, job.Host) &&
                job.Backup.CheckedUtc <= now && now - job.Backup.CheckedUtc < 30 * Timing.Minute,
                "Ripeti la verifica del backup. I dati sono incompleti, segnalano problemi o non sono più aggiornati.");
        Require(job.Apps.Count + job.Updates.Count > 0, "Seleziona almeno un aggiornamento.");
        Require(job.Updates.All(p => p.Allowed) && job.Updates.Select(p => p.Id).Distinct(Id).Count() == job.Updates.Count,
            "Uno o più aggiornamenti sono bloccati o duplicati.");
        Require(!job.Updates.Any(p => p.Exclusive) || job.Updates.Count == 1,
            "Pianifica separatamente gli aggiornamenti di Windows che richiedono un’installazione esclusiva.");
        Require(job.SqlApproved || !job.Updates.Any(p => p.Sql), "Gli aggiornamenti SQL richiedono un’approvazione esplicita.");
        Require(job.LicenseApproved || !job.Updates.Any(p => p.LicenseHash != ""), "Esamina le condizioni di licenza.");
        Require(job.Apps.Select(a => a.Target.Id).Distinct(Id).Count() == job.Apps.Count, "Applicazione selezionata più volte.");
        Require(job.AdvancedApproved || !job.Apps.Any(a => a.Before.Advanced), "Esamina le modifiche avanzate alle applicazioni.");
        Require(job.AllowAdoption || !job.Apps.Any(a => a.Action == PackageAction.Adopt),
            "Approva esplicitamente il passaggio delle applicazioni esistenti alla gestione con Chocolatey.");
        Require(job.AllowMissing || !job.Apps.Any(a => a.AllowMissing), "Manca il pacchetto della versione precedente.");
        Require(!job.Apps.Any(a => a.Before.LocalOnly) ||
            !job.Deferred && job.Apps.Count == 1 && job.Updates.Count == 0,
            "Per ciascun pacchetto locale del produttore serve una sessione di manutenzione immediata separata.");
    }

    public static void CheckHost(Job job, HostSnapshot current, bool restart = false)
    {
        var original = job.Baseline;
        Require(current.Issues.Count == 0, "Verifica incompleta. " + string.Join(" ", current.Issues));
        Require(current.Admin && current.Server && ServerCapabilities.MaintenanceBuild(current.Build) &&
            current.Role is >= 2 and <= 5 && !current.Cluster, "La manutenzione è consentita solo sui sistemi Windows Server approvati che non fanno parte di un cluster.");
        if (!restart && job.Apps.Any(a => a.Action != PackageAction.Online))
        {
            Require(ServerCapabilities.CanRunChocolatey(current.Build), ServerCapabilities.FrameworkLimit);
            Require(string.IsNullOrEmpty(current.ApplicationIssue), current.ApplicationIssue);
        }
        Require(Id.Equals(job.Host, current.Host) && current.Build == original.Build &&
            current.Role == original.Role && current.HyperV == original.HyperV && current.BootId == original.BootId &&
            current.Source == original.Source && current.Zone == original.Zone, "Sono cambiati il server, il ruolo, l’ultimo avvio, l’origine degli aggiornamenti o il fuso orario.");
        Require(current.FreeBytes >= Math.Max(10, job.ReserveGb) * 1073741824L, "Spazio di riserva insufficiente sul disco di sistema.");
        Require(!current.Busy && !current.ForcedRestart, "È in corso un’installazione o è attivo un criterio di riavvio automatico.");
        Require(restart || !current.PendingRestart, "Un riavvio è già in sospeso.");
        Require(!job.AllowDisconnected || current.Role == 3 && !current.HyperV, "L’eccezione per le sessioni RDP è riservata ai server membri del dominio.");
        if (current.HyperV) CheckGuests(job, current);
        if (job.RestartUtc != 0 && current.Role >= 4)
        {
            Require(job.AllowDomainRestart, "Approva prima il riavvio del controller di dominio.");
            CheckDomain(job, current);
        }
        Require(!job.CoordinateDomain || job.RestartUtc != 0 && current.Role >= 4 && current.DomainControllers > 1,
            "Il coordinamento del riavvio richiede un dominio con più controller e un riavvio pianificato.");

        if (!restart) return;
        Require(job.Deferred && job.RestartUtc > 0 && job.RestartNeeded &&
            (current.PendingRestart || job.Results.Any(r => r.Success && (r.Restart || r.BatchRestart))), "Il riavvio non è necessario o non è autorizzato.");
        Require(current.ActiveSessions == 0 && current.DisconnectedRdp >= 0 &&
            (current.DisconnectedRdp == 0 || job.AllowDisconnected), "Le sessioni utente attive o non verificate impediscono il riavvio.");
        Require(current.OpenFiles == 0, "I file SMB aperti o non verificati impediscono il riavvio.");
        Require(!MissingCritical(job, current).Any(), "Manca un servizio critico o una condivisione.");
    }

    public static IEnumerable<string> MissingCritical(Job job, HostSnapshot current) =>
        job.Baseline.RunningServices.Where(Critical).Except(current.RunningServices, Id)
            .Concat(job.Baseline.Shares.Except(current.Shares, Id));

    public static void CheckDomain(Job job, HostSnapshot host)
    {
        Require(host.DomainHealthy && host.DomainControllers > 0 &&
            job.Baseline.DomainControllers == host.DomainControllers &&
            Id.Equals(job.Domain, host.Domain) && Id.Equals(job.Pdc, host.Pdc) &&
            (host.DomainControllers == 1 ? job.AllowSingleDomain :
                host.Partner.Length > 0 && Id.Equals(job.Partner, host.Partner)),
            "Impossibile confermare lo stato del dominio, la topologia o l’autorizzazione.");
    }

    private static bool Idle(Guest guest) => guest.State == 3 && guest.Health == 5 &&
        guest.OperationalStatus.SequenceEqual(new[] { 2 });

    private static void CheckGuests(Job job, HostSnapshot host)
    {
        Require(job.AllowHyperV, "Conferma la manutenzione di Hyper-V.");
        if (job.RestartUtc > 0)
        {
            Require(host.Build is not (6002 or 6003), "Windows Server 2008 SP2 non può verificare le operazioni delle macchine virtuali prima di riavviare l’host Hyper-V.");
            Require(job.AllowHyperVRestart && !job.AllowRunningGuests && job.Baseline.Guests.All(Idle),
                "Per riavviare l’host Hyper-V serve un’approvazione separata. Tutte le macchine virtuali devono essere spente e senza operazioni in corso.");
        }
        foreach (var current in host.Guests.Where(g => !Idle(g)))
            Require(job.RestartUtc == 0 && job.AllowRunningGuests && job.Baseline.Guests.Any(g =>
                Id.Equals(g.Id, current.Id) && g.State == current.State && g.Health == current.Health &&
                g.OperationalStatus.SequenceEqual(current.OperationalStatus)),
                $"La macchina virtuale {current.Name} è attiva, è cambiata o ha un’operazione in corso.");
    }
}
