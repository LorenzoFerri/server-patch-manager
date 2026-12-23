using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

/// <summary>Match the local inventory to publisher updates under the active profile.</summary>
public sealed class ApplicationCatalog
{
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;
    private const string JavaNotice = "Solo confronto con WinGet. Prima di aggiornare JRE 8 verifica la licenza Oracle, le applicazioni dipendenti e la rimozione della versione precedente.";
    private static readonly Dictionary<string, AppInfo> Variants = Products.Catalog().ToDictionary(v => v.PackageId, Id);
    private readonly IInventory inventory;
    private readonly IPackageSource source;
    private readonly bool archived;

    public ApplicationCatalog(IInventory inventory, IPackageSource source)
    {
        this.inventory = inventory;
        this.source = source;
        archived = source is IApplicationArchive;
    }

    public List<AppInfo> Installable()
    {
        var installed = inventory.Read();
        var versions = (source as IApplicationArchive)?.VersionsByVariant();
        return Products.Catalog().Where(variant => !variant.LocalOnly && variant.ProductId != "jre8" &&
            (archived ? versions.ContainsKey(variant.PackageId) : source.Supports(variant)) &&
            !installed.Any(item => Products.Conflicts(variant, item))).ToList();
    }

    public static void RequireAbsent(AppInfo variant, IEnumerable<AppInfo> inventory) =>
        Safety.Require(!inventory.Any(item => Products.Conflicts(variant, item)),
            "Il prodotto è già presente o esiste un’installazione in conflitto. Aggiorna l’inventario.");

    public Task<AppChange> FindInstallAsync(Settings settings, string variantId, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            Input.Validate(settings);
            // Return a fresh instance. The canonical variant used by validation stays private.
            var app = Products.Catalog().SingleOrDefault(v => v.PackageId == variantId);
            Safety.Require(app != null, "Seleziona una variante installabile dal catalogo.");
            Safety.Require(!app.LocalOnly && app.ProductId != "jre8", ManualProcedure(app));
            Safety.Require(!Excluded(settings, app) && FindPolicy(settings, app.PackageId)?.Hold != true,
                "Il profilo attivo esclude o sospende questa applicazione.");
            RequireAbsent(app, inventory.Read());
            token.ThrowIfCancellationRequested();
            var target = await source.FindAsync(app, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Safety.Require(target != null && target.Id == variantId && target.FromArchive == archived,
                "La risposta del catalogo non corrisponde alla selezione.");
            var offer = new AppChange { IsInstall = true, Before = app, Target = target };
            ValidateTarget(settings, offer);
            return offer;
        }, token);

    public Task<List<AppRow>> DiscoverAsync(Settings settings,
        IProgress<ProgressEvent> progress, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        Input.Validate(settings);
        var rows = inventory.Read().Select(app => new AppRow
        {
            App = app,
            Good = FindPolicy(settings, app.PackageId)?.Good ?? "",
            Status = app.Note.Length == 0 ? "Solo inventario." : app.Note
        }).ToList();

        var eligible = rows.Where(row => !row.App.PerUser && !string.IsNullOrEmpty(row.App.PackageId)).ToList();
        int position = 0;
        string rateLimit = null;
        foreach (var row in eligible)
        {
            token.ThrowIfCancellationRequested();
            var app = row.App;
            progress?.Report(new ProgressEvent
            {
                Stage = archived ? "Ricerca in archivio" : "Aggiornamenti online",
                Message = app.Name, Percent = 100 * position++ / eligible.Count
            });
            if (app.LocalOnly)
            {
                row.Status = ManualProcedure(app);
                continue;
            }
            if (Excluded(settings, app) || FindPolicy(settings, app.PackageId)?.Hold == true)
            {
                row.Status = "Aggiornamenti esclusi o sospesi dal profilo attivo.";
                continue;
            }

            // Keep local and policy results, but stop asking a throttled catalog during this scan.
            if (rateLimit != null && source.Supports(app))
            {
                row.Status = "Ricerca sospesa. " + rateLimit;
                row.LookupFailed = true;
                continue;
            }
            PackageInfo target;
            try
            {
                target = await source.FindAsync(app, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("Risposta del catalogo incompleta.");
                if (target.FromArchive != archived)
                    throw new InvalidDataException("L’origine del pacchetto è diversa da quella richiesta.");
                if (app.ProductId == "jre8")
                {
                    if (target.Id != app.PackageId || !Products.SupportsVersion(app.ProductId, target.Version) ||
                        !Products.SupportsVersion(app.ProductId, app.Version))
                        throw new InvalidDataException("La versione del catalogo non corrisponde a Oracle JRE 8.");
                    row.Available = target.Version;
                    row.Status = Versions.Compare(target.Version, app.Version) > 0
                        ? "Versione più recente su WinGet. " + JavaNotice
                        : "Solo confronto. Nessuna versione più recente di JRE 8 su WinGet.";
                    continue;
                }
            }
            catch (NotSupportedException ex)
            {
                row.Status = ex.Message;
                continue;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or Win32Exception or InvalidOperationException or TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                if (ex is CatalogRateLimitException) rateLimit = ex.Message;
                row.Status = "Impossibile cercare aggiornamenti. " + ex.Message;
                row.LookupFailed = true;
                continue;
            }

            var offer = new AppChange { Before = app, Target = target };
            row.Available = target.Version;
            try
            {
                ValidateTarget(settings, offer);
                row.Offer = offer;
                row.Status = archived ? "Aggiornamento disponibile in archivio." : "Aggiornamento del produttore disponibile.";
                if (app.Advanced) row.Status += " Serve l’approvazione esplicita.";
            }
            catch (InvalidOperationException ex) { row.Status = ex.Message; }
        }
        token.ThrowIfCancellationRequested();
        progress?.Report(new ProgressEvent { Stage = "Applicazioni",
            Message = archived ? "Ricerca in archivio completata" : "Ricerca online completata", Percent = 100 });
        return rows;
    }, token);

    private static string ManualProcedure(AppInfo app) => app.ProductId switch
    {
        "jre8" => JavaNotice,
        "pdfcreator" => "Solo inventario. PDFCreator Free su WinGet è diverso dall’edizione server. Usa il pacchetto MSI di pdfforge per la tua licenza e verifica le code di stampa.",
        "vmwaretools" => "Solo inventario. Aggiorna VMware Tools dalla console dell’host VMware. La rete della macchina virtuale potrebbe interrompersi.",
        _ => "Aggiornamento automatico non disponibile. Usa il programma di installazione del produttore."
    };

    private static bool Excluded(Settings settings, AppInfo app) =>
        settings.Exclusions.Contains(app.ProductId, Id) || settings.Exclusions.Contains(app.PackageId, Id);

    public static void ValidateTarget(Settings settings, AppChange change)
    {
        var app = change?.Before;
        var target = change?.Target;
        Safety.Require(app != null && target != null && !app.PerUser && !app.LocalOnly &&
            !string.IsNullOrWhiteSpace(app.Key) && Input.PackageId(target.Id),
            "Selezione delle applicazioni non valida.");
        Safety.Require(!Id.Equals(app.ProductId, "jre8"), JavaNotice);

        Safety.Require(Variants.TryGetValue(target.Id, out var allowed) && !allowed.LocalOnly && Id.Equals(app.PackageId, target.Id)
            && Id.Equals(app.ProductId, allowed.ProductId) && Id.Equals(app.Architecture, allowed.Architecture)
            && Id.Equals(app.Channel, allowed.Channel) && Id.Equals(app.Locale, allowed.Locale)
            && app.Installer == allowed.Installer && app.Advanced == allowed.Advanced,
            "La variante dell’applicazione è cambiata. Aggiorna l’inventario.");
        Safety.Require(!Excluded(settings, app), "Applicazione esclusa dal profilo attivo.");
        if (change.IsInstall)
            Safety.Require(app.Version == "" && app.Key == allowed.Key && app.PackageId == allowed.PackageId &&
                target.Id == allowed.PackageId && app.ProductId == allowed.ProductId && app.Name == allowed.Name &&
                app.Publisher == allowed.Publisher && app.Architecture == allowed.Architecture &&
                app.Channel == allowed.Channel && app.Locale == allowed.Locale && app.Note == allowed.Note,
                "I dati della nuova installazione non corrispondono alla variante del catalogo.");
        else
            Safety.Require(Products.SupportsVersion(app.ProductId, app.Version), "Versione installata non supportata.");
        Safety.Require(Products.SupportsVersion(app.ProductId, target.Version), "Versione dell’applicazione non supportata.");
        var policy = FindPolicy(settings, app.PackageId);
        Safety.Require(policy == null || !policy.Hold, "Aggiornamenti sospesi per questa applicazione.");
        Safety.Require(policy == null || !policy.Bad.Any(v => Versions.Same(v, target.Version)),
            "Questa versione è sospesa.");
        Safety.Require(change.IsInstall || Versions.Compare(target.Version, app.Version) > 0,
            "Non ci sono versioni più recenti approvate.");
        Safety.Require(target.Hash != null && Regex.IsMatch(target.Hash, @"\A[0-9a-fA-F]{64}\z") &&
            Versions.Valid(target.CatalogVersion) && target.FileName == "installer." + app.Installer &&
            Uri.TryCreate(target.Source, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
            url.IsDefaultPort && url.HostNameType == UriHostNameType.Dns && url.UserInfo == "" && url.Fragment == "",
            "Il programma di installazione selezionato non è valido.");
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

    private AppInfo Resolve(AppInfo app)
    {
        Safety.Require(app != null && !string.IsNullOrWhiteSpace(app.Key), "Seleziona un’installazione presente nel registro di Windows.");
        var current = inventory.Read().SingleOrDefault(a => Id.Equals(a.Key, app.Key));
        Safety.Require(current != null && Id.Equals(current.Publisher, app.Publisher) && current.PerUser == app.PerUser
            && Id.Equals(current.Name, app.Name) && current.Version == app.Version,
            "L’installazione è cambiata. Aggiorna l’inventario.");
        return current;
    }
}
