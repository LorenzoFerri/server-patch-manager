using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class ChocolateyPackages : IPackages
{
    private readonly IChocolateyRunner runner;
    private readonly IInventory inventory;
    private readonly Func<string, bool> running;

    public ChocolateyPackages(IChocolateyRunner runner, IInventory inventory)
        : this(runner, inventory, IsRunning) { }

    internal ChocolateyPackages(IChocolateyRunner runner, IInventory inventory, Func<string, bool> running)
    {
        this.runner = runner;
        this.inventory = inventory;
        this.running = running;
    }

    private static bool IsRunning(string name)
    {
        var matches = Process.GetProcessesByName(name);
        foreach (var process in matches) process.Dispose();
        return matches.Length > 0;
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void RequireFolder(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Contains(";") || source.Contains("\"") ||
            source.StartsWith(@"\\", StringComparison.Ordinal) || source.StartsWith("//", StringComparison.Ordinal) ||
            !Path.IsPathRooted(source) || !Same(Path.GetFullPath(source), source) || !Directory.Exists(source))
            throw new InvalidOperationException("Select a single approved local Chocolatey feed folder.");
    }

    public Task<List<PackageInfo>> ListAsync(string source, bool installed, string query, CancellationToken token) =>
        Task.Run(() => List(source, installed, query, token), token);

    private List<PackageInfo> List(string source, bool installed, string query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var args = new List<string> { installed ? "list" : "search" };
        if (!string.IsNullOrEmpty(query))
        {
            if (!Input.PackageId(query)) throw new ArgumentException("Expected an exact package ID.");
            args.Add(query);
            args.Add("--exact");
        }
        if (installed) args.Add("--pre");
        else
        {
            if (!Input.Source(source)) RequireFolder(source);
            else if (string.IsNullOrEmpty(query)) throw new ArgumentException("Online searches require a package ID.");
            args.Add("--source=" + source);
            args.Add("--all-versions");
        }
        args.Add("--limit-output");
        args.Add("--no-color");
        args.Add("--no-progress");
        var result = runner.Run(args.ToArray());
        token.ThrowIfCancellationRequested();
        if (result.ExitCode == 2 && string.IsNullOrWhiteSpace(result.Output)) return new();
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Chocolatey {args[0]} failed with code {result.ExitCode}. Check chocolatey.log.");

        var packages = new List<PackageInfo>();
        using var reader = new StringReader(result.Output);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('|');
            if (fields.Length != 2 || !Input.PackageId(fields[0]) || string.IsNullOrWhiteSpace(fields[1]) ||
                (!string.IsNullOrEmpty(query) && !Same(fields[0], query)))
                throw new InvalidDataException("Unexpected Chocolatey package list. Check chocolatey.log.");
            // A tracked prerelease is still managed. Never present it as an adoption.
            if (!installed && !Versions.Valid(fields[1])) continue;
            packages.Add(new PackageInfo { Id = fields[0], Version = fields[1], Source = installed ? "" : source });
        }
        if (!installed) packages.Sort((x, y) => Versions.Compare(y.Version, x.Version));
        return packages;
    }

    public Task ValidateAsync(AppChange change, string source, CancellationToken token) =>
        Task.Run(() => Validate(change, source, token), token);

    private AppInfo Current(AppChange change)
    {
        var before = change.Before;
        var current = inventory.Read().SingleOrDefault(a => !a.PerUser && Same(a.PackageId, before.PackageId));
        if (current == null || !Same(current.ProductId, before.ProductId) ||
            !Same(current.Architecture, before.Architecture) || !Same(current.Channel, before.Channel) ||
            !Same(current.Locale, before.Locale))
            throw new InvalidOperationException("The installed product variant could not be confirmed.");
        return current;
    }

    private PackageInfo TrackedPackage(AppInfo current, CancellationToken token)
    {
        // The upstream ID or the original variant can still own this application
        // after a mapping change. Query the whole local list, then match exact IDs.
        var installed = List("", true, "", token);
        if (Products.HasOtherOwner(current, installed))
            throw new InvalidOperationException("Another Chocolatey ID may manage this installation. Review the profile mapping.");
        return installed.SingleOrDefault(p => Same(p.Id, current.PackageId));
    }

    private void Validate(AppChange change, string source, CancellationToken token)
    {
        var target = change.Target;
        var before = change.Before;
        RequireFolder(source);
        if (before.PerUser || string.IsNullOrEmpty(before.Key) || !Input.PackageId(target.Id) ||
            Same(target.Id, "all") || !Same(target.Id, before.PackageId) || !Same(target.Source, source) ||
            !Products.SupportsVersion(before.ProductId, target.Version) || !Versions.Valid(before.Version) ||
            Versions.Compare(target.Version, before.Version) <= 0 ||
            !Same(target.FileName, $"{target.Id}.{target.Version}.nupkg"))
            throw new InvalidOperationException("Invalid application target. Select a newer approved package for this installation.");

        var file = FeedPackage.Read(Path.Combine(source, target.FileName));
        if (!Same(file.Id, target.Id) || !Versions.Same(file.Version, target.Version) || !Same(file.Hash, target.Hash))
            throw new InvalidDataException("The selected package changed after approval.");

        var current = Current(change);
        var managed = TrackedPackage(current, token);
        bool tracked = change.Action switch
        {
            PackageAction.Adopt => managed == null,
            PackageAction.Update => managed != null && Versions.Same(managed.Version, before.Version),
            _ => false
        };
        if (!tracked)
            throw new InvalidOperationException("Chocolatey tracking changed or disagrees with Windows. Review the installation.");

        if (!Same(current.Key, before.Key) || !Versions.Same(current.Version, before.Version) ||
            !Same(current.Installer, before.Installer) || !Same(current.Publisher, before.Publisher) ||
            current.Advanced != before.Advanced || current.LocalOnly != before.LocalOnly)
            throw new InvalidOperationException("Application inventory changed since approval.");
        token.ThrowIfCancellationRequested();
    }

    public Task<ItemResult> ApplyAsync(AppChange change, string source, Action<ProgressEvent> progress) =>
        Task.Run(() => Apply(change, source, progress));

    private ItemResult Apply(AppChange change, string source, Action<ProgressEvent> progress)
    {
        var target = change.Target;
        var before = change.Before;
        Validate(change, source, CancellationToken.None);
        var busy = Products.ProcessNames(before.ProductId).FirstOrDefault(running);
        if (busy != null) throw new InvalidOperationException($"Close {busy} before updating {before.Name}.");

        var args = new List<string>
        {
            "upgrade", target.Id, "--version=" + target.Version, "--source=" + source,
            change.Action == PackageAction.Adopt ? "--install-if-not-installed" : "--fail-on-not-installed",
            "--fail-on-unfound", "--ignore-remembered-arguments", "--require-checksums",
            "--use-package-exit-codes", "--stop-on-first-failure", "--execution-timeout=0",
            "--yes", "--limit-output", "--no-color", "--no-progress"
        };
        if (Same(before.Architecture, "x86")) args.Add("--x86");
        var result = new ItemResult { Id = target.Id, Name = before.Name, Version = target.Version };
        progress?.Invoke(new ProgressEvent { Stage = "Chocolatey", Message = $"{target.Id} {target.Version}" });
        try
        {
            int code = runner.Run(args.ToArray()).ExitCode;
            result.Code = code.ToString(CultureInfo.InvariantCulture);
            result.Restart = code is 3010 or 350 or 1604 or 1641;
            if (code != 0 && code != 3010)
            {
                result.RequiredReview = true;
                result.Message = code switch
                {
                    350 => "Chocolatey found a pending restart.",
                    1604 => "Installation suspended. Inspect the server before continuing.",
                    1641 => "The installer initiated a restart. Verify the server manually.",
                    _ => $"Chocolatey returned {code}. Check chocolatey.log before continuing."
                };
                return result;
            }

            progress?.Invoke(new ProgressEvent { Stage = "Verify", Message = $"Checking Chocolatey and Windows for {before.Name}" });
            var installed = Current(change);
            var package = TrackedPackage(installed, CancellationToken.None);
            if (package == null || !Versions.Same(package.Version, target.Version) ||
                !Versions.Same(installed.Version, target.Version))
                throw new InvalidOperationException("The installed version was not confirmed by both Chocolatey and Windows.");
            result.Success = true;
            result.Message = result.Restart ? "Version verified. Restart required." : "Version verified.";
        }
        catch (Exception ex)
        {
            result.RequiredReview = true;
            result.Message = $"Application outcome requires review. {ex.Message}";
        }
        return result;
    }
}
