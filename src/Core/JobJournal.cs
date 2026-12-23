using System;
using System.Globalization;
using System.Linq;

namespace ServerPatch.Core;

public sealed class JobJournal
{
    private readonly IStore store;
    private readonly IReports reports;
    private readonly IClock clock;

    public JobJournal(IStore store, IReports reports, IClock clock)
    {
        this.store = store;
        this.reports = reports;
        this.clock = clock;
    }

    // The caller holds the cross-process admission lock until the plan is committed.
    public void EnsureIdle()
    {
        var active = store.History().FirstOrDefault(j => Safety.Active(j.Phase));
        if (active != null)
            throw new InvalidOperationException($"Sessione {active.Id} · {DisplayText.PhaseName(active.Phase)}. Controllala in «Sessioni» prima di proseguire.");
    }

    public static Job Create(HostSnapshot snapshot) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Host = snapshot.Host, OperatorSid = snapshot.OperatorSid,
        Baseline = snapshot, Pdc = snapshot.Pdc, Domain = snapshot.Domain, Partner = snapshot.Partner
    };

    public void Record(Job job, Phase phase, string status, int percent = -1)
    {
        job.UpdatedUtc = clock.UtcNow;
        job.Phase = phase;
        job.NeedsReview = phase == Phase.ReviewRequired;
        job.Percent = percent;
        if (job.Status != status)
        {
            var stamp = new DateTime(job.UpdatedUtc, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture);
            job.Log.Add(stamp + " " + status);
            job.Status = status;
        }
        store.Save(job);
    }

    public void Finish(Job job, Phase outcome, string status)
    {
        job.EndedUtc = clock.UtcNow;
        if (outcome == Phase.Completed && job.Warnings.Count != 0) outcome = Phase.Warnings;
        Record(job, outcome, status, job.Checked && outcome == Phase.Completed ? 100 : -1);
        // Rendering is independent of admission. A report can always be exported again.
        try { job.ReportPath = reports.Write(job); }
        catch (Exception ex)
        {
            job.Warnings.Add("Rapporto non disponibile. " + ex.Message);
            if (job.Phase == Phase.Completed) job.Phase = Phase.Warnings;
        }
        store.Save(job);
    }
}
