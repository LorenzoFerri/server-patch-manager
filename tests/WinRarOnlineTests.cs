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

internal static class WinRarOnlineTests
{
    private sealed class Catalog : HttpMessageHandler, IInventory
    {
        public bool Corrupt;
        public readonly List<string> Calls = new();
        public List<AppInfo> Read() => new();

        internal static string Manifest(string version, string language)
        {
            var digits = version.Substring(0, 4).Replace(".", "");
            string file = "winrar-x64-" + digits + (language == "it" ? "it" : "") + ".exe";
            return $"PackageIdentifier: RARLab.WinRAR\nPackageVersion: {version}\n" +
                "ManifestType: installer\nManifestVersion: 1.28.0\nInstallerType: exe\nScope: machine\nInstallers:\n" +
                $"- InstallerLocale: {language}\n  Architecture: x64\n  InstallerUrl: https://www.rarlab.com/rar/{file}\n" +
                $"  InstallerSha256: {new string('A', 64)}\n";
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri;
            Calls.Add(uri.AbsoluteUri);
            if (uri.Host == "api.github.com")
                return Reply("[{\"type\":\"dir\",\"name\":\"7.22.0\"},{\"type\":\"dir\",\"name\":\"7.30.0\"}," +
                    "{\"type\":\"dir\",\"name\":\"7.23.0\"}]");
            Check.Equal("raw.githubusercontent.com", uri.Host, "Catalog requests only");
            string version = uri.Segments.Last(s => s.EndsWith("/", StringComparison.Ordinal)).TrimEnd('/');
            return Reply(Corrupt ? "invalid manifest" : Manifest(version, version == "7.30.0" ? "en" : "it"));
        }

        private static Task<HttpResponseMessage> Reply(string body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    public static async Task Run()
    {
        var italian = Products.Catalog().Single(a => a.PackageId == "spm.winrar.x64.it.exe");
        var english = Products.Catalog().Single(a => a.PackageId == "spm.winrar.x64.en.exe");
        var web = new Catalog();
        using var online = new OnlineUpdates(web, "", web, 20348, true);
        var latest = await online.FindAsync(italian, default);
        Check.True(latest.Version == "7.23.0" && latest.Source.EndsWith("723it.exe", StringComparison.Ordinal) &&
            web.Calls.Count == 3, "The newest Italian translation is independent of the English channel");
        Check.Equal("7.30.0", (await online.FindAsync(english, default)).Version, "The English release is available");
        Check.True(!OnlineRules.AllowedUri(english, new Uri(latest.Source), false), "An Italian executable cannot replace English");
        Check.Throws<InvalidDataException>(() => OnlineRules.Select(italian, "7.23.0", 20348, true,
            Catalog.Manifest("7.23.0", "it").Replace("723it.exe", "722it.exe")), "Version in WinRAR filename must match");

        using var lab = new OnlineUpdates(web, "", web, 20348, true, (app, releases) =>
        {
            Check.True(app.Version == "" && releases.SequenceEqual(new[] { "7.23.0", "7.22.0" }),
                "Lab version selection is restricted to the chosen language");
            return releases[1];
        });
        var initial = await lab.FindAsync(italian, default);
        Check.Equal("7.22.0", initial.Version, "Previous Italian release for the fixture");
        italian.Version = initial.Version;
        Check.Equal("7.23.0", (await lab.FindAsync(italian, default)).Version, "Production upgrade selection");
        web.Corrupt = true;
        int before = web.Calls.Count;
        Check.Throws<InvalidDataException>(() => online.FindAsync(italian, default).GetAwaiter().GetResult(),
            "Malformed metadata stops the search");
        Check.Equal(before + 2, web.Calls.Count, "Do not skip a corrupt release");
    }
}
