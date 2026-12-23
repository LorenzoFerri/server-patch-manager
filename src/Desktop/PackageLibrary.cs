using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class PackageLibrary
{
    private readonly MainWindow window;
    private readonly ItemTable<PackageInfo> packages = new("Approved package archive");
    private readonly ItemTable<PackageInfo> matches = new("Versions found online", _ => true);
    private readonly ItemTable<AppInfo> profiles = new("Supported package profiles", a => !a.LocalOnly);
    private readonly TextBox exact = Ui.Entry("Exact Chocolatey package ID");
    private readonly Label location = Ui.Caption("");
    public Control Archive { get; }
    public Control Catalog { get; }

    public PackageLibrary(MainWindow window)
    {
        this.window = window;
        packages.Column("Package ID", 170, p => p.Id).Column("Version", 90, p => p.Version, version: true)
            .Column("Bytes", 85, p => p.Size).Column("SHA-256", 245, p => p.Hash).Column("File", 140, p => p.FileName);
        packages.Activated += PackageDetails;
        location.MaximumSize = new System.Drawing.Size(570, 0);
        Archive = Ui.Layout(Ui.Layout(packages, Ui.Row(location)), Ui.Row(
            window.Command("Verify archive", async () => Show("Archive verification", await VerifyCurrent()), true, true),
            window.Command("Inspect folder", Inspect, cancellable: true),
            window.Command("Import packages", Import, cancellable: true),
            window.Command("Export archive", Export, cancellable: true),
            window.Command("Prune old versions", Prune, cancellable: true),
            window.Command("Change drive", ChangeVolume),
            Ui.Button("Details", PackageDetails)));

        profiles.Column("Product", 125, p => p.Name).Column("Arch", 58, p => p.Architecture)
            .Column("Format", 70, p => p.Installer).Column("Language", 74, p => p.Locale)
            .Column("Approved ID", 195, p => p.PackageId).Column("Upstream ID", 115, p => p.UpstreamId)
            .Column("Scope", 92, p => p.LocalOnly ? "Local only" : p.Advanced ? "Advanced" : "Standard");
        matches.Column("Package ID", 145, p => p.Id).Column("Version", 105, p => p.Version, version: true)
            .Column("Source", 245, p => p.Source).Column("Notes", 125, p => p.Notes);

        var split = new SplitContainer { Orientation = Orientation.Horizontal, Height = 480, SplitterDistance = 222, SplitterWidth = 7 };
        split.Panel1.Controls.Add(Ui.Layout(profiles, Ui.Row(
            window.Command("Find checked IDs", () => Search(false), true, true),
            window.Command("Find upstream IDs", () => Search(true), cancellable: true),
            Ui.Button("Clear all", profiles.UncheckAll),
            window.Command("Map approved ID", Mapping))));
        split.Panel2.Controls.Add(Ui.Layout(matches, Ui.Row(Ui.Caption("Package ID"), exact,
            window.Command("Find exact ID", () => Lookup(new[] { exact.Text.Trim() }), cancellable: true),
            window.Command("Collect checked versions", Collect, true, true))));
        Catalog = split;
    }

    private void PackageDetails()
    {
        if (packages.Current is PackageInfo p) Dialogs.Review(window, p.Id,
            $"{p.FileName}    {p.Size:N0} bytes\n{p.Source}\nSHA-256    {p.Hash}\n{p.Notes}");
    }

    private Task<FeedSnapshot> Execute(FeedRequest request) =>
        window.Service.FeedAsync(request, window.Progress, window.Token);

    private static string Describe(FeedSnapshot snapshot) =>
        $"{snapshot.Message}\n{snapshot.Path}\nSHA-256 of SHA256SUMS\n{snapshot.Hash}\n\n" +
        string.Join("\n", snapshot.Packages.Select(p => $"{p.Id}    {p.Version}    {p.Size:N0} bytes"));

    private void Show(string title, FeedSnapshot snapshot) => Dialogs.Review(window, title, Describe(snapshot));

    private void Display(FeedSnapshot snapshot)
    {
        location.Text = snapshot.Path.Length == 0 ? snapshot.Message : snapshot.Path;
        packages.LoadRows(snapshot.Packages);
    }

    private async Task<FeedSnapshot> VerifyCurrent()
    {
        var current = await Execute(new FeedRequest { Action = FeedAction.Verify });
        Display(current);
        return current;
    }

    public async Task Verify() => await VerifyCurrent();

    private async Task Inspect()
    {
        string path = Dialogs.Folder(window, "Inspect a folder of self-contained Chocolatey packages");
        if (path != null) Show("Package folder", await Execute(new FeedRequest { Action = FeedAction.InspectFolder, Path = path }));
    }

    private async Task Import()
    {
        string path = Dialogs.Folder(window, "Select the package directory supplied by your administrator");
        if (path == null) return;
        string sha = Dialogs.Prompt(window, "Verify origin", "SHA-256 of SHA256SUMS received through a trusted channel");
        if (string.IsNullOrEmpty(sha)) return;
        var incoming = await Execute(new FeedRequest { Action = FeedAction.InspectFolder, Path = path });
        await Change(new FeedRequest { Action = FeedAction.Import, Path = path, Hash = sha }, "Import packages",
            $"Only approve reviewed, self-contained packages. Scripts may run as SYSTEM.\n\n{Describe(incoming)}");
    }

    private async Task Export()
    {
        string path = Dialogs.Folder(window, "Choose a destination for the portable package archive");
        if (path != null) Show("Exported archive", await Execute(new FeedRequest { Action = FeedAction.Export, Path = path }));
    }

    private Task Prune() => Change(new FeedRequest { Action = FeedAction.Prune }, "Prune archive",
        "Remove obsolete copies. The two newest versions, installed versions, confirmed versions and dependencies are retained. " +
        "Export packages needed on other servers first.");

    private async Task ChangeVolume()
    {
        var root = Dialogs.Prompt(window, "Archive location", @"Drive root such as D:\. Leave empty for the default machine storage.");
        if (root == null) return;
        await Change(new FeedRequest { Action = FeedAction.ChangeVolume, Path = root }, "Change drive",
            $"Use {(root == "" ? "default storage" : root)} for future packages. Existing packages remain on the previous drive.");
    }

    private async Task Change(FeedRequest request, string title, string message)
    {
        if (!Dialogs.Review(window, title, message, title)) return;
        request.Confirmed = true;
        var snapshot = await Execute(request);
        window.Selection.Apps.LoadRows(Array.Empty<AppRow>());
        Display(snapshot);
        Show(title, snapshot);
    }

    public async Task RefreshCatalog()
    {
        profiles.LoadRows(await window.Service.CatalogAsync());
        matches.LoadRows(Array.Empty<PackageInfo>());
    }

    private async Task Mapping()
    {
        var variant = profiles.RequireRow();
        string id = Dialogs.Prompt(window, "Approve a package mapping",
            $"Package ID for {variant.Key}. Leave blank to remove this mapping.", variant.PackageId);
        if (id == null) return;
        if (!Dialogs.Review(window, "Confirm variant mapping",
            $"{variant.Key} → {(id == "" ? "default" : id)}\nVerify package architecture, language, channel and unattended installation behavior.",
            "Save mapping")) return;
        var settings = await window.Service.SettingsAsync();
        string key = settings.Mappings.Keys.SingleOrDefault(k => string.Equals(k, variant.Key, StringComparison.OrdinalIgnoreCase)) ?? variant.Key;
        if (id == "") settings.Mappings.Remove(key);
        else settings.Mappings[key] = id;
        await window.Service.SaveSettingsAsync(settings);
        window.Configure(settings);
        await RefreshCatalog();
    }

    private Task Search(bool upstream)
    {
        if (profiles.Selected.Count == 0) throw new InvalidOperationException("Check at least one catalog entry.");
        return Lookup(profiles.Selected.Select(p => upstream ? p.UpstreamId : p.PackageId));
    }

    private async Task Lookup(IEnumerable<string> ids)
    {
        matches.LoadRows(Array.Empty<PackageInfo>());
        var found = new List<PackageInfo>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            found.AddRange(await window.Service.SearchAsync(id, window.Token));
        matches.LoadRows(found);
    }

    private async Task Collect()
    {
        var selected = matches.Selected.ToList();
        if (selected.Count == 0) throw new InvalidOperationException("Check the package versions to collect.");
        var source = (await window.Service.SettingsAsync()).OnlineSource;
        await Change(new FeedRequest { Action = FeedAction.Collect, Packages = selected, Source = source }, "Collect packages",
            $"Chocolatey Package Internalizer requires Business or MSP. Review all package scripts before deployment as SYSTEM.\n" +
            $"Map each collected ID to its exact product variant before checking the archive for updates.\n" +
            $"Source    {source}\n\n" + string.Join("\n", selected.Select(p => p.Id + "    " + p.Version)));
    }
}
