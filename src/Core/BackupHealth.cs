using System;
using System.Collections.Generic;
using System.Globalization;

namespace ServerPatch.Core;

public sealed class BackupAttempt
{
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? Succeeded { get; set; }
}

public sealed class BackupSnapshot
{
    public DateTimeOffset Observed { get; set; }
    public bool ProtectionHealthy { get; set; }
    public bool OperationActive { get; set; }
    public List<BackupAttempt> Policies { get; } = new();

    public BackupReport Assess(string host, string tenant, int maxHours, DateTimeOffset now)
    {
        if (maxHours < 1 || maxHours > 168)
            throw new ArgumentOutOfRangeException(nameof(maxHours), "Scegli un’età massima del backup compresa tra 1 e 168 ore.");

        var issues = new List<string>();
        if (Observed > now || now - Observed >= TimeSpan.FromMinutes(30))
            issues.Add("I dati sulla risorsa hanno una data futura o risalgono ad almeno 30 minuti fa.");
        if (!ProtectionHealthy) issues.Add("Verifica lo stato di protezione complessivo.");
        if (OperationActive) issues.Add("Un’operazione di protezione è in corso o in attesa di verifica.");
        if (Policies.Count == 0) issues.Add("Nessun criterio di backup trovato per questo server.");

        var details = new List<string>();
        long oldestSuccess = Policies.Count == 0 ? 0 : long.MaxValue;
        for (int i = 0; i < Policies.Count; i++)
        {
            var policy = Policies[i];
            string name = "Criterio " + (i + 1).ToString(CultureInfo.InvariantCulture);
            details.Add($"{name} · ultimo tentativo {Format(policy.Started)}, ultimo backup riuscito {Format(policy.Succeeded)}.");
            oldestSuccess = Math.Min(oldestSuccess, policy.Succeeded?.UtcTicks ?? 0);

            if (!policy.Started.HasValue || !policy.Succeeded.HasValue)
                issues.Add($"{name} · date mancanti o non valide.");
            else if (policy.Started > Observed || policy.Succeeded > Observed)
                issues.Add($"{name} · alcune date sono successive alla raccolta dei dati.");
            else
            {
                if (policy.Started > policy.Succeeded)
                    issues.Add($"{name} · dopo l’ultimo backup riuscito risulta un tentativo senza conferma di esito positivo.");
                if (now - policy.Succeeded.Value > TimeSpan.FromHours(maxHours))
                    issues.Add($"{name} · l’ultimo backup è più vecchio del limite consentito.");
            }
        }

        string outcome = issues.Count > 0 ? string.Join(" ", issues) : "Risultano backup recenti riusciti.";
        return new BackupReport
        {
            Host = host,
            Tenant = tenant,
            Healthy = issues.Count == 0,
            CheckedUtc = Observed.UtcTicks,
            LastSuccessUtc = oldestSuccess,
            Summary = $"{outcome} Dati rilevati il {Format(Observed)}. {string.Join(" ", details)} Verifica le destinazioni e la possibilità di ripristino nella console di backup."
        };
    }

    private static string Format(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("u", CultureInfo.InvariantCulture) ?? "data sconosciuta";
}
