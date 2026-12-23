using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static ServerPatch.Core.Safety;

namespace ServerPatch.Core;

public sealed class Maintenance
{
    private readonly IStore store;
    private readonly IClock clock;
    private readonly IHost host;
    private readonly IReadiness readiness;
    private readonly IScheduler scheduler;
    private readonly IPackages packages;
    private readonly IUpdates updates;
    private readonly IFeed feed;
    private readonly IOnlineUpdates onlineUpdates;
    private readonly IInventory inventory;
    private readonly JobJournal journal;
    private PlanReview review;

    public Task Completion { get; private set; } = Task.CompletedTask;

    public Maintenance(IStore store, IClock clock, IHost host, IReadiness readiness,
        IScheduler scheduler, IPackages packages, IUpdates updates, IFeed feed,
        IInventory inventory, JobJournal journal, IOnlineUpdates onlineUpdates)
    {
        this.store = store;
        this.clock = clock;
        this.host = host;
        this.readiness = readiness;
        this.scheduler = scheduler;
        this.packages = packages;
        this.updates = updates;
        this.feed = feed;
        this.onlineUpdates = onlineUpdates;
        this.inventory = inventory;
        this.journal = journal;
    }

    public async Task<Job> PreviewAsync(Job draft, BackupReport backup = null, bool inspectOnly = false)
    {
        Interlocked.Exchange(ref review, null);
        var settings = store.ReadSettings();
        var job = JobJournal.Create(host.Inspect());
        job.Apps = draft.Apps;
        job.Updates = draft.Updates;
        job.Backup = backup;
        job.BackupConfirmed = draft.BackupConfirmed;
        job.Deferred = draft.Deferred;
        job.StartUtc = draft.Deferred ? draft.StartUtc : clock.UtcNow;
        job.EndUtc = draft.Deferred ? draft.EndUtc : job.StartUtc + settings.WindowMinutes * Timing.Minute;
        job.RestartUtc = draft.RestartUtc;
        job.EarlyRestart = draft.EarlyRestart;
        job.GraceMinutes = settings.GraceMinutes;
        job.ReserveGb = settings.ReserveGb;
        job.SqlApproved = draft.SqlApproved;
        job.LicenseApproved = draft.LicenseApproved;
        job.AdvancedApproved = draft.AdvancedApproved;
        job.AllowAdoption = draft.AllowAdoption;
        job.AllowMissing = draft.AllowMissing;
        job.AllowDisconnected = draft.AllowDisconnected;
        job.AllowHyperV = draft.AllowHyperV;
        job.AllowRunningGuests = draft.AllowRunningGuests;
        job.AllowHyperVRestart = draft.AllowHyperVRestart;
        job.AllowDomainRestart = draft.AllowDomainRestart;
        job.AllowSingleDomain = draft.AllowSingleDomain;
        job.CoordinateDomain = draft.CoordinateDomain;
        if (inspectOnly)
        {
            job.Status = "Solo anteprima. Nessuna modifica autorizzata.";
            void Inspect(Action check)
            {
                try { check(); }
                catch (InvalidOperationException ex) { job.Warnings.Add(ex.Message); }
            }
            Inspect(() => CheckPlan(job, clock.UtcNow));
            Inspect(() => CheckHost(job, job.Baseline));
            if (job.Apps.Count > 0)
            {
                var archive = ReadArchive(job, settings, true);
                foreach (var app in job.Apps)
                    Inspect(() => ApplicationCatalog.ValidateTarget(settings, app, archive));
            }
            return job;
        }
        CheckPlan(job, clock.UtcNow);
        CheckHost(job, job.Baseline);
        await ValidateTargets(job, settings, true).ConfigureAwait(false);
        Interlocked.Exchange(ref review, new PlanReview(job, settings));
        return job;
    }

    private FeedSnapshot ReadArchive(Job job, Settings settings, bool preview)
    {
        if (job.Apps.All(a => a.Action == PackageAction.Online)) return null;
        var current = feed.Current(settings.CachePath);
        if (preview)
        {
            job.FeedPath = current.Path;
            job.FeedHash = current.Hash;
        }
        Require(current.Path == job.FeedPath && current.Hash == job.FeedHash, "L’archivio dei pacchetti approvato è cambiato.");
        return current;
    }

    private async Task ValidateTargets(Job job, Settings settings, bool preview)
    {
        if (job.Apps.Count > 0)
        {
            var current = ReadArchive(job, settings, preview);
            foreach (var change in job.Apps)
            {
                ApplicationCatalog.ValidateTarget(settings, change, current);
                if (change.Action == PackageAction.Online)
                    await onlineUpdates.ValidateAsync(change, CancellationToken.None).ConfigureAwait(false);
                else
                    await packages.ValidateAsync(change, job.FeedPath, CancellationToken.None).ConfigureAwait(false);
            }
        }
        if (job.Updates.Count != 0) updates.Validate(job.Updates);
    }

    public Job Submit(Job preview)
    {
        using var admission = store.Acquire();
        journal.EnsureIdle();
        var approved = Interlocked.Exchange(ref review, null) ??
            throw new InvalidOperationException("Controlla l’anteprima del piano prima di confermarlo.");
        var job = approved.Restore(preview, store.ReadSettings());
        var current = host.Inspect();
        Require(current.OperatorSid == job.OperatorSid, "L’utente che approva il piano è cambiato.");
        CheckHost(job, current);
        CheckPlan(job, clock.UtcNow);
        Timing.CheckMargin(job, clock.UtcNow);
        if (job.Deferred)
        {
            using var lease = store.Lease(job.Id);
            scheduler.Register(job);
            try { journal.Record(job, Phase.Scheduled, "In attesa della finestra di manutenzione approvata."); }
            catch
            {
                scheduler.Remove(job, false);
                throw;
            }
        }
        else
        {
            journal.Record(job, Phase.Running, "Avvio della manutenzione.");
            Completion = Task.Run(async () =>
            {
                using var lease = store.Lease(job.Id);
                var saved = store.Load(job.Id);
                if (saved.Phase == Phase.Running) await Run(saved).ConfigureAwait(false);
            });
        }
        return job;
    }

    public async Task<Job> WorkerAsync(string mode, string id)
    {
        using var lease = store.Lease(id);
        var job = store.Load(id);
        scheduler.ValidateWorker(job, mode);
        switch (mode)
        {
            case "run" when job.Phase == Phase.Scheduled:
                if (clock.UtcNow < job.StartUtc) throw new InvalidOperationException("L’orario di inizio non è ancora arrivato.");
                if (clock.UtcNow >= job.StartUtc + job.GraceMinutes * Timing.Minute)
                    Finish(job, Phase.Failed, "È scaduto il margine di tolleranza per l’avvio. Nessuna installazione eseguita.");
                else await Run(job).ConfigureAwait(false);
                break;
            case "restart" when job.Phase == Phase.WaitingRestart:
                RequestRestart(job);
                break;
            case "boot" when job.Phase == Phase.RestartRequested:
                try { Verify(job, true); }
                catch (Exception ex) { RequireReview(job, ex); }
                break;
            default:
                throw new InvalidOperationException("Questa sessione non prevede l’esecuzione di questa attività.");
        }
        return job;
    }

    private void Guard(Job job)
    {
        CheckHost(job, host.Inspect());
        Timing.CheckMargin(job, clock.UtcNow);
    }

    private async Task Run(Job job)
    {
        bool changing = false;
        try
        {
            job.StartedUtc = clock.UtcNow;
            journal.Record(job, Phase.Running, "Nuova verifica del server e di tutte le versioni selezionate.");
            var current = host.Inspect();
            CheckHost(job, current);
            Require(!MissingCritical(job, current).Any(), "Prima dell’esecuzione un servizio critico o una condivisione non risulta più disponibile.");
            job.Baseline.RunningServices = current.RunningServices;
            job.Baseline.Shares = current.Shares;
            await ValidateTargets(job, store.ReadSettings(), false).ConfigureAwait(false);
            void Progress(ProgressEvent step) =>
                journal.Record(job, Phase.Running, step.Stage + " · " + step.Message, Math.Min(step.Percent, 99));
            void Capture(ItemResult result)
            {
                job.Results.Add(result);
                job.RestartNeeded |= result.Restart || result.BatchRestart;
                journal.Record(job, Phase.Running, result.Name + " · " + result.Message);
            }

            foreach (var change in job.Apps)
            {
                Guard(job);
                ItemResult result;
                if (change.Action == PackageAction.Online)
                {
                    result = await onlineUpdates.ApplyAsync(change, Progress, () =>
                    {
                        Guard(job);
                        changing = true;
                    }).ConfigureAwait(false);
                }
                else
                {
                    changing = true;
                    result = await packages.ApplyAsync(change, job.FeedPath, Progress).ConfigureAwait(false);
                }
                Capture(result);
                Require(result.Success && !result.RequiredReview, "Manutenzione delle applicazioni interrotta. Controlla l’esito dell’installazione.");
                if (job.RestartNeeded || host.Inspect().PendingRestart)
                {
                    job.RestartNeeded = true;
                    break;
                }
            }
            if (!job.RestartNeeded && job.Updates.Count > 0)
            {
                Guard(job);
                await updates.InstallAsync(job.Updates, Progress, Capture, () =>
                {
                    Guard(job);
                    changing = true;
                }).ConfigureAwait(false);
            }
            Require(job.Results.All(r => r.Success && !r.RequiredReview), "Un programma di installazione ha segnalato un risultato incompleto.");
            job.RestartNeeded |= host.Inspect().PendingRestart;
            if (job.Results.Count != job.Apps.Count + job.Updates.Count)
            {
                Require(job.RestartNeeded && job.Results.Count > 0, "Mancano gli esiti di alcune installazioni.");
                job.Warnings.Add("La richiesta di riavvio ha interrotto le operazioni. Esamina gli elementi rimasti in un nuovo piano.");
            }
            if (!job.RestartNeeded) Verify(job, false);
            else if (job.RestartUtc == 0)
            {
                job.Warnings.Add("Riavvia manualmente il server e verifica le modifiche.");
                Finish(job, Phase.Warnings, "È necessario un riavvio. Il riavvio automatico non è stato autorizzato.");
            }
            else
            {
                job.RestartUtc = Timing.RestartSlot(job, clock.UtcNow);
                journal.Record(job, Phase.WaitingRestart, "In attesa del riavvio approvato. I controlli sul server verranno ripetuti.");
                scheduler.ScheduleRestart(job);
            }
        }
        catch (Exception ex)
        {
            if (changing || ex is TimeoutException || job.Results.Any(r => r.RequiredReview)) RequireReview(job, ex);
            else Finish(job, Phase.Failed, ex.Message);
        }
    }

    private void RequestRestart(Job job)
    {
        void CheckSlot() => Require(clock.UtcNow >= job.RestartUtc && clock.UtcNow < job.RestartUtc + Timing.Minute &&
            clock.UtcNow < job.EndUtc, "Il riavvio è consentito solo nel minuto approvato.");
        try
        {
            CheckSlot();
            CheckHost(job, host.Inspect(), true);
            if (job.CoordinateDomain)
            {
                host.AcquireDomainLock(job);
                job.DomainLockHeld = true;
                journal.Record(job, Phase.RestartRequested, "Acquisito il blocco per coordinare i riavvii nel dominio.");
                CheckHost(job, host.Inspect(), true);
            }
            CheckSlot();
            journal.Record(job, Phase.RestartRequested, "Riavvio richiesto. In attesa della verifica dopo l’avvio.");
            scheduler.Restart();
        }
        catch (Exception ex)
        {
            // No repeated shutdown request, even if its outcome was lost. The lock
            // protects other controllers until the operator has verified this one.
            RequireReview(job, ex);
        }
    }

    private void Verify(Job job, bool afterBoot)
    {
        journal.Record(job, Phase.Verifying, "Verifica delle versioni installate e dello stato del server.");
        if (afterBoot) readiness.WaitForServices(job);
        var current = host.Inspect();
        Require(current.Host.Equals(job.Host, StringComparison.OrdinalIgnoreCase) && current.Admin &&
            current.Role == job.Baseline.Role && current.Server && !current.Cluster &&
            current.Build == job.Baseline.Build && current.HyperV == job.Baseline.HyperV &&
            current.Issues.Count == 0 && !current.Busy && !current.PendingRestart,
            "Impossibile confermare il corretto funzionamento del server. " + string.Join(" ", current.Issues));
        Require(current.BootId.Length > 0 && (current.BootId != job.Baseline.BootId) == afterBoot,
            "L’ultimo avvio rilevato non corrisponde al riavvio previsto.");
        if (afterBoot && current.Role >= 4) CheckDomain(job, current);
        var missing = MissingCritical(job, current).ToList();
        Require(missing.Count == 0, "Servizi critici o condivisioni mancanti. " + string.Join(", ", missing));
        foreach (var name in job.Baseline.RunningServices.Except(current.RunningServices, StringComparer.OrdinalIgnoreCase))
            job.Warnings.Add("Si è arrestato un servizio che era in esecuzione · " + name);

        bool Applied(string id) => job.Results.Any(r => r.Id == id && r.Success);
        var apps = job.Apps.Where(a => Applied(a.Target.Id)).ToList();
        if (apps.Count > 0)
        {
            var installed = inventory.Read();
            foreach (var app in apps)
                Require(installed.Count(i => !i.PerUser && i.PackageId == app.Target.Id &&
                    i.ProductId == app.Before.ProductId && Versions.Same(i.Version, app.Target.Version)) == 1,
                    "Versione installata non confermata per " + app.Target.Id);
        }
        var patches = job.Updates.Where(p => Applied(p.Id)).ToList();
        if (patches.Count > 0)
        {
            var verified = updates.Verify(patches);
            foreach (var patch in patches)
            {
                var match = verified.SingleOrDefault(r => r.Id == patch.Id);
                Require(match != null && match.Success && !match.RequiredReview,
                    "Verifica di Windows Update non riuscita per " + patch.Title + ". " + match?.Message);
                job.Results.Single(r => r.Id == patch.Id).Message = match.Message;
            }
        }
        ReleaseDomain(job);
        job.RestartNeeded = false;
        job.Checked = job.Apps.All(a => Applied(a.Target.Id)) && job.Updates.All(p => Applied(p.Id));
        if (!job.Checked) job.Warnings.Add("Impossibile confermare tutti gli aggiornamenti selezionati.");
        Finish(job, Phase.Completed, job.Checked ? "Installazione e verifiche del server completate." : "Verifica completata solo per una parte degli aggiornamenti.");
    }

    private void ReleaseDomain(Job job)
    {
        if (!job.DomainLockHeld) return;
        host.ReleaseDomainLock(job);
        job.DomainLockHeld = false;
    }

    private void RequireReview(Job job, Exception error)
    {
        job.Warnings.Add(error.Message);
        journal.Record(job, Phase.ReviewRequired, "È necessaria una verifica manuale. " + error.Message);
    }

    private void Finish(Job job, Phase phase, string message)
    {
        if (job.Deferred)
        {
            try { scheduler.Remove(job, phase != Phase.Cancelled); }
            catch (Exception ex) { job.Warnings.Add("Rimozione delle attività pianificate incompleta. " + ex.Message); }
        }
        journal.Finish(job, phase, message);
    }

    public void Cancel(string id)
    {
        using var lease = store.Lease(id);
        var job = store.Load(id);
        Require(job.Phase is Phase.Scheduled or Phase.WaitingRestart, "Puoi annullare solo le operazioni in attesa.");
        if (job.RestartNeeded) job.Warnings.Add("Le modifiche installate restano attive. Riavvia manualmente il server.");
        Finish(job, Phase.Cancelled, "Operazioni pianificate rimanenti annullate.");
    }

    // Recovery never starts an installation or requests a restart.
    public void Recover(string id)
    {
        using var lease = store.Lease(id);
        var job = store.Load(id);
        Require(Active(job.Phase) && !scheduler.IsRunning(job), "La sessione ha attività in corso o è già chiusa.");
        Require(job.Phase != Phase.Scheduled || clock.UtcNow >= job.StartUtc + job.GraceMinutes * Timing.Minute,
            "Annulla la sessione pianificata.");
        Require(job.Phase != Phase.WaitingRestart || clock.UtcNow >= job.RestartUtc + Timing.Minute,
            "Annulla il riavvio in attesa.");
        var current = host.Inspect();
        Require(current.Admin && current.Host == job.Host && !current.Busy && current.Issues.Count == 0,
            "Verifica che tutti i programmi di installazione siano chiusi e che il controllo del server sia completo.");
        if (job.Phase is Phase.RestartRequested or Phase.Verifying or Phase.ReviewRequired &&
            (job.DomainLockHeld || job.Results.Any(r => r.Success)))
        {
            try
            {
                bool booted = current.BootId != job.Baseline.BootId;
                if (job.DomainLockHeld && !booted) CheckDomain(job, current);
                Verify(job, booted);
            }
            catch (Exception ex) { RequireReview(job, ex); throw; }
            return;
        }
        Require(!job.DomainLockHeld, "Verifica manualmente il blocco dei riavvii nel dominio.");
        Finish(job, Phase.Failed, "L’operatore ha chiuso una sessione interrotta. Nessuna operazione è stata ripetuta.");
    }
}
