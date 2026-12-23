using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class OracleJreTests
{
    private const string Url = "https://javadl.oracle.com/webapps/download/AutoDL?BundleId=123456_0123456789abcdef0123456789abcdef";
    private const string Release = "8.0.5130.4";
    private const string Id = "Oracle.JavaRuntimeEnvironment";
    private static string Entry(string arch) =>
        $"- Architecture: {arch}\n  InstallerUrl: {Url}\n  InstallerSha256: {new string('A', 64)}\n" +
        "  AppsAndFeaturesEntries:\n  - InstallerType: wix\n";

    private static readonly string Manifest = $"PackageIdentifier: {Id}\nPackageVersion: {Release}\n" +
        "ManifestType: installer\nManifestVersion: 1.28.0\nInstallerType: exe\nScope: machine\n" +
        "UpgradeBehavior: uninstallPrevious\nInstallers:\n" + Entry("x86") + Entry("x64");

    private sealed class Catalog : HttpMessageHandler, IInventory
    {
        public string Yaml = Manifest;
        public int Calls;
        public readonly List<AppInfo> Apps = new();
        public List<AppInfo> Read() => Apps;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            const string path = "manifests/o/Oracle/JavaRuntimeEnvironment";
            var body = request.RequestUri.AbsoluteUri switch
            {
                "https://api.github.com/repos/microsoft/winget-pkgs/contents/" + path + "?ref=master" =>
                    "[{\"type\":\"dir\",\"name\":\"17.0\"},{\"type\":\"dir\",\"name\":\"" + Release + "\"}]",
                "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/" + path + "/" + Release + "/" + Id + ".installer.yaml" => Yaml,
                _ => throw new Exception("Unexpected request outside the Oracle JRE 8 catalog")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static AppInfo Installed(string arch)
    {
        var app = new AppInfo
        {
            Name = "Java 8 Update 471" + (arch == "x64" ? " (64-bit)" : ""),
            Publisher = "Oracle Corporation", Version = "8.0.4710.9",
            Architecture = arch, Key = "HKLM:" + arch + ":java", Installer = "msi"
        };
        Products.Identify(app, Products.Catalog().ToDictionary(a => a.Key), _ => new InstalledImage(arch));
        return app;
    }

    public static async Task Run()
    {
        var web = new Catalog();
        using var online = new OnlineUpdates(web, "", web, 20348, true);
        var catalog = new ApplicationCatalog(web, online);
        var settings = new Settings();
        Task<List<AppRow>> Scan() => catalog.DiscoverAsync(settings, null, default);
        foreach (var variant in Products.Catalog().Where(a => a.ProductId is "jre8" or "pdfcreator" or "vmwaretools"))
        {
            Check.True(!online.Supports(variant) && !catalog.Installable().Any(a => a.PackageId == variant.PackageId),
                "No fresh installation for " + variant.PackageId);
            Check.Throws<InvalidOperationException>(() => catalog.FindInstallAsync(settings, variant.PackageId, default).GetAwaiter().GetResult(),
                "Direct install blocked before contacting the catalog");
        }

        var app = Installed("x64");
        web.Apps.Add(app);
        settings.Exclusions.Add("jre8");
        await Scan();
        settings.Exclusions.Clear();
        settings.Policies[app.PackageId] = new Policy { Hold = true };
        await Scan();
        settings.Policies.Clear();
        app.PerUser = true;
        await Scan();
        app.PerUser = false;
        Check.Equal(0, web.Calls, "Per-user, suspended and excluded JREs stay local");
        foreach (var mutate in new Action<AppInfo>[]
        {
            a => a.Version = "17.0", a => a.Publisher = "Other", a => a.Architecture = "x86",
            a => a.PackageId = "spm.git.x64.exe", a => a.PerUser = true, a => a.Key = ""
        })
        {
            var other = Installed("x64");
            mutate(other);
            Check.True(!online.Supports(other), "Invalid runtime identity rejected");
        }

        var target = await online.FindAsync(app, default);
        Check.True(target.Id == app.PackageId && target.Version == Release && target.Source == "" &&
            target.Hash == "" && target.FileName == "", "Discovery does not provide executable material");
        var change = new AppChange { Before = app, Target = target };
        Check.Throws<InvalidOperationException>(() => ApplicationCatalog.ValidateTarget(settings, change),
            "Read-only results cannot enter a plan");
        Check.Throws<NotSupportedException>(() => online.ApplyAsync(change, null, () => throw new Exception("Unexpected Java launch"))
            .GetAwaiter().GetResult(), "Read-only results cannot reach the installer");
        Check.Equal(2, web.Calls, "One release listing and a single matching manifest");
        web.Apps.Add(Installed("x86"));
        var rows = await Scan();
        Check.True(rows.Count == 2 && rows.All(r => r.Available == Release && !r.LookupFailed &&
            r.Status.Contains("licenza Oracle") && r.Offer == null), "Installed x86 and x64 JRE versions are compared only");
        web.Apps.RemoveAt(1);
        app.Version = Release;
        var current = (await Scan()).Single();
        Check.True(current.Offer == null && current.Status.Contains("Nessuna versione più recente"), "Current JRE status");

        foreach (string bad in new[]
        {
            Manifest.Replace(Id, "Oracle.Other"), Manifest.Replace(Release, "17.0"),
            Manifest.Replace("machine", "user"), Manifest.Replace("exe", "msi"),
            Manifest.Replace("x64", "x86"), Manifest + Entry("x64"),
            Manifest.Replace("https:", "http:"), Manifest.Replace("oracle.com", "oracle.com.invalid"),
            Manifest.Replace("AutoDL", "Other"), Manifest.Replace(Url, Url + "&other=value")
        })
        {
            web.Yaml = bad;
            var row = (await Scan()).Single();
            Check.True(row.LookupFailed && row.Offer == null && row.Available == "", "Invalid Oracle release rejected");
        }

        web.Apps.Clear();
        int before = web.Calls;
        web.Apps.AddRange(Products.Catalog().Where(a => a.LocalOnly && a.Architecture == "x64"));
        rows = await Scan();
        Check.True(rows.Single(r => r.App.ProductId == "pdfcreator").Status.Contains("MSI") &&
            rows.Single(r => r.App.ProductId == "vmwaretools").Status.Contains("console") &&
            rows.All(r => r.Offer == null) && web.Calls == before, "Vendor-specific procedures stay offline");
    }
}
