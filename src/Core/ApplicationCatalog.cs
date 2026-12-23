using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

/// <summary>Online offers use the built-in product rules. User-created Chocolatey
/// associations are informational and never authorize an installer.</summary>
public sealed class ApplicationCatalog
{
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;
    private readonly IInventory inventory;
    private readonly IPackages packages;
    private readonly IFeed feed;
    private readonly IOnlineUpdates onlineUpdates;

    public ApplicationCatalog(IInventory inventory, IPackages packages, IFeed feed, IOnlineUpdates onlineUpdates)
    {
        this.inventory = inventory;
        this.packages = packages;
        this.feed = feed;
        this.onlineUpdates = onlineUpdates;
    }

    public Task<List<PackageInfo>> SearchAsync(string source, string id, CancellationToken token) =>
        packages.ListAsync(source, false, id, token);

    internal Task<FeedSnapshot> ExecuteAsync(FeedRequest request, Settings settings,
        IProgress<ProgressEvent> progress, CancellationToken token)
    {
        var apps = request.Action == FeedAction.Prune ? inventory.Read() : new List<AppInfo>();
        return feed.ExecuteAsync(request, settings, apps, e => progress?.Report(e), token);
    }

    public Task<List<AppRow>> DiscoverAsync(Settings settings, bool online,
        IProgress<ProgressEvent> progress, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        Input.Validate(settings);

        var rows = inventory.Read().Select(app => new AppRow
        {
            App = app,
            Association = settings.Associations.TryGetValue(AssociationKey(app), out string id) ? id : "",
            Good = FindPolicy(settings, app.PackageId)?.Good ?? "",
            Status = app.Note.Length == 0 ? "Solo inventario." : app.Note
        }).ToList();
        if (rows.Count == 0) return rows;
        if (online)
        {
            await DiscoverOnline(rows, settings, progress, token).ConfigureAwait(false);
            if (Input.Source(settings.OnlineSource))
                await AddMonitoring(rows, settings.OnlineSource, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return rows;
        }

        token.ThrowIfCancellationRequested();
        ILookup<string, PackageInfo> managed;
        try
        {
            var installed = await packages.ListAsync("", true, "", token).ConfigureAwait(false);
            managed = installed.ToLookup(p => p.Id, Id);
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in rows)
                row.Status = "Solo inventario. Chocolatey non disponibile. " + ex.Message;
            return rows;
        }

        token.ThrowIfCancellationRequested();
        try
        {
            progress?.Report(new ProgressEvent { Stage = "Applicazioni", Message = "Verifica dell’archivio approvato" });
            var snapshot = feed.Current(settings.CachePath);
            var variants = Products.Catalog(settings.Mappings);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                SelectLocal(row, settings, variants, snapshot, managed);
            }
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in rows)
            {
                row.Offer = null;
                row.Available = "";
                row.Status = "Solo inventario. Archivio non disponibile. " + ex.Message;
            }
        }

        token.ThrowIfCancellationRequested();
        progress?.Report(new ProgressEvent { Stage = "Applicazioni", Message = "Ricerca completata", Percent = 100 });
        return rows;
    }, token);

    private async Task DiscoverOnline(List<AppRow> rows, Settings settings,
        IProgress<ProgressEvent> progress, CancellationToken token)
    {
        var variants = Products.Catalog(settings.Mappings);
        var eligible = rows.Where(r => !r.App.PerUser && r.App.PackageId != "").ToList();
        int position = 0;
        foreach (var row in eligible)
        {
            token.ThrowIfCancellationRequested();
            var app = row.App;
            progress?.Report(new ProgressEvent { Stage = "Aggiornamenti online", Message = app.Name,
                Percent = 100 * position++ / eligible.Count });
            if (app.LocalOnly)
            {
                row.Status = "Serve il programma di installazione del produttore. Aggiornamento automatico non disponibile.";
                continue;
            }
            if (settings.Exclusions.Contains(app.ProductId, Id) || settings.Exclusions.Contains(app.PackageId, Id)
                || FindPolicy(settings, app.PackageId)?.Hold == true)
            {
                row.Status = "Aggiornamenti esclusi o sospesi dal profilo attivo.";
                continue;
            }
            PackageInfo target;
            try { target = await onlineUpdates.FindAsync(app, token).ConfigureAwait(false); }
            catch (NotSupportedException ex) { row.Status = ex.Message; continue; }
            catch (Exception ex) when (IsUnavailable(ex) || ex is TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                row.Status = "Impossibile cercare aggiornamenti. " + ex.Message;
                row.LookupFailed = true;
                continue;
            }

            var offer = new AppChange { Before = app, Target = target, Action = PackageAction.Online };
            row.Available = target.Version;
            try
            {
                CheckTarget(settings, offer, null, variants);
                row.Offer = offer;
                row.Status = app.Advanced ? "Aggiornamento del produttore. Serve l’approvazione esplicita." : "Aggiornamento del produttore disponibile.";
            }
            catch (InvalidOperationException ex) { row.Status = ex.Message; }
        }
        progress?.Report(new ProgressEvent { Stage = "Applicazioni", Message = "Ricerca online completata", Percent = 100 });
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException;

    private static void SelectLocal(AppRow row, Settings settings, List<AppInfo> variants,
        FeedSnapshot snapshot, ILookup<string, PackageInfo> managed)
    {
        var app = row.App;
        if (app.PerUser || string.IsNullOrEmpty(app.PackageId)) return;
        var entries = snapshot.Packages.Where(p => Id.Equals(p.Id, app.PackageId)).ToList();
        var latest = entries.Where(p => Products.SupportsVersion(app.ProductId, p.Version))
            .OrderByDescending(p => Versions.Parse(p.Version)).FirstOrDefault();
        if (latest == null)
        {
            row.Status = "Nessun pacchetto compatibile nell’archivio approvato.";
            return;
        }
        row.Available = latest.Version;
        var tracked = managed[app.PackageId].ToList();
        if (Products.HasOtherOwner(app, managed.SelectMany(g => g)))
        {
            row.Status = "Chocolatey potrebbe già gestire questa installazione con un altro ID. Controlla l’associazione nel profilo.";
            return;
        }
        if (tracked.Count > 1 || tracked.Any(p => !Versions.Same(p.Version, app.Version)))
        {
            row.Status = "Le versioni rilevate da Chocolatey e Windows non coincidono. Verifica l’installazione.";
            return;
        }
        var offer = new AppChange
        {
            Before = app,
            Target = latest,
            Action = tracked.Count == 0 ? PackageAction.Adopt : PackageAction.Update,
            AllowMissing = !entries.Any(p => Versions.Same(p.Version, app.Version))
        };
        try
        {
            CheckTarget(settings, offer, snapshot, variants);
        }
        catch (InvalidOperationException ex)
        {
            row.Status = ex.Message;
            return;
        }
        row.Offer = offer;
        row.Status = offer.Action == PackageAction.Adopt ? "Per affidare la gestione a Chocolatey serve l’approvazione." : "Aggiornamento disponibile.";
        if (app.LocalOnly) row.Status += " Richiede una sessione di manutenzione immediata separata.";
        else if (app.Advanced) row.Status += " Serve l’approvazione esplicita.";
        if (offer.AllowMissing) row.Status += " Pacchetto precedente non disponibile.";
    }

    private async Task AddMonitoring(List<AppRow> rows, string source, IProgress<ProgressEvent> progress,
        CancellationToken token)
    {
        var queries = rows.Where(r => !r.App.LocalOnly && r.App.PackageId == "" && r.Association != "")
            .GroupBy(r => r.Association, Id)
            .Where(g => Input.PackageId(g.Key)).ToList();
        int index = 0;
        foreach (var group in queries)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new ProgressEvent
            {
                Stage = "Ricerca online", Message = group.Key, Percent = 100 * index++ / queries.Count
            });
            try
            {
                var matches = await packages.ListAsync(source, false, group.Key, token).ConfigureAwait(false);
                var latest = matches.Where(p => Id.Equals(p.Id, group.Key) && Versions.Valid(p.Version))
                    .OrderByDescending(p => Versions.Parse(p.Version)).FirstOrDefault();
                foreach (var row in group)
                {
                    if (latest != null && row.Available == "") row.Available = latest.Version;
                    row.Status += $" Solo monitoraggio online ({group.Key}) · {latest?.Version ?? "nessuna versione stabile"}.";
                }
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                token.ThrowIfCancellationRequested();
                foreach (var row in group)
                    row.Status += $" Ricerca online non riuscita ({group.Key}). {ex.Message}";
            }
        }
    }

    public static void ValidateTarget(Settings settings, AppChange change, FeedSnapshot feed) =>
        CheckTarget(settings, change, feed, Products.Catalog(settings.Mappings));

    private static bool Digest(string hash) => hash != null && Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z");

    private static void CheckTarget(Settings settings, AppChange change, FeedSnapshot feed, List<AppInfo> variants)
    {
        var app = change?.Before;
        var target = change?.Target;
        Safety.Require(app != null && target != null && !app.PerUser && !string.IsNullOrWhiteSpace(app.Key)
            && change.Action is PackageAction.Update or PackageAction.Adopt or PackageAction.Online, "Selezione delle applicazioni non valida.");

        var allowed = variants.SingleOrDefault(v => Id.Equals(v.PackageId, target.Id));
        Safety.Require(allowed != null && Id.Equals(app.PackageId, target.Id)
            && Id.Equals(app.ProductId, allowed.ProductId) && Id.Equals(app.Architecture, allowed.Architecture)
            && Id.Equals(app.Channel, allowed.Channel) && Id.Equals(app.Locale, allowed.Locale)
            && app.Installer is "exe" or "msi" && Id.Equals(Products.VariantId(app), allowed.Key)
            && app.Advanced == allowed.Advanced && app.LocalOnly == allowed.LocalOnly,
            "La variante dell’applicazione è cambiata. Aggiorna l’inventario.");
        Safety.Require(!settings.Exclusions.Contains(app.ProductId, Id) && !settings.Exclusions.Contains(target.Id, Id),
            "Applicazione esclusa dal profilo attivo.");
        Safety.Require(Products.SupportsVersion(app.ProductId, app.Version)
            && Products.SupportsVersion(app.ProductId, target.Version), "Versione dell’applicazione non supportata.");
        var policy = FindPolicy(settings, app.PackageId);
        Safety.Require(policy == null || !policy.Hold, "Aggiornamenti sospesi per questa applicazione.");
        Safety.Require(policy == null || !policy.Bad.Any(v => Versions.Same(v, target.Version)),
            "Questa versione è sospesa.");
        Safety.Require(Versions.Compare(target.Version, app.Version) > 0, "Non ci sono versioni più recenti approvate.");

        if (change.Action == PackageAction.Online)
        {
            Safety.Require(!app.LocalOnly && !change.AllowMissing && Digest(target.Hash) &&
                Versions.Valid(target.CatalogVersion) && target.FileName == "installer." + app.Installer &&
                Uri.TryCreate(target.Source, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
                url.IsDefaultPort && url.UserInfo == "" && url.Fragment == "", "Il programma di installazione selezionato online non è valido.");
            return;
        }

        Safety.Require(feed?.Packages != null && Digest(feed.Hash) && !string.IsNullOrWhiteSpace(feed.Path)
            && Id.Equals(feed.Path, target.Source) && Digest(target.Hash)
            && Id.Equals(target.FileName, $"{target.Id}.{target.Version}.nupkg"), "Selezione dell’archivio non valida.");
        var entries = feed.Packages.Where(p => Id.Equals(p.Id, target.Id)).ToList();
        var match = entries.SingleOrDefault(p => Versions.Same(p.Version, target.Version));
        Safety.Require(match != null && match.Version == target.Version && Id.Equals(match.Source, feed.Path)
            && Id.Equals(match.FileName, target.FileName) && Id.Equals(match.Hash, target.Hash),
            "Il pacchetto approvato è cambiato. Aggiorna l’archivio.");
        bool missing = !entries.Any(p => Versions.Same(p.Version, app.Version));
        Safety.Require(missing == change.AllowMissing, "È cambiata la disponibilità del pacchetto precedente.");
    }

    public void SetPolicy(Settings settings, AppInfo app, RuleAction action)
    {
        var current = Resolve(app);
        Safety.Require(!current.PerUser && Input.PackageId(current.PackageId) && Id.Equals(current.PackageId, app.PackageId)
            && Products.SupportsVersion(current.ProductId, current.Version), "Seleziona un’applicazione supportata installata per tutti gli utenti.");
        var id = current.PackageId.ToLowerInvariant();
        var rule = FindPolicy(settings, id) ?? new Policy();
        var version = current.Version;
        switch (action)
        {
            case RuleAction.Suspend:
                if (Versions.Same(rule.Good, version)) rule.Good = "";
                if (!rule.Bad.Any(v => Versions.Same(v, version))) rule.Bad.Add(version);
                rule.Hold = true;
                break;
            case RuleAction.Resume:
                rule.Hold = false;
                break;
            case RuleAction.Confirm:
                rule.Good = version;
                rule.Bad.RemoveAll(v => Versions.Same(v, version));
                rule.Hold = false;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        var previous = settings.Policies.Keys.SingleOrDefault(key => Id.Equals(key, id));
        if (previous != null) settings.Policies.Remove(previous);
        settings.Policies[id] = rule;
    }

    private static Policy FindPolicy(Settings settings, string packageId) =>
        settings.Policies.SingleOrDefault(pair => Id.Equals(pair.Key, packageId)).Value;

    public void Associate(Settings settings, AppInfo app, string id)
    {
        var current = Resolve(app);
        Safety.Require(current.PackageId == "" && !current.LocalOnly, "Puoi monitorare manualmente solo le applicazioni non gestite.");
        string key = AssociationKey(current);
        if (id == "") settings.Associations.Remove(key);
        else
        {
            if (!Input.PackageId(id)) throw new ArgumentException("ID del pacchetto da monitorare non valido.");
            settings.Associations[key] = id;
        }
    }

    private AppInfo Resolve(AppInfo app)
    {
        Safety.Require(app != null && !string.IsNullOrWhiteSpace(app.Key), "Seleziona un’installazione presente nel registro di Windows.");
        var current = inventory.Read().SingleOrDefault(a => Id.Equals(a.Key, app.Key));
        Safety.Require(current != null && Id.Equals(current.Publisher, app.Publisher) && current.PerUser == app.PerUser
            && Id.Equals(current.Name, app.Name) && current.Version == app.Version,
            "L’installazione è cambiata. Aggiorna l’inventario.");
        return current;
    }

    // Keep separate registry entries distinct, including parallel release families.
    // Store only an opaque key in portable profiles, never a user's registry path.
    private static string AssociationKey(AppInfo app)
    {
        var key = app.Key.ToUpperInvariant();
        var publisher = app.Publisher.ToUpperInvariant();
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(key + "\0" + publisher)));
    }
}
