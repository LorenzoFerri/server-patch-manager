using System;
using System.Globalization;
using System.Text;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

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
        $"{guest.Name}    {guest.Detail}    State {guest.State}    Health {guest.Health}    Operations [{string.Join(", ", guest.OperationalStatus)}]";

    public static string Patch(Patch item) =>
        $"{item.Title}   {item.Kb}   {item.Category}\n{item.Id}  rev {item.Revision}    SQL {item.Sql}    Exclusive {item.Exclusive}";

    public static string Change(AppChange item) =>
        $"{item.Action}   {item.Before.Name}    {item.Before.Architecture}   {item.Before.Locale}\n" +
        $"{item.Target.Id}    {item.Before.Version} → {item.Target.Version}    {item.Target.Hash}\n" +
        (item.AllowMissing ? "Previous installer unavailable\n" : "");

    public static string Session(Job job)
    {
        var b = new StringBuilder();
        b.AppendLine($"{job.Host}    {job.Baseline.OS}    {job.Baseline.Zone}");
        b.AppendLine($"{job.Id}    {job.Phase}    {job.Status}");
        if (job.StartedUtc > 0)
            b.AppendLine($"Started    {When(job.StartedUtc)}    Finished    {When(job.EndedUtc)}    Elapsed    {Elapsed(job)}");
        if (!string.IsNullOrEmpty(job.ReportPath)) b.AppendLine("Report    " + job.ReportPath);
        b.AppendLine($"Window    {When(job.StartUtc)}   →   {When(job.EndUtc)}");
        b.AppendLine($"Restart    {(job.RestartUtc == 0 ? "Disabled" : (job.EarlyRestart ? "Up to " : "") + When(job.RestartUtc))}");
        b.AppendLine($"Restart needed    {job.RestartNeeded}     Final checks    {job.Checked}     Review needed    {job.NeedsReview}");
        b.AppendLine($"Backup checked by operator    {job.BackupConfirmed}");
        if (job.Backup != null) b.AppendLine(job.Backup.Summary);
        b.AppendLine($"Applications    {job.Apps.Count}    Windows updates    {job.Updates.Count}    Results    {job.Results.Count}");
        foreach (var warning in job.Warnings) b.AppendLine("Warning    " + warning);
        foreach (var result in job.Results)
            b.AppendLine($"{result.Name}   {result.Version}   {(result.Success ? "Success" : "Failed")}    {result.Code}    {result.Message}");

        if (job.Apps.Count != 0)
        {
            b.AppendLine($"\nArchive    {job.FeedPath}\nSHA-256    {job.FeedHash}");
            foreach (var item in job.Apps) b.AppendLine(Change(item));
        }
        if (job.Updates.Count != 0)
        {
            b.AppendLine("\nWindows source    " + job.Baseline.Source);
            foreach (var patch in job.Updates) b.AppendLine(Patch(patch));
        }
        b.AppendLine($"\nAuthorizations    SQL {job.SqlApproved}    Licenses {job.LicenseApproved}    Advanced {job.AdvancedApproved}");
        b.AppendLine($"Adoption {job.AllowAdoption}    Previous package optional {job.AllowMissing}    Disconnected RDP {job.AllowDisconnected}");
        if (job.AllowHyperV)
        {
            b.AppendLine($"Hyper-V    Host restart {job.AllowHyperVRestart}    Active guest exception {job.AllowRunningGuests}");
            foreach (var guest in job.Baseline.Guests) b.AppendLine(Guest(guest));
        }
        if (job.AllowDomainRestart)
            b.AppendLine($"Domain restart    {job.Domain}    Single controller {job.AllowSingleDomain}\n" +
                $"Partner    {job.Partner}    PDC    {job.Pdc}    Coordinate {job.CoordinateDomain}");
        return b.ToString();
    }
}
