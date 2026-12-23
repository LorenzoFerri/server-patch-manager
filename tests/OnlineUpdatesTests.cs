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
        public bool Offline, Changed;
        public List<AppInfo> Read() => Changed ? new() : new() { App };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri.AbsoluteUri;
            Calls.Add(uri);
            if (Offline) throw new HttpRequestException("Simulated network loss");
            var body = uri switch
            {
                "https://api.github.com/repos/microsoft/winget-pkgs/contents/manifests/7/7zip/7zip?ref=master" =>
                    "[{\"type\":\"dir\",\"name\":\"26.06\"},{\"type\":\"dir\",\"name\":\"26.07-preview\"}," +
                    "{\"type\":\"dir\",\"name\":\"26.05\"},{\"type\":\"file\",\"name\":\"29.0\"}]",
                "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml" => Yaml,
                _ => throw new Exception("Unexpected or premature download " + uri)
            };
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
        // Default settings with no Chocolatey, no package source and no local archive.
        var catalog = new ApplicationCatalog(web, null, null, online);
        var rows = await catalog.DiscoverAsync(new Settings(), true, null, default);
        var offer = rows.Single().Offer;
        Check.True(offer?.Action == PackageAction.Online && offer.Target.Hash == Hash &&
            offer.Target.Source == Url && offer.Target.Version == "26.06", "Server 2008 x86 direct online offer");
        await online.ValidateAsync(offer, default);
        Check.True(web.Calls.Count == 3 && web.Calls[2] == web.Calls[1], "Recheck the exact approved version");

        void Reject(string yaml, string reason)
        {
            web.Yaml = yaml;
            var found = catalog.DiscoverAsync(new Settings(), true, null, default).GetAwaiter().GetResult().Single();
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
        var failed = (await catalog.DiscoverAsync(new Settings(), true, null, default)).Single();
        Check.True(failed.LookupFailed && failed.Offer == null && failed.Status.Contains("rete"), "Visible per-product network failure");
        web.Offline = false;
        web.Changed = true;
        Check.Throws<InvalidOperationException>(() => online.ValidateAsync(offer, default).GetAwaiter().GetResult(),
            "Fresh inventory required before installation");
    }
}
