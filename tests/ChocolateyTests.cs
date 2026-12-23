using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class ChocolateyTests
{
    private const string Id = "spm.googlechrome.x64.msi";

    private sealed class Cli : IChocolateyRunner
    {
        public readonly List<string[]> Calls = new();
        private readonly Queue<CliResult> responses;
        public Cli(params CliResult[] replies) => responses = new Queue<CliResult>(replies);

        public CliResult Run(params string[] args)
        {
            Calls.Add(args);
            return responses.Dequeue();
        }
    }

    private sealed class Inventory : IInventory
    {
        public string Current = "123.1";
        public string Final = "124.0";
        public int Reads;

        public List<AppInfo> Read() => new() { Chrome(Reads++ == 0 ? Current : Final) };
    }

    private static AppInfo Chrome(string version) => new()
    {
        Key = "machine.chrome", ProductId = "googlechrome", PackageId = Id, UpstreamId = "googlechrome", Publisher = "Google LLC",
        Name = "Google Chrome", Version = version, Architecture = "x64", Channel = "stable", Installer = "msi"
    };

    public static void Run()
    {
        Query();
        var root = Path.Combine(Path.GetTempPath(), "Chocolatey tests " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, Id + ".124.0.0.nupkg");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry(Id + ".nuspec").Open()))
                writer.Write($"<package><metadata><id>{Id}</id><version>124.0.0</version></metadata></package>");
            var change = new AppChange { Before = Chrome("123.1"), Target = FeedPackage.Read(path) };
            Upgrade(change, root);
            RejectChanges(change, root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void Query()
    {
        const string feed = "https://packages.example.org/chocolatey/";
        var cli = new Cli(new CliResult(0, "Demo|1.9\r\nDemo|1.10\r\nDemo|2.0-beta\r\n"),
            new CliResult(2), new CliResult(0, "Wrong|1.0"), new CliResult(1));
        var adapter = new ChocolateyPackages(cli, new Inventory());
        var hits = adapter.ListAsync(feed, false, "demo", default).GetAwaiter().GetResult();
        Check.Equal(2, hits.Count, "Only stable versions appear in search");
        Check.Equal("1.10", hits[0].Version, "Search uses numeric ordering");
        var search = cli.Calls[0];
        Check.True(search[0] == "search" && search.Contains("--source=" + feed) && search.Contains("--exact")
            && search.Contains("--limit-output") && search.Contains("--all-versions"), "Search one explicit source");
        Check.Equal(0, adapter.ListAsync("", true, "", default).GetAwaiter().GetResult().Count, "Enhanced empty result");
        Check.True(cli.Calls[1][0] == "list" && !cli.Calls[1].Any(a => a.StartsWith("--source=")), "Local inventory");
        Check.Throws<InvalidDataException>(() => adapter.ListAsync(feed, false, "demo", default).GetAwaiter().GetResult(),
            "A different package is not an exact match");
        Check.Throws<InvalidOperationException>(() => adapter.ListAsync("", true, "", default).GetAwaiter().GetResult(),
            "CLI failure is not an empty inventory");
        Check.Throws<ArgumentException>(() => adapter.ListAsync(feed, false, "", default).GetAwaiter().GetResult(),
            "No unbounded online search");
        Check.Throws<OperationCanceledException>(() =>
            adapter.ListAsync("", true, "", new CancellationToken(true)).GetAwaiter().GetResult(), "Cancelled request");
        Check.Equal(4, cli.Calls.Count, "Invalid requests never reach the CLI");
        Check.Equal("\"C:\\Local Feed\\\\\"", ChocolateyRunner.Quote(@"C:\Local Feed\"), "Quoted trailing slash");
        Check.Throws<ArgumentException>(() => ChocolateyRunner.Quote("\""), "Reject embedded quotes");
    }

    private static Cli Managed(int code, string final = "124.0.0") =>
        new(new CliResult(0, Id + "|123.1.0"), new CliResult(code), new CliResult(0, Id + "|" + final));

    private static void Upgrade(AppChange change, string root)
    {
        var cli = Managed(3010);
        var phases = new List<string>();
        var result = new ChocolateyPackages(cli, new Inventory(), _ => false)
            .ApplyAsync(change, root, step => phases.Add(step.Stage)).GetAwaiter().GetResult();
        Check.True(result.Success && result.Restart && !result.RequiredReview, "3010 confirmed in both inventories");
        Check.True(phases.SequenceEqual(new[] { "Chocolatey", "Verifica" }), "Report execution and verification separately");
        Check.True(cli.Calls.Select(a => a[0]).SequenceEqual(new[] { "list", "upgrade", "list" }), "Check before and after");
        var args = cli.Calls[1];
        Check.True(args[1] == Id && args.Contains("--version=124.0.0") && args.Contains("--source=" + root)
            && args.Contains("--fail-on-not-installed") && args.Contains("--use-package-exit-codes")
            && args.Contains("--require-checksums") && args.Contains("--execution-timeout=0")
            && !args.Contains("--force") && !args.Contains("--include-configured-sources"), "Exact managed upgrade");

        foreach (var code in new[] { 1, 2, 350, 1604, 1641 })
        {
            var error = new ChocolateyPackages(Managed(code), new Inventory(), _ => false)
                .ApplyAsync(change, root, null).GetAwaiter().GetResult();
            Check.True(!error.Success && error.RequiredReview, "Unexpected exit requires review " + code);
        }
        var stale = new ChocolateyPackages(Managed(0), new Inventory { Final = "123.1" }, _ => false)
            .ApplyAsync(change, root, null).GetAwaiter().GetResult();
        Check.True(!stale.Success && stale.RequiredReview, "CLI success alone cannot prove the product changed");
        var wrong = new ChocolateyPackages(Managed(3010, "124.1"), new Inventory(), _ => false)
            .ApplyAsync(change, root, null).GetAwaiter().GetResult();
        Check.True(!wrong.Success && wrong.RequiredReview && wrong.Restart, "Keep restart signal on failed verification");

        change.Action = PackageAction.Adopt;
        var adoption = new Cli(new CliResult(0, "googlechrome.other|1.0"), new CliResult(0), new CliResult(0, Id + "|124.0"));
        result = new ChocolateyPackages(adoption, new Inventory(), _ => false)
            .ApplyAsync(change, root, null).GetAwaiter().GetResult();
        Check.True(result.Success && adoption.Calls[1].Contains("--install-if-not-installed"), "Explicit adoption");
        Check.Throws<InvalidOperationException>(() => new ChocolateyPackages(Managed(0), new Inventory())
            .ValidateAsync(change, root, default).GetAwaiter().GetResult(), "Cannot adopt an already tracked product");
        var conflicting = new Cli(new CliResult(0, "GoogleChrome|123.1.0-beta"));
        Check.Throws<InvalidOperationException>(() => new ChocolateyPackages(conflicting, new Inventory(), _ => false)
            .ApplyAsync(change, root, null).GetAwaiter().GetResult(), "Adoption cannot duplicate an upstream owner");
        Check.True(conflicting.Calls.Count == 1 && conflicting.Calls[0].Contains("--pre") &&
            !conflicting.Calls[0].Contains("--exact"), "All local owners checked before execution");
        change.Action = PackageAction.Update;
        var both = Managed(0, "124.0.0\ngooglechrome|123.1.0");
        result = new ChocolateyPackages(both, new Inventory(), _ => false)
            .ApplyAsync(change, root, null).GetAwaiter().GetResult();
        Check.True(result.RequiredReview && !result.Success, "Competing package after upgrade requires review");
    }

    private static void RejectChanges(AppChange change, string root)
    {
        var cli = Managed(0);
        var adapter = new ChocolateyPackages(cli, new Inventory(), name => name == "chrome");
        Check.Throws<InvalidOperationException>(() => adapter.ApplyAsync(change, root, null).GetAwaiter().GetResult(),
            "Busy process blocks upgrade");
        Check.Equal(1, cli.Calls.Count, "Busy product never reaches upgrade");
        Check.Throws<InvalidOperationException>(() => new ChocolateyPackages(Managed(0), new Inventory { Current = "123.2" })
            .ValidateAsync(change, root, default).GetAwaiter().GetResult(), "Changed registry version blocks upgrade");
        Check.Throws<InvalidOperationException>(() => new ChocolateyPackages(new Cli(new CliResult(2)), new Inventory())
            .ValidateAsync(change, root, default).GetAwaiter().GetResult(), "Missing package requires explicit adoption");
        Check.Throws<InvalidOperationException>(() => adapter.ValidateAsync(change, "https://packages.example.org/", default)
            .GetAwaiter().GetResult(), "No installation directly from an online feed");
        change.Target.Hash = new string('0', 64);
        Check.Throws<InvalidDataException>(() => adapter.ValidateAsync(change, root, default).GetAwaiter().GetResult(),
            "Changed package digest prevents execution");
    }
}
