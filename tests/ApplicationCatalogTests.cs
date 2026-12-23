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

    private static AppInfo Installed(string id = Chrome)
    {
        var app = Products.Catalog().Single(a => a.PackageId == id);
        app.Key = "HKLM:" + id;
        app.Version = "120.0";
        return app;
    }

    private static PackageInfo Package(AppInfo app) => new()
    {
        Id = app.PackageId, Version = "128.0", CatalogVersion = "128.0.1", Hash = new string('A', 64),
        Source = "https://publisher.example.org/setup." + app.Installer, FileName = "installer." + app.Installer
    };

    private sealed class Machine : IInventory, IOnlineUpdates, IProgress<ProgressEvent>
    {
        public readonly Settings Settings = new();
        public readonly List<AppInfo> Apps = new();
        public readonly List<string> Queries = new();
        public readonly List<int> Progress = new();
        public readonly ApplicationCatalog Catalog;
        public string UnsupportedId;
        public Func<AppInfo, PackageInfo> Lookup = Package;

        public Machine() => Catalog = new ApplicationCatalog(this, this);
        public List<AppInfo> Read() => Apps;
        public void Report(ProgressEvent step) => Progress.Add(step.Percent);

        public bool Supports(AppInfo variant) => variant.PackageId != UnsupportedId;

        public Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token)
        {
            if (!Supports(app)) throw new NotSupportedException("Unsupported OS architecture");
            Queries.Add(app.PackageId);
            return Task.FromResult(Lookup(app));
        }

        public Task ValidateAsync(AppChange app, CancellationToken token) => throw new NotSupportedException();
        public Task<ItemResult> ApplyAsync(AppChange app, Action<ProgressEvent> progress, Action beforeInstall) =>
            throw new NotSupportedException();

        public Task<List<AppRow>> Discover(CancellationToken token = default) =>
            Catalog.DiscoverAsync(Settings, this, token);

        public Task<AppChange> Install(string id = Chrome, CancellationToken token = default) =>
            Catalog.FindInstallAsync(Settings, id, token);
    }

    public static async Task Run()
    {
        await Discovery();
        await FreshInstallation();
        await InstallConflicts();
        await InstallPolicy();
        await InstallValidation();
        await Failures();
        await Policies();
        ValidateChanges();
    }

    private static async Task FreshInstallation()
    {
        var machine = new Machine();
        var list = machine.Catalog.Installable();
        Check.True(list.Any(a => a.PackageId == Chrome) && !list.Any(a => a.LocalOnly),
            "Only supported new installations are offered");
        Check.Equal(0, machine.Queries.Count, "Listing available variants does not query publishers");
        list.Single(a => a.PackageId == Chrome).Publisher = "Edited list";
        var offer = await machine.Install();
        Check.True(offer.IsInstall && offer.Before.Key == Chrome && offer.Before.PackageId == Chrome &&
            offer.Before.Version == "" && offer.Before.Publisher == "Google LLC", "Resolve a fresh built-in variant");
        Check.True(offer.Target.Id == Chrome && offer.Target.Version == "128.0" &&
            offer.Target.CatalogVersion == "128.0.1" && offer.Target.Hash == new string('A', 64),
            "Keep the exact approved publisher release and installer digest");
        Check.True(machine.Queries.SequenceEqual(new[] { Chrome }), "Resolve only the selected variant");
        ApplicationCatalog.ValidateTarget(machine.Settings, offer);

        var browser = Installed();
        browser.Publisher = "Google Inc.";
        machine.Apps.Add(browser);
        var upgrade = (await machine.Discover()).Single().Offer;
        Check.True(!upgrade.IsInstall && upgrade.Before == browser && upgrade.Before.Version == "120.0",
            "Updates preserve the installed publisher and registry identity");
        ApplicationCatalog.ValidateTarget(machine.Settings, upgrade);
        Check.True(Products.PublisherMatches(browser.ProductId, browser.Publisher) &&
            !Products.PublisherMatches(browser.ProductId, "Unknown publisher"), "Only known publisher aliases match");
    }

    private static async Task InstallConflicts()
    {
        var machine = new Machine();
        foreach (var existing in new[]
        {
            Installed(), Installed("spm.googlechrome.x86.msi"),
            new AppInfo { Name = "Google Chrome", Publisher = "Google Inc.", PerUser = true },
            new AppInfo { Name = "Google Chrome", Note = "Unresolved publisher" }
        })
        {
            machine.Apps.Clear();
            machine.Apps.Add(existing);
            Check.True(!machine.Catalog.Installable().Any(a => a.PackageId == Chrome),
                "Do not advertise an install over an existing registration");
            Check.Throws<InvalidOperationException>(() => machine.Install().GetAwaiter().GetResult(),
                "Recheck for conflicting installations even if the listing was bypassed");
        }
        machine.Apps.Clear();
        machine.Apps.Add(new AppInfo { Name = "7-Zip 24.09 (x64)", Publisher = "Igor Pavlov", PerUser = true });
        Check.Throws<InvalidOperationException>(() => machine.Install("spm.7zip.x64.msi").GetAwaiter().GetResult(),
            "A versioned uninstall name still blocks a conflicting machine installation");
        Check.Equal(0, machine.Queries.Count, "Existing installations block lookup");
        Check.True(Products.Conflicts(Installed("spm.firefox.x64.it.exe"), Installed("spm.firefox-esr.x64.en-us.msi")),
            "Do not replace the Firefox channel through a new installation");
        Check.True(Products.Conflicts(Installed("spm.reader-x86.x86.exe"), Installed("spm.reader-x64.x64.exe")),
            "Reader architecture changes require manual review");
        Check.True(!Products.Conflicts(Installed("spm.vcredist140-x86.x86.exe"), Installed("spm.vcredist140-x64.x64.exe")),
            "The x86 and x64 VC++ runtimes can coexist");
        var offer = await machine.Install();
        machine.Apps.Add(Installed());
        Check.Throws<InvalidOperationException>(() => ApplicationCatalog.RequireAbsent(offer.Before, machine.Apps),
            "A newly registered installation invalidates the absence check");

        var plan = new Job { BackupConfirmed = true, EndUtc = 60 * Timing.Minute, Apps = { offer } };
        Safety.CheckPlan(plan, 0);
        plan.Apps.Add(new AppChange { Before = Installed("spm.googlechrome.x86.msi"),
            Target = Package(Installed("spm.googlechrome.x86.msi")) });
        Check.Throws<InvalidOperationException>(() => Safety.CheckPlan(plan, 0),
            "Two variants of the same product cannot share a plan with a new installation");
    }

    private static async Task InstallPolicy()
    {
        var machine = new Machine { UnsupportedId = Chrome };
        Check.True(!machine.Catalog.Installable().Any(a => a.PackageId == Chrome),
            "Hide variants unsupported on this machine");
        var error = Check.Throws<NotSupportedException>(() => machine.Install().GetAwaiter().GetResult(),
            "Direct lookup retains the platform-specific failure");
        Check.Equal("Unsupported OS architecture", error.Message, "Preserve the publisher adapter diagnostic");
        machine.UnsupportedId = null;
        void Reject(string id) => Check.Throws<InvalidOperationException>(() => machine.Install(id).GetAwaiter().GetResult(),
            "Reject ineligible installation " + id);
        foreach (string id in new[] { null, "", "unknown", "spm.pdfcreator.x64.msi", "spm.7zip.x64.zip" }) Reject(id);
        foreach (string id in new[] { "googlechrome", Chrome })
        {
            machine.Settings.Exclusions.Add(id.ToUpperInvariant());
            Reject(Chrome);
            machine.Settings.Exclusions.Clear();
        }
        machine.Settings.Policies[Chrome] = new Policy { Hold = true };
        Reject(Chrome);
        Check.Throws<OperationCanceledException>(() =>
            machine.Install(token: new CancellationToken(true)).GetAwaiter().GetResult(), "Cancelled install lookup");
        Check.Equal(0, machine.Queries.Count, "Policy and identity checks run before publisher access");
        machine.Settings.Policies[Chrome] = new Policy { Bad = { "128.0.0" } };
        Reject(Chrome);
        Check.Equal(1, machine.Queries.Count, "A blocked release cannot be substituted");
        var advanced = await machine.Install("spm.git.x64.exe");
        var job = new Job { BackupConfirmed = true, EndUtc = 60 * Timing.Minute, Apps = { advanced } };
        Check.Throws<InvalidOperationException>(() => Safety.CheckPlan(job, 0), "New advanced products require consent");
        job.AdvancedApproved = true;
        Safety.CheckPlan(job, 0);
    }

    private static async Task InstallValidation()
    {
        var machine = new Machine();
        foreach (var mutate in new Action<AppChange>[]
        {
            c => c.IsInstall = false, c => c.Before.Key = "HKLM:other", c => c.Before.Version = "120.0",
            c => c.Before.Publisher = "Google Inc.", c => c.Before.Name = "Other application",
            c => c.Before.Architecture = "x86", c => c.Before.Advanced = true, c => c.Before.PerUser = true,
            c => c.Target.Hash = "", c => c.Target.Source = "http://publisher.example.org/setup.msi",
            c => c.Target.Version = "invalid", c => c.Target.FileName = "setup.exe"
        })
        {
            var offer = await machine.Install();
            mutate(offer);
            Check.Throws<InvalidOperationException>(() => ApplicationCatalog.ValidateTarget(machine.Settings, offer),
                "Changed installation metadata cannot bypass catalog validation");
        }
        machine.Lookup = _ => Package(Installed("spm.googlechrome.x86.msi"));
        Check.Throws<InvalidOperationException>(() => machine.Install().GetAwaiter().GetResult(),
            "The publisher must resolve the exact chosen variant");
        using var stop = new CancellationTokenSource();
        machine.Lookup = app => { stop.Cancel(); return Package(app); };
        Check.Throws<OperationCanceledException>(() => machine.Install(token: stop.Token).GetAwaiter().GetResult(),
            "Cancellation while resolving a version discards the offer");
    }

    private static async Task Discovery()
    {
        var machine = new Machine();
        Check.Equal(0, (await machine.Discover()).Count, "Empty inventory");
        var browser = Installed();
        var zip = Installed("spm.7zip.x86.exe");
        var user = Installed();
        user.PerUser = true;
        machine.Apps.AddRange(new[] { browser, zip, user, Installed("spm.pdfcreator.x86.msi"),
            new AppInfo { Note = "Unidentified" } });

        var rows = await machine.Discover();
        Check.True(machine.Queries.SequenceEqual(new[] { Chrome, zip.PackageId }),
            "Only supported machine products reach the publisher catalog");
        Check.Equal(100, machine.Progress.Last(), "Report completion");
        Check.Equal(5, rows.Count, "Preserve all inventory rows");
        Check.True(rows[0].Offer.Before == browser && rows[0].Offer.Target.Id == Chrome, "Keep the selected variant");
        Check.Equal("128.0", rows[0].Available, "Show the installed product version from the offer");
        Check.Equal("128.0.1", rows[0].Offer.Target.CatalogVersion, "Keep the exact catalog release for verification");
        Check.Equal("installer.exe", rows[1].Offer.Target.FileName, "x86 executable offer");
        Check.True(rows.Skip(2).All(r => r.Offer == null && !r.LookupFailed), "Inventory-only products");
        Check.Equal("Unidentified", rows.Last().Status, "Preserve the inventory diagnostic");

        browser.Version = "128.0.0";
        zip.Version = "129.0";
        Check.True((await machine.Discover()).All(r => r.Offer == null), "No reinstall or downgrade");
    }

    private static async Task Failures()
    {
        var machine = new Machine { Apps = { Installed(), Installed("spm.7zip.x86.exe") } };
        foreach (var error in new Exception[] { new IOException("Network failure"), new TimeoutException(),
            new InvalidDataException(), new NotSupportedException("Unavailable for this OS") })
        {
            machine.Lookup = app => app.PackageId == Chrome ? throw error : Package(app);
            var rows = await machine.Discover();
            Check.True(rows[0].Offer == null && rows[0].Status.Contains(error.Message), "Explain a missing offer");
            Check.Equal(error is not NotSupportedException, rows[0].LookupFailed, "Distinguish failure from unsupported");
            Check.True(rows[1].Offer != null, "A product-specific failure does not hide other updates");
        }

        machine.Queries.Clear();
        Check.Throws<OperationCanceledException>(() => machine.Discover(new CancellationToken(true)).GetAwaiter().GetResult(),
            "Reject a cancelled search before querying");
        Check.Equal(0, machine.Queries.Count, "Cancelled search sends no requests");
        using var stop = new CancellationTokenSource();
        machine.Lookup = app => { stop.Cancel(); return Package(app); };
        Check.Throws<OperationCanceledException>(() => machine.Discover(stop.Token).GetAwaiter().GetResult(),
            "Stop a search in progress");
        Check.Equal(1, machine.Queries.Count, "Cancellation prevents the next lookup");
    }

    private static async Task Policies()
    {
        var browser = Installed();
        var machine = new Machine { Apps = { browser } };
        var settings = machine.Settings;
        var offer = (await machine.Discover()).Single().Offer;
        void Validate() => ApplicationCatalog.ValidateTarget(settings, offer);
        void Set(RuleAction action) => machine.Catalog.SetPolicy(settings, browser, action);
        Validate();
        machine.Queries.Clear();
        foreach (var exclusion in new[] { Chrome, browser.ProductId })
        {
            settings.Exclusions.Add(exclusion.ToUpperInvariant());
            Check.Throws<InvalidOperationException>(Validate, "Reject newly excluded applications");
            Check.True((await machine.Discover()).Single().Offer == null, "No offer for an exclusion");
            settings.Exclusions.Clear();
        }
        Set(RuleAction.Suspend);
        Check.Throws<InvalidOperationException>(Validate, "Reject newly suspended applications");
        Check.True((await machine.Discover()).Single().Offer == null, "No offer during a hold");
        Check.Equal(0, machine.Queries.Count, "No online lookup for excluded or suspended products");
        Set(RuleAction.Resume);
        Check.Equal("120.0", settings.Policies[Chrome].Bad.Single(), "Resume retains a rejected version");
        Set(RuleAction.Confirm);
        Check.Equal("120.0", (await machine.Discover()).Single().Good, "Confirmed version visible");
        Check.Equal(0, settings.Policies[Chrome].Bad.Count, "Confirmation removes the suspension");
        Validate();

        settings.Policies.Clear();
        settings.Policies[Chrome.ToUpperInvariant()] = new Policy { Bad = { "128.0.0" } };
        Check.Throws<InvalidOperationException>(Validate, "Reject equivalent blocked versions");
        Check.True((await machine.Discover()).Single().Offer == null, "Do not substitute a blocked release");
        machine.Apps[0] = Installed();
        machine.Apps[0].Version = "121.0";
        Check.Throws<InvalidOperationException>(() => Set(RuleAction.Confirm), "Policy edits need fresh inventory");
    }

    private static void ValidateChanges()
    {
        void Reject(Action<AppChange> mutate, string reason)
        {
            var app = Installed();
            var change = new AppChange { Before = app, Target = Package(app) };
            mutate(change);
            Check.Throws<InvalidOperationException>(() => ApplicationCatalog.ValidateTarget(new Settings(), change), reason);
        }

        Reject(c => c.Before.PerUser = true, "Per-user installation");
        Reject(c => c.IsInstall = true, "An update cannot be reclassified as an installation");
        Reject(c => c.Before.Key = "", "Missing registry key");
        Reject(c => c.Before.LocalOnly = true, "Product requires manual handling");
        Reject(c => c.Before.ProductId = "7zip", "Product mismatch");
        Reject(c => c.Before.Architecture = "x86", "Architecture mismatch");
        Reject(c => c.Before.Channel = "beta", "Channel mismatch");
        Reject(c => c.Before.Locale = "it", "Language mismatch");
        Reject(c => c.Before.Installer = "exe", "Installer format mismatch");
        Reject(c => c.Before.Advanced = true, "Changed approval level");
        Reject(c => c.Target.Id = "spm.googlechrome.x86.msi", "Wrong target variant");
        Reject(c => c.Target.Hash = new string('z', 64), "Non-hexadecimal digest");
        Reject(c => c.Target.Hash = "", "Missing digest");
        Reject(c => c.Target.CatalogVersion = "128.0-rc", "Unstable catalog version");
        Reject(c => c.Target.FileName = "../installer.msi", "Unexpected installer filename");
        Reject(c => c.Target.Version = "120.0.0", "Reinstallation");
        Reject(c => c.Target.Version = "119.0", "Downgrade");
        foreach (var url in new[] { "http://example.org/file.msi", "https://user@example.org/file.msi",
            "https://example.org:8443/file.msi", "https://example.org/file.msi#fragment", "file:///installer.msi" })
            Reject(c => c.Target.Source = url, "Untrusted installer URL");
    }
}
