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
        Require(job.BackupConfirmed, "Verify backup and restore readiness before continuing.");
        if (job.Backup != null)
            Require(job.Backup.Healthy && Id.Equals(job.Backup.Host, job.Host) &&
                job.Backup.CheckedUtc <= now && now - job.Backup.CheckedUtc < 30 * Timing.Minute,
                "Refresh the backup check. The response was incomplete, unhealthy or expired.");
        Require(job.Apps.Count + job.Updates.Count > 0, "Select at least one update.");
        Require(job.Updates.All(p => p.Allowed) && job.Updates.Select(p => p.Id).Distinct(Id).Count() == job.Updates.Count,
            "One or more updates are blocked or repeated.");
        Require(!job.Updates.Any(p => p.Exclusive) || job.Updates.Count == 1,
            "Schedule an exclusive Windows update separately.");
        Require(job.SqlApproved || !job.Updates.Any(p => p.Sql), "SQL updates require explicit approval.");
        Require(job.LicenseApproved || !job.Updates.Any(p => p.LicenseHash != ""), "Review the license terms.");
        Require(job.Apps.Select(a => a.Target.Id).Distinct(Id).Count() == job.Apps.Count, "Duplicate application.");
        Require(job.AdvancedApproved || !job.Apps.Any(a => a.Before.Advanced), "Review advanced application changes.");
        Require(job.AllowAdoption || !job.Apps.Any(a => a.Action == PackageAction.Adopt),
            "Explicitly approve bringing existing applications under Chocolatey management.");
        Require(job.AllowMissing || !job.Apps.Any(a => a.AllowMissing), "A previous package is missing.");
        Require(!job.Apps.Any(a => a.Before.LocalOnly) ||
            !job.Deferred && job.Apps.Count == 1 && job.Updates.Count == 0,
            "Local vendor packages need one dedicated immediate maintenance window.");
    }

    public static void CheckHost(Job job, HostSnapshot current, bool restart = false)
    {
        var original = job.Baseline;
        Require(current.Issues.Count == 0, "Incomplete inspection. " + string.Join(" ", current.Issues));
        Require(current.Admin && current.Server && ServerCapabilities.MaintenanceBuild(current.Build) &&
            current.Role is >= 2 and <= 5 && !current.Cluster, "Maintenance requires an approved non-clustered Windows Server.");
        if (job.Apps.Count > 0 && !restart)
        {
            Require(ServerCapabilities.CanRunChocolatey(current.Build), ServerCapabilities.FrameworkLimit);
            Require(string.IsNullOrEmpty(current.ApplicationIssue), current.ApplicationIssue);
        }
        Require(Id.Equals(job.Host, current.Host) && current.Build == original.Build &&
            current.Role == original.Role && current.HyperV == original.HyperV && current.BootId == original.BootId &&
            current.Source == original.Source && current.Zone == original.Zone, "Server, role, boot, update source or time zone changed.");
        Require(current.FreeBytes >= Math.Max(10, job.ReserveGb) * 1073741824L, "System disk reserve is insufficient.");
        Require(!current.Busy && !current.ForcedRestart, "An installer is busy or automatic restart policy is enabled.");
        Require(restart || !current.PendingRestart, "A restart is already pending.");
        Require(!job.AllowDisconnected || current.Role == 3 && !current.HyperV, "RDP exception is limited to member servers.");
        if (current.HyperV) CheckGuests(job, current);
        if (job.RestartUtc != 0 && current.Role >= 4)
        {
            Require(job.AllowDomainRestart, "Approve a domain controller restart first.");
            CheckDomain(job, current);
        }
        Require(!job.CoordinateDomain || job.RestartUtc != 0 && current.Role >= 4 && current.DomainControllers > 1,
            "Domain coordination requires a restart on a multi-controller domain.");

        if (!restart) return;
        Require(job.Deferred && job.RestartUtc > 0 && job.RestartNeeded &&
            (current.PendingRestart || job.Results.Any(r => r.Success && (r.Restart || r.BatchRestart))), "Restart is unnecessary or unauthorized.");
        Require(current.ActiveSessions == 0 && current.DisconnectedRdp >= 0 &&
            (current.DisconnectedRdp == 0 || job.AllowDisconnected), "Active or unverified user sessions block restart.");
        Require(current.OpenFiles == 0, "Open or unverified SMB files block restart.");
        Require(!MissingCritical(job, current).Any(), "A critical service or share is missing.");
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
            "Domain health, topology or consent could not be confirmed.");
    }

    private static bool Idle(Guest guest) => guest.State == 3 && guest.Health == 5 &&
        guest.OperationalStatus.SequenceEqual(new[] { 2 });

    private static void CheckGuests(Job job, HostSnapshot host)
    {
        Require(job.AllowHyperV, "Confirm Hyper-V maintenance.");
        if (job.RestartUtc > 0)
        {
            Require(host.Build is not (6002 or 6003), "Server 2008 SP2 cannot verify guest operations for a Hyper-V restart.");
            Require(job.AllowHyperVRestart && !job.AllowRunningGuests && job.Baseline.Guests.All(Idle),
                "A Hyper-V restart needs separate approval and all VMs off and idle.");
        }
        foreach (var current in host.Guests.Where(g => !Idle(g)))
            Require(job.RestartUtc == 0 && job.AllowRunningGuests && job.Baseline.Guests.Any(g =>
                Id.Equals(g.Id, current.Id) && g.State == current.State && g.Health == current.Health &&
                g.OperationalStatus.SequenceEqual(current.OperationalStatus)),
                $"Virtual machine {current.Name} is active, changed or has an operation in progress.");
    }
}
