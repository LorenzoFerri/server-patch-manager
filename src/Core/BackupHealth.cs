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
            throw new ArgumentOutOfRangeException(nameof(maxHours), "Choose a backup age between 1 and 168 hours.");

        var issues = new List<string>();
        if (Observed > now || now - Observed >= TimeSpan.FromMinutes(30))
            issues.Add("The resource snapshot is in the future or at least 30 minutes old.");
        if (!ProtectionHealthy) issues.Add("The aggregate protection status needs review.");
        if (OperationActive) issues.Add("A protection operation is active or unresolved.");
        if (Policies.Count == 0) issues.Add("No machine backup policy was found.");

        var details = new List<string>();
        long oldestSuccess = Policies.Count == 0 ? 0 : long.MaxValue;
        for (int i = 0; i < Policies.Count; i++)
        {
            var policy = Policies[i];
            string name = "Policy " + (i + 1).ToString(CultureInfo.InvariantCulture);
            details.Add($"{name} last attempt {Format(policy.Started)}, last success {Format(policy.Succeeded)}.");
            oldestSuccess = Math.Min(oldestSuccess, policy.Succeeded?.UtcTicks ?? 0);

            if (!policy.Started.HasValue || !policy.Succeeded.HasValue)
                issues.Add($"{name} has missing or invalid dates.");
            else if (policy.Started > Observed || policy.Succeeded > Observed)
                issues.Add($"{name} has dates after the snapshot.");
            else
            {
                if (policy.Started > policy.Succeeded)
                    issues.Add($"{name} has a later attempt without a confirmed success.");
                if (now - policy.Succeeded.Value > TimeSpan.FromHours(maxHours))
                    issues.Add($"{name} exceeds the allowed backup age.");
            }
        }

        string outcome = issues.Count > 0 ? string.Join(" ", issues) : "Recent successful backups reported.";
        return new BackupReport
        {
            Host = host,
            Tenant = tenant,
            Healthy = issues.Count == 0,
            CheckedUtc = Observed.UtcTicks,
            LastSuccessUtc = oldestSuccess,
            Summary = $"{outcome} Snapshot {Format(Observed)}. {string.Join(" ", details)} Check destinations and restore readiness in the backup console."
        };
    }

    private static string Format(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("u", CultureInfo.InvariantCulture) ?? "unknown";
}

