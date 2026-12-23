using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Tests;

internal static class ApplicationCatalogTests
{
    private const string Chrome = "spm.googlechrome.x64.msi";
    private const string Source = "https://packages.example.org/choco/";

    private static PackageInfo Package(string version, string id = Chrome) => new()
    {
        Id = id, Version = version, Source = "approved",
        FileName = $"{id}.{version}.nupkg", Hash = new string('b', 64)
    };

    private sealed class Machine : IInventory, IFeed, IPackages, IOnlineUpdates
    {
        public readonly Settings Settings = new() { OnlineSource = Source };
        public readonly List<AppInfo> Apps = new();
        public readonly List<PackageInfo> Managed = new();
        public readonly List<string> Queries = new();
        public readonly FeedSnapshot Archive = new() { Path = "approved", Hash = new string('a', 64) };
        public bool MissingCli, InvalidFeed;
        public readonly ApplicationCatalog Catalog;
        public Machine() => Catalog = new ApplicationCatalog(this, this, this, this);
        public List<AppInfo> Read() => Apps;
        public FeedSnapshot Current(string cachePath) =>
            InvalidFeed ? throw new InvalidDataException("Modified package.") : Archive;

        public Task<List<PackageInfo>> ListAsync(string source, bool installed, string query, CancellationToken token)
        {
            if (MissingCli) throw new FileNotFoundException();
            if (installed) return Task.FromResult(Managed);
            Check.Equal(Source, source, "Use the configured HTTPS source");
            Queries.Add(query);
            return Task.FromResult(new List<PackageInfo>
            {
                Package("200.0", query), Package("202.0-rc", query),
                Package("300.0", query + ".extras"), Package("99.9", query)
            });
        }

        public bool CatalogUnavailable;
        public Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token)
        {
            if (CatalogUnavailable) throw new IOException("Catalog unavailable.");
            return Task.FromResult(new PackageInfo
            {
                Id = app.PackageId, Version = "128.0", CatalogVersion = "128.0", Hash = new string('a', 64),
                Source = "https://dl.google.com/test.exe", FileName = "installer." + app.Installer
            });
        }
        public Task ValidateAsync(AppChange app, CancellationToken token) => throw new NotSupportedException();
        public Task<ItemResult> ApplyAsync(AppChange app, Action<ProgressEvent> progress, Action beforeInstall) =>
            throw new NotSupportedException();

        public Task<FeedSnapshot> ExecuteAsync(FeedRequest request, Settings settings, List<AppInfo> inventory,
            Action<ProgressEvent> progress, CancellationToken token) => throw new NotSupportedException();
        public Task ValidateAsync(AppChange change, string source, CancellationToken token) => throw new NotSupportedException();
        public Task<ItemResult> ApplyAsync(AppChange change, string source, Action<ProgressEvent> progress) =>
            throw new NotSupportedException();

        public Task<List<AppRow>> Discover(bool online = false) =>
            Catalog.DiscoverAsync(Settings, online, null, CancellationToken.None);

        public AppInfo AddChrome()
        {
            var app = Products.Catalog().Single(x => x.PackageId == Chrome);
            app.Key = "HKLM:32:browser";
            app.Version = "120.0";
            app.Installer = "exe";
            Apps.Add(app);
            return app;
        }
    }

    public static async Task Run()
    {
        var machine = new Machine();
        var catalog = machine.Catalog;
        var settings = machine.Settings;
        var browser = machine.AddChrome();
        var archive = machine.Archive;
        archive.Packages.AddRange(new[] { Package("122.0"), Package("121.0"), Package("500.0", "other") });
        var row = (await machine.Discover()).Single();
        Check.Equal(PackageAction.Adopt, row.Offer.Action, "An untracked Windows installation requires adoption");
        Check.True(row.Offer.AllowMissing, "Missing previous version requires approval");
        Check.Equal("122.0", row.Available, "Highest compatible approved package");
        Check.Equal(0, machine.Queries.Count, "Local discovery must stay offline");
        archive.Packages.Add(Package("120.0.0"));
        Check.Throws<InvalidOperationException>(() => ApplicationCatalog.ValidateTarget(settings, row.Offer, archive),
            "Changed previous version availability invalidates approval");

        machine.Managed.Add(Package("120.0.0", Chrome.ToUpperInvariant()));
        row = (await machine.Discover()).Single();
        Check.Equal(PackageAction.Update, row.Offer.Action, "Matching installed Chocolatey package");
        Check.True(!row.Offer.AllowMissing, "Previous version exists");
        Check.Equal("122.0", row.Offer.Target.Version, "Local discovery remains bound to the archive");

        var change = row.Offer;
        void Validate() => ApplicationCatalog.ValidateTarget(settings, change, archive);
        Validate();
        change.Target = Package("122.0");
        change.Target.Hash = new string('c', 64);
        Check.Throws<InvalidOperationException>(Validate, "Different package digest");
        change.Target = Package("122.0");
        change.Target.Source = Source;
        Check.Throws<InvalidOperationException>(Validate, "Different package source");
        change.Target = Package("122.0");
        change.Target.FileName = "other.nupkg";
        Check.Throws<InvalidOperationException>(Validate, "Different package file");
        change.Target = Package("123.0");
        Check.Throws<InvalidOperationException>(Validate, "Unapproved version");
        change.Target = Package("120.0.0");
        Check.Throws<InvalidOperationException>(Validate, "No reinstall");
        change.Target = Package("122.0");
        browser.PerUser = true;
        Check.Throws<InvalidOperationException>(Validate, "Per-user installation");
        browser.PerUser = false;
        browser.Architecture = "x86";
        Check.Throws<InvalidOperationException>(Validate, "Architecture mismatch");
        browser.Architecture = "x64";
        settings.Mappings[Chrome] = "approved.chrome";
        Check.Throws<InvalidOperationException>(Validate, "Stale package mapping");
        settings.Mappings.Clear();

        foreach (var exclusion in new[] { Chrome, browser.ProductId })
        {
            settings.Exclusions.Add(exclusion.ToUpperInvariant());
            Check.Throws<InvalidOperationException>(Validate, "Excluded application");
            Check.True((await machine.Discover()).Single().Offer == null, "Excluded from discovery");
            settings.Exclusions.Clear();
        }

        settings.Policies[Chrome.ToUpperInvariant()] = new Policy { Bad = { "122.0.0" } };
        Check.Throws<InvalidOperationException>(Validate, "Suspended target version");
        Check.True((await machine.Discover()).Single().Offer == null, "No substitution for a blocked target");
        settings.Policies.Values.Single().Bad.Clear();
        catalog.SetPolicy(settings, browser, RuleAction.Suspend);
        Check.Throws<InvalidOperationException>(Validate, "Application on hold");
        catalog.SetPolicy(settings, browser, RuleAction.Resume);
        Check.Equal("120.0", settings.Policies[Chrome].Bad.Single(), "Resume retains a rejected version");
        catalog.SetPolicy(settings, browser, RuleAction.Confirm);
        Check.Equal("120.0", (await machine.Discover()).Single().Good, "Confirmed version visible");
        Check.Equal(0, settings.Policies[Chrome].Bad.Count, "Confirmation removes the suspension");
        Validate();

        machine.Managed[0].Version = "121.0";
        Check.True((await machine.Discover()).Single().Offer == null, "Disagreement is not adoption");
        machine.Managed[0] = Package("120.0", browser.UpstreamId);
        Check.True((await machine.Discover()).Single().Offer == null, "Do not adopt an installation under two package IDs");
        machine.Managed.Clear();
        machine.InvalidFeed = true;
        Check.True((await machine.Discover()).Single().Offer == null, "Do not replace a broken archive with an online offer");
        machine.InvalidFeed = false;
        machine.MissingCli = true;
        row = (await machine.Discover()).Single();
        Check.True(row.Offer == null && row.Status.Contains("Chocolatey non disponibile"), "Inventory without Chocolatey");
        Check.Throws<OperationCanceledException>(() => catalog.DiscoverAsync(settings, false, null,
            new CancellationToken(true)).GetAwaiter().GetResult(), "Cancelled discovery");
        settings.OnlineSource = "";
        machine.InvalidFeed = true;
        var direct = (await machine.Discover(true)).Single();
        Check.Equal(PackageAction.Online, direct.Offer.Action, "No technician, source, CLI or archive for online updates");
        Check.Equal(0, machine.Queries.Count, "No Chocolatey lookup for online offers");
        ApplicationCatalog.ValidateTarget(settings, direct.Offer, null);
        direct.Offer.Target.Hash = "";
        Check.Throws<InvalidOperationException>(() => ApplicationCatalog.ValidateTarget(settings, direct.Offer, null),
            "Missing online digest");
        settings.Policies[Chrome].Hold = true;
        Check.True((await machine.Discover(true)).Single().Offer == null, "Hold applies to online discovery");
        settings.Policies[Chrome].Hold = false;
        machine.CatalogUnavailable = true;
        var unavailable = (await machine.Discover(true)).Single();
        Check.True(unavailable.LookupFailed && unavailable.Offer == null, "Surface failed catalog access");
        await Associations();
    }

    private static async Task Associations()
    {
        var machine = new Machine();
        var settings = machine.Settings;
        var app = new AppInfo { Key = "HKLM:32:Python311", Publisher = "PSF", Name = "Python", Version = "3.11" };
        var other = new AppInfo { Key = "HKLM:32:Python312", Publisher = "PSF", Name = "Python", Version = "3.12" };
        machine.Apps.AddRange(new[] { app, other });
        machine.Catalog.Associate(settings, app, "python311");
        machine.Archive.Packages.Add(Package("4.0", "python311"));
        var rows = await machine.Discover(true);
        Check.Equal("python311", machine.Queries.Single(), "Monitoring uses the manual ID");
        Check.True(rows[0].Offer == null && rows[0].Available == "200.0", "Association is informational only");
        Check.Equal("", rows[1].Association, "Other versions have distinct registration keys");
        app.Publisher = "Another publisher";
        Check.Equal("", (await machine.Discover())[0].Association, "A different publisher cannot inherit an association");
        app.Publisher = "PSF";
        machine.Catalog.Associate(settings, app, "");
        Check.Equal(0, settings.Associations.Count, "Removing an association");
        Check.Throws<ArgumentException>(() => machine.Catalog.Associate(settings, app, "--all"),
            "Invalid monitoring ID");
        Check.Throws<InvalidOperationException>(() => machine.Catalog.Associate(settings, machine.AddChrome(), "other"),
            "Approved profiles cannot be redirected");
    }
}
