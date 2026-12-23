using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

// Read-only server operations. The most recent optional backup check belongs to
// the current operator session and contains no credentials.
public sealed class ServerInspection
{
    private readonly IClock clock;
    private readonly IHost host;
    private readonly IInventory inventory;
    private readonly IUpdates updates;
    private readonly IBackup backup;
    private readonly JobJournal journal;
    internal BackupReport BackupCheck { get; private set; }

    public ServerInspection(IClock clock, IHost host, IInventory inventory, IUpdates updates,
        IBackup backup, JobJournal journal)
    {
        this.clock = clock;
        this.host = host;
        this.inventory = inventory;
        this.updates = updates;
        this.backup = backup;
        this.journal = journal;
    }

    public Task<HostSnapshot> InspectAsync() => Task.Run(host.Inspect);
    public Task<List<Patch>> ScanAsync() => Task.Run(updates.Scan);
    public Task<List<UpdateEvent>> UpdateHistoryAsync() => Task.Run(updates.History);
    public Task<List<string>> DiagnoseAsync() => Task.Run(updates.Diagnose);

    public Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token)
    {
        BackupCheck = new BackupReport { Host = request.Host, Summary = "Backup check incomplete." };
        return Task.Run(async () => BackupCheck = await backup.CheckAsync(request, token).ConfigureAwait(false), token);
    }

    public Task<Job> AuditAsync() => Task.Run(() =>
    {
        var start = clock.UtcNow;
        var job = JobJournal.Create(host.Inspect());
        job.StartedUtc = job.StartUtc = start;
        job.Backup = BackupCheck;
        job.Warnings.AddRange(job.Baseline.Issues);
        job.Log.AddRange(job.Baseline.Notes);
        try
        {
            foreach (var item in inventory.Read())
                job.Log.Add($"{item.Name} · {item.Version} · {item.Architecture} · {item.Publisher} · {item.Note}");
        }
        catch (Exception ex) { job.Warnings.Add("Application inventory unavailable. " + ex.Message); }
        try { job.Updates = updates.Scan(); }
        catch (Exception ex) { job.Warnings.Add("Windows scan unavailable. " + ex.Message); }
        try
        {
            job.Log.AddRange(updates.Diagnose());
            foreach (var item in updates.History().Where(e => !e.DefinitionUpdate).OrderByDescending(e => e.Utc).Take(20))
                job.Log.Add(FormattableString.Invariant(
                    $"{new DateTime(item.Utc, DateTimeKind.Utc):u} · {item.Operation} · {item.Result} · {item.Title} · {item.Code}"));
        }
        catch (Exception ex) { job.Warnings.Add("Windows diagnostics unavailable. " + ex.Message); }
        job.EndUtc = clock.UtcNow;
        job.Checked = !job.Warnings.Any();
        journal.Finish(job, Phase.Completed, "Read-only audit. No changes requested.");
        return job;
    });
}
