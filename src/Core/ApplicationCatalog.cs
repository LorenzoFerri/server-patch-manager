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

/// <summary>Only a verified local package can produce an offer. Upstream search and
/// operator-created associations are informational and never enter a plan.</summary>
public sealed class ApplicationCatalog
{
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;
    private readonly IInventory inventory;
    private readonly IPackages packages;
    private readonly IFeed feed;

    public ApplicationCatalog(IInventory inventory, IPackages packages, IFeed feed)
    {
        this.inventory = inventory;
        this.packages = packages;
        this.feed = feed;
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
        if (online && !Input.Source(settings.OnlineSource))
            throw new InvalidOperationException("Configure the approved HTTPS Chocolatey source for online discovery.");

        var rows = inventory.Read().Select(app => new AppRow
        {
            App = app,
            Association = settings.Associations.TryGetValue(AssociationKey(app), out string id) ? id : "",
            Good = FindPolicy(settings, app.PackageId)?.Good ?? "",
            Status = app.Note.Length == 0 ? "Inventory only." : app.Note
        }).ToList();
        if (rows.Count == 0) return rows;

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
                row.Status = "Inventory only. Chocolatey unavailable: " + ex.Message;
            return rows;
        }

        token.ThrowIfCancellationRequested();
        try
        {
            progress?.Report(new ProgressEvent { Stage = "Applications", Message = "Verifying the approved archive" });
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
                row.Status = "Inventory only. Archive unavailable: " + ex.Message;
            }
        }

        if (online) await AddMonitoring(rows, settings.OnlineSource, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        progress?.Report(new ProgressEvent { Stage = "Applications", Message = "Discovery complete", Percent = 100 });
        return rows;
    }, token);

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
            row.Status = "No compatible package in the approved archive.";
            return;
        }
        row.Available = latest.Version;
        var tracked = managed[app.PackageId].ToList();
        if (Products.HasOtherOwner(app, managed.SelectMany(g => g)))
        {
            row.Status = "Another Chocolatey ID may manage this installation. Review the profile mapping.";
            return;
        }
        if (tracked.Count > 1 || tracked.Any(p => !Versions.Same(p.Version, app.Version)))
        {
            row.Status = "Chocolatey and Windows disagree. Review this installation.";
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
        row.Status = offer.Action == PackageAction.Adopt ? "Adoption requires approval." : "Update available.";
        if (app.LocalOnly) row.Status += " Dedicated immediate maintenance only.";
        else if (app.Advanced) row.Status += " Explicit approval required.";
        if (offer.AllowMissing) row.Status += " Previous package unavailable.";
    }

    private async Task AddMonitoring(List<AppRow> rows, string source, IProgress<ProgressEvent> progress,
        CancellationToken token)
    {
        var queries = rows.Where(r => !r.App.LocalOnly)
            .GroupBy(r => r.Association == "" ? r.App.UpstreamId : r.Association, Id)
            .Where(g => Input.PackageId(g.Key)).ToList();
        int index = 0;
        foreach (var group in queries)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new ProgressEvent
            {
                Stage = "Online discovery", Message = group.Key, Percent = 100 * index++ / queries.Count
            });
            try
            {
                var matches = await packages.ListAsync(source, false, group.Key, token).ConfigureAwait(false);
                var latest = matches.Where(p => Id.Equals(p.Id, group.Key) && Versions.Valid(p.Version))
                    .OrderByDescending(p => Versions.Parse(p.Version)).FirstOrDefault();
                foreach (var row in group)
                {
                    if (latest != null && row.Available == "") row.Available = latest.Version;
                    row.Status += $" Online only ({group.Key}): {latest?.Version ?? "no stable version"}.";
                }
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                token.ThrowIfCancellationRequested();
                foreach (var row in group)
                    row.Status += $" Online lookup failed ({group.Key}): {ex.Message}";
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
            && change.Action is PackageAction.Update or PackageAction.Adopt, "Invalid application selection.");

        var allowed = variants.SingleOrDefault(v => Id.Equals(v.PackageId, target.Id));
        Safety.Require(allowed != null && Id.Equals(app.PackageId, target.Id)
            && Id.Equals(app.ProductId, allowed.ProductId) && Id.Equals(app.Architecture, allowed.Architecture)
            && Id.Equals(app.Channel, allowed.Channel) && Id.Equals(app.Locale, allowed.Locale)
            && app.Installer is "exe" or "msi" && Id.Equals(Products.VariantId(app), allowed.Key)
            && app.Advanced == allowed.Advanced && app.LocalOnly == allowed.LocalOnly,
            "Application variant changed. Refresh the inventory.");
        Safety.Require(!settings.Exclusions.Contains(app.ProductId, Id) && !settings.Exclusions.Contains(target.Id, Id),
            "Excluded by the active profile.");
        Safety.Require(Products.SupportsVersion(app.ProductId, app.Version)
            && Products.SupportsVersion(app.ProductId, target.Version), "Unsupported application version.");
        var policy = FindPolicy(settings, app.PackageId);
        Safety.Require(policy == null || !policy.Hold, "Updates suspended for this application.");
        Safety.Require(policy == null || !policy.Bad.Any(v => Versions.Same(v, target.Version)),
            "This version was suspended.");
        Safety.Require(Versions.Compare(target.Version, app.Version) > 0, "No newer approved version.");

        Safety.Require(feed?.Packages != null && Digest(feed.Hash) && !string.IsNullOrWhiteSpace(feed.Path)
            && Id.Equals(feed.Path, target.Source) && Digest(target.Hash)
            && Id.Equals(target.FileName, $"{target.Id}.{target.Version}.nupkg"), "Invalid archive selection.");
        var entries = feed.Packages.Where(p => Id.Equals(p.Id, target.Id)).ToList();
        var match = entries.SingleOrDefault(p => Versions.Same(p.Version, target.Version));
        Safety.Require(match != null && match.Version == target.Version && Id.Equals(match.Source, feed.Path)
            && Id.Equals(match.FileName, target.FileName) && Id.Equals(match.Hash, target.Hash),
            "The approved package changed. Refresh the archive.");
        bool missing = !entries.Any(p => Versions.Same(p.Version, app.Version));
        Safety.Require(missing == change.AllowMissing, "Availability of the previous package changed.");
    }

    public void SetPolicy(Settings settings, AppInfo app, RuleAction action)
    {
        var current = Resolve(app);
        Safety.Require(!current.PerUser && Input.PackageId(current.PackageId) && Id.Equals(current.PackageId, app.PackageId)
            && Products.SupportsVersion(current.ProductId, current.Version), "Select a supported machine installation.");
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
        Safety.Require(current.PackageId == "" && !current.LocalOnly, "Only unmanaged applications can be tracked manually.");
        string key = AssociationKey(current);
        if (id == "") settings.Associations.Remove(key);
        else
        {
            if (!Input.PackageId(id)) throw new ArgumentException("Invalid monitoring package ID.");
            settings.Associations[key] = id;
        }
    }

    private AppInfo Resolve(AppInfo app)
    {
        Safety.Require(app != null && !string.IsNullOrWhiteSpace(app.Key), "Select a registry installation.");
        var current = inventory.Read().SingleOrDefault(a => Id.Equals(a.Key, app.Key));
        Safety.Require(current != null && Id.Equals(current.Publisher, app.Publisher) && current.PerUser == app.PerUser
            && Id.Equals(current.Name, app.Name) && current.Version == app.Version,
            "Installation changed. Refresh the inventory.");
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
