using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class OnlineUpdatesTests
{
    private const string Url = "https://github.com/ip7z/7zip/releases/download/26.06/7z2606.exe";
    private static readonly string Hash = new string('A', 64);
    private static readonly string Manifest = "PackageIdentifier: 7zip.7zip\nPackageVersion: '26.06'\n" +
        "ManifestType: installer\nManifestVersion: 1.28.0\nInstallerType: exe\nScope: machine\nInstallers:\n" +
        $"- Architecture: x86\n  InstallerUrl: {Url}\n  InstallerSha256: {Hash}\n";

    private sealed class Catalog : HttpMessageHandler, IInventory
    {
        public readonly AppInfo App = Products.Catalog().Single(a => a.PackageId == "spm.7zip.x86.exe");
        public string Yaml = Manifest;
        public readonly List<string> Calls = new();
        public readonly List<AppInfo> Registrations = new();
        public Action OnManifest;
        public Func<HttpResponseMessage> ErrorResponse;
        public bool Offline, Changed;
        public List<AppInfo> Read() => Changed ? Registrations.ToList() : new() { App };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri.AbsoluteUri;
            Calls.Add(uri);
            if (ErrorResponse != null) return Task.FromResult(ErrorResponse());
            if (Offline) throw new HttpRequestException("Simulated network loss");
            var body = uri switch
            {
                "https://api.github.com/repos/microsoft/winget-pkgs/contents/manifests/7/7zip/7zip?ref=master" =>
                    "[{\"type\":\"dir\",\"name\":\"26.05\"},{\"type\":\"dir\",\"name\":\"26.07-preview\"}," +
                    "{\"type\":\"dir\",\"name\":\"26.06\"},{\"type\":\"file\",\"name\":\"29.0\"}]",
                "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml" => Yaml,
                "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/7/7zip/7zip/26.05/7zip.7zip.installer.yaml" =>
                    Yaml.Replace("26.06", "26.05").Replace("7z2606", "7z2605"),
                _ => throw new Exception("Unexpected or premature download " + uri)
            };
            if (uri.EndsWith(".yaml", StringComparison.Ordinal)) OnManifest?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    public static async Task Run()
    {
        var vlc = Products.Catalog().Single(a => a.PackageId == "spm.vlc.x86.exe");
        const string origin = "https://download.videolan.org/pub/videolan/vlc/";
        const string file = "3.0.24/win32/vlc-3.0.24-win32.exe";
        var manifest = Manifest.Replace(Url, origin + file).Replace("7zip.7zip", "VideoLAN.VLC").Replace("26.06", "3.0.24");
        var mirror = OnlineRules.Select(vlc, "3.0.24", 7601, true, manifest);
        Check.True(mirror.Source == "https://ftp.fau.de/videolan/vlc/" + file && mirror.Hash == Hash,
            "The fixed VideoLAN mirror preserves the exact release path and digest");
        Check.True(!OnlineRules.AllowedUri(vlc, new Uri("https://example.org/" + file), true), "No arbitrary VideoLAN redirects");
        Check.Throws<InvalidDataException>(() => OnlineRules.Select(vlc, "3.0.24", 7601, true,
            manifest.Replace(origin, "https://example.org/")), "Only rewrite the approved VideoLAN origin");

        var web = new Catalog();
        web.App.Version = "26.05";
        web.App.Key = "HKLM:x86:7zip";
        using var online = new OnlineUpdates(web, "", web, 6002, false);
        var catalog = new ApplicationCatalog(web, online);
        var rows = await catalog.DiscoverAsync(new Settings(), null, default);
        var offer = rows.Single().Offer;
        Check.True(offer != null && offer.Target.Hash == Hash &&
            offer.Target.Source == Url && offer.Target.Version == "26.06", "Server 2008 x86 direct online offer");
        await online.ValidateAsync(offer, default);
        Check.True(web.Calls.Count == 3 && web.Calls[2] == web.Calls[1], "Recheck the exact approved version");

        void Reject(string yaml, string reason)
        {
            web.Yaml = yaml;
            var found = catalog.DiscoverAsync(new Settings(), null, default).GetAwaiter().GetResult().Single();
            Check.True(found.Offer == null, reason);
        }
        web.Yaml = Manifest.Replace(Hash, new string('C', 64));
        Check.Throws<InvalidDataException>(() => online.ValidateAsync(offer, default).GetAwaiter().GetResult(), "Changed checksum");
        Reject(Manifest.Replace("x86", "x64"), "No wrong-bitness upgrade");
        Reject(Manifest.Replace("machine", "user"), "No current-user installation");
        Reject(Manifest.Replace("github.com/ip7z", "github.com/other"), "No alternate repository");
        Reject(Manifest.Replace("Scope:", "MinimumOSVersion: 6.1.7601.0\nScope:"), "Honor installer OS floor");
        Reject(Manifest.Replace("Scope:", "UpgradeBehavior: uninstallPrevious\nScope:"), "Never remove the previous version");
        Reject(Manifest.Replace("Scope:", "Dependencies:\n  WindowsFeatures:\n  - Hyper-V\nScope:"), "Unverified dependency");
        Reject(Manifest + Manifest.Substring(Manifest.IndexOf("- Architecture:", StringComparison.Ordinal)), "Ambiguous entries");
        web.Yaml = Manifest;
        web.Offline = true;
        var failed = (await catalog.DiscoverAsync(new Settings(), null, default)).Single();
        Check.True(failed.LookupFailed && failed.Offer == null && failed.Status.Contains("rete"), "Visible per-product network failure");
        web.Offline = false;
        foreach (var status in new[] { WebExceptionStatus.SecureChannelFailure, WebExceptionStatus.TrustFailure })
        {
            web.ErrorResponse = () => throw new HttpRequestException("Localized network error", new WebException("Localized message", status));
            var blocked = (await catalog.DiscoverAsync(new Settings(), null, default)).Single();
            Check.True(blocked.LookupFailed && blocked.Offer == null && blocked.Status.Contains("api.github.com") &&
                blocked.Status.Contains(status == WebExceptionStatus.TrustFailure ? "certificato" : "Server 2008 SP2"),
                "Distinguish TLS negotiation from certificate validation independently of the OS language");
        }
        web.ErrorResponse = null;
        web.Changed = true;
        Check.Throws<InvalidOperationException>(() => online.ValidateAsync(offer, default).GetAwaiter().GetResult(),
            "Fresh inventory required before installation");
        await FreshInstall();
        await RateLimits();
    }

    private static async Task RateLimits()
    {
        var web = new Catalog { Changed = true };
        web.App.Version = "26.05";
        web.Registrations.Add(web.App);
        web.Registrations.Add(Products.Catalog().Single(a => a.PackageId == "spm.winmerge.x86.exe"));
        web.Registrations.Add(Products.Catalog().Single(a => a.PackageId == "spm.jre8.x86.exe"));
        using var online = new OnlineUpdates(web, "", web, 20348, true);
        var catalog = new ApplicationCatalog(web, online);
        web.ErrorResponse = () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", "1893456000");
            return response;
        };
        var rows = await catalog.DiscoverAsync(new Settings(), null, default);
        Check.True(web.Calls.Count == 1 && rows.Take(2).All(r => r.LookupFailed && r.Offer == null &&
            r.Status.Contains("01/01/2030 00:00:00 UTC")), "One blocked lookup stops the scan and preserves the reset time");
        Check.True(!rows[2].LookupFailed && rows[2].Status.Contains("licenza"), "Unsupported products keep their local reason");
        web.ErrorResponse = () => new HttpResponseMessage(HttpStatusCode.Forbidden);
        rows = await catalog.DiscoverAsync(new Settings(), null, default);
        Check.True(web.Calls.Count == 3 && rows[0].Status.Contains("HTTP 403") && !rows[0].Status.Contains("Limite"),
            "A new scan runs independently and an ordinary access denial is not a quota result");
        web.ErrorResponse = () =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.Add("Retry-After", "120");
            return response;
        };
        rows = await catalog.DiscoverAsync(new Settings(), null, default);
        Check.True(web.Calls.Count == 4 && rows[1].LookupFailed && rows[1].Status.Contains("120 secondi"),
            "Report the requested wait without automatic retries");
    }

    private static async Task FreshInstall()
    {
        var web = new Catalog { Changed = true };
        var requested = "26.05";
        using var online = new OnlineUpdates(web, "", web, 6002, false, (app, releases) =>
        {
            Check.True(app.PackageId == web.App.PackageId && releases.SequenceEqual(new[] { "26.06", "26.05" }),
                "The selector receives stable versions in descending order for this variant");
            return requested;
        });
        var catalog = new ApplicationCatalog(web, online);
        var change = await catalog.FindInstallAsync(new Settings(), web.App.PackageId, default);
        Check.True(change.IsInstall && change.Target.Version == requested, "Resolve an earlier listed release for first install");
        requested = "26.04";
        Check.Throws<InvalidDataException>(() => online.FindAsync(web.App, default).GetAwaiter().GetResult(),
            "A release outside the version list cannot be selected");
        web.App.Version = change.Target.Version;
        web.Registrations.Add(web.App);
        var update = (await catalog.DiscoverAsync(new Settings(), null, default)).Single().Offer;
        Check.True(update != null && !update.IsInstall && update.Target.Version == "26.06",
            "An installation selector must never override the production update lookup");
        web.Registrations.Clear();
        web.App.Version = "";
        await online.ValidateAsync(change, default);
        var calls = web.Calls.Count;
        void Refuse(string reason) => Check.Throws<InvalidOperationException>(
            () => online.ValidateAsync(change, default).GetAwaiter().GetResult(), reason);
        change.Before.Version = "24.0";
        Refuse("An upgrade cannot masquerade as a first installation");
        change.Before.Version = "";
        var other = Products.Catalog().Single(a => a.PackageId == "spm.7zip.x64.msi");
        foreach (var existing in new[] { web.App, other, new AppInfo { Name = "7-Zip", PerUser = true } })
        {
            web.Registrations.Add(existing);
            Refuse("An existing installation blocks installing the same product again");
            web.Registrations.Clear();
        }
        Check.True(web.Calls.Count == calls, "Check the local inventory before requesting the manifest");
        web.OnManifest = () => web.Registrations.Add(other);
        Check.Throws<InvalidOperationException>(() => online.ApplyAsync(change, null,
            () => throw new Exception("Unexpected launch")).GetAwaiter().GetResult(),
            "A registration appearing during validation must block the download");
        Check.True(web.Calls.Count == calls + 1 && web.Registrations.Count == 1, "Only the manifest was requested");

        var chrome = Products.Catalog().Single(a => a.ProductId == "googlechrome" && a.Architecture == "x64");
        var actual = Products.Catalog().Single(a => a.PackageId == chrome.PackageId);
        actual.Key = "HKLM:x64:chrome";
        actual.Version = "123.0.0.1";
        actual.Publisher = "Google Inc.";
        web.Registrations.Clear();
        web.Registrations.Add(actual);
        var installed = new AppChange { IsInstall = true, Before = chrome, Target = new PackageInfo { Version = actual.Version } };
        online.CheckInventory(installed, true);
        actual.Publisher = "Other";
        Check.Throws<InvalidOperationException>(() => online.CheckInventory(installed, true), "Only approved publisher aliases");
        actual.Publisher = chrome.Publisher;
        actual.Architecture = "x86";
        Check.Throws<InvalidOperationException>(() => online.CheckInventory(installed, true), "Verify the installed variant");
    }
}
