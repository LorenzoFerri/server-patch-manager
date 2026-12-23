using System;
using System.Globalization;
using System.Linq;
using System.Text;
using ServerPatch.Core;
using static ServerPatch.Core.DisplayText;

namespace ServerPatch.Desktop;

// The underlying policy values and product identifiers must survive review unchanged.
internal static class Italian
{
    public static string DomainRole(int role) => role switch
    {
        0 or 1 => "Postazione di lavoro",
        2 => "Server autonomo",
        3 => "Server membro del dominio",
        4 or 5 => "Controller di dominio",
        _ => "Ruolo non verificato"
    };

    public static string HostRoles(HostSnapshot host) => DomainRole(host.Role) + (host.HyperV switch
    {
        true => " · Host Hyper-V",
        false => "",
        _ => " · Stato di Hyper-V non verificato"
    });

    public static string RuleActionName(RuleAction action) => action switch
    {
        RuleAction.Confirm => "Conferma versione",
        RuleAction.Suspend => "Sospendi versione",
        RuleAction.Resume => "Riprendi aggiornamenti",
        _ => throw new ArgumentOutOfRangeException(nameof(action), "Azione non riconosciuta.")
    };

    public static string Category(string category) =>
        string.Join(", ", (category ?? "").Split(new[] { ", " }, StringSplitOptions.None).Select(value => value switch
        {
            "Security" => "Sicurezza",
            "Critical" => "Aggiornamento critico",
            "Definitions" => "Definizioni",
            "Unsupported" => "Categoria non supportata",
            _ => value
        }));
}

internal static class Summary
{
    public static string When(long ticks) => ticks <= 0 ? "—" :
        new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static string Elapsed(Job job)
    {
        long end = job.EndedUtc > 0 ? job.EndedUtc : job.UpdatedUtc;
        if (job.StartedUtc <= 0 || end < job.StartedUtc) return "—";
        var duration = TimeSpan.FromTicks(end - job.StartedUtc);
        return duration.ToString(duration.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss", CultureInfo.InvariantCulture);
    }

    public static string Guest(Guest guest) =>
        $"{guest.Name}    {guest.Detail}    Stato {guest.State}    Integrità {guest.Health}    Operazioni [{string.Join(", ", guest.OperationalStatus)}]";

    public static string Patch(Patch item) =>
        $"{item.Title}   {item.Kb}   {Italian.Category(item.Category)}\n{item.Id}  rev. {item.Revision}    SQL {YesNo(item.Sql)}    Installazione separata {YesNo(item.Exclusive)}";

    public static string Change(AppChange item) =>
        $"{(item.IsInstall ? "Nuova installazione" : "Aggiornamento")}    {item.Before.Name}    {item.Before.Architecture}   {item.Before.Locale}\n" +
        $"{item.Target.Id}    {(item.IsInstall ? "Versione " : item.Before.Version + " → ")}{item.Target.Version}\n" +
        (item.Before.ProductId == "putty" && !item.IsInstall
            ? "Il pacchetto MSI di PuTTY sostituirà la versione installata della stessa architettura.\n" : "") +
        (item.Target.FromArchive
            ? $"Origine    Archivio locale\nIndirizzo originale    {item.Target.Source}\n"
            : $"Origine    WinGet online\nIndirizzo di download    {item.Target.Source}\n") +
        $"SHA-256    {item.Target.Hash}\n";

    public static string Session(Job job)
    {
        var b = new StringBuilder();
        b.AppendLine($"{job.Host}    {job.Baseline.OS}    {job.Baseline.Zone}");
        b.AppendLine(Italian.HostRoles(job.Baseline));
        b.AppendLine($"{job.Id}    {PhaseName(job.Phase)}    {job.Status}");
        if (job.StartedUtc > 0)
            b.AppendLine($"Inizio    {When(job.StartedUtc)}    Fine    {When(job.EndedUtc)}    Durata    {Elapsed(job)}");
        if (!string.IsNullOrEmpty(job.ReportPath)) b.AppendLine("Rapporto    " + job.ReportPath);
        b.AppendLine($"Intervento previsto    {When(job.StartUtc)}   →   {When(job.EndUtc)}");
        b.AppendLine($"Riavvio    {(job.RestartUtc == 0 ? "Non autorizzato" : (job.EarlyRestart ? "Entro il " : "") + When(job.RestartUtc))}");
        b.AppendLine($"Riavvio necessario    {YesNo(job.RestartNeeded)}    Verifiche finali eseguite    {YesNo(job.Checked)}    Da esaminare    {YesNo(job.NeedsReview)}");
        b.AppendLine($"Backup verificato dall’operatore    {YesNo(job.BackupConfirmed)}");
        if (job.Backup != null) b.AppendLine(job.Backup.Summary);
        b.AppendLine($"Applicazioni    {job.Apps.Count}    Aggiornamenti Windows    {job.Updates.Count}    Risultati    {job.Results.Count}");
        foreach (var warning in job.Warnings) b.AppendLine("Avviso    " + warning);
        foreach (var result in job.Results)
            b.AppendLine($"{result.Name}   {result.Version}   {(result.Success ? "Riuscito" : "Non riuscito")}    {result.Code}    {result.Message}");

        foreach (var item in job.Apps) b.AppendLine(Change(item));
        if (job.Updates.Count != 0)
        {
            b.AppendLine("\nOrigine aggiornamenti Windows    " + job.Baseline.Source);
            foreach (var patch in job.Updates) b.AppendLine(Patch(patch));
        }
        b.AppendLine($"\nAutorizzazioni    SQL {YesNo(job.SqlApproved)}    Licenze accettate {YesNo(job.LicenseApproved)}    Modifiche avanzate {YesNo(job.AdvancedApproved)}");
        b.AppendLine($"Sessioni RDP disconnesse ammesse {YesNo(job.AllowDisconnected)}");
        if (job.AllowHyperV)
        {
            b.AppendLine($"Hyper-V    Riavvio host {YesNo(job.AllowHyperVRestart)}    Macchine virtuali attive ammesse {YesNo(job.AllowRunningGuests)}");
            foreach (var guest in job.Baseline.Guests) b.AppendLine(Guest(guest));
        }
        if (job.AllowDomainRestart)
            b.AppendLine($"Riavvio controller di dominio    {job.Domain}    Interruzione del servizio su controller unico ammessa {YesNo(job.AllowSingleDomain)}\n" +
                $"Partner    {job.Partner}    PDC    {job.Pdc}    Coordinamento {YesNo(job.CoordinateDomain)}");
        return b.ToString();
    }
}
