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
        public Func<AppInfo, PackageInfo> Lookup = Package;

        public Machine() => Catalog = new ApplicationCatalog(this, this);
        public List<AppInfo> Read() => Apps;
        public void Report(ProgressEvent step) => Progress.Add(step.Percent);

        public Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token)
        {
            Queries.Add(app.PackageId);
            return Task.FromResult(Lookup(app));
        }

        public Task ValidateAsync(AppChange app, CancellationToken token) => throw new NotSupportedException();
        public Task<ItemResult> ApplyAsync(AppChange app, Action<ProgressEvent> progress, Action beforeInstall) =>
            throw new NotSupportedException();

        public Task<List<AppRow>> Discover(CancellationToken token = default) =>
            Catalog.DiscoverAsync(Settings, this, token);
    }

    public static async Task Run()
    {
        await Discovery();
        await Failures();
        await Policies();
        ValidateChanges();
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
