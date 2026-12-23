using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Inventory
{
    private readonly MainWindow window;
    private readonly ItemTable<UpdateEvent> events = new("Windows Update history");
    public ItemTable<AppRow> Apps { get; } = new("Application inventory", r => r.Offer != null);
    public ItemTable<Patch> Patches { get; } = new("Windows Update offers", p => p.Allowed);
    public Control Windows { get; }
    public Control Applications { get; }
    public Control Diagnostics { get; }

    public Inventory(MainWindow window)
    {
        this.window = window;
        Patches.Column("KB", 85, p => p.Kb).Column("Update", 330, p => p.Title)
            .Column("Category", 110, p => p.Category).Column("Selection", 160, p => p.Reason)
            .Column("Revision", 75, p => p.Revision);
        Patches.Activated += PatchDetail;
        Windows = Ui.Layout(Patches, Ui.Row(
            window.Command("Scan Windows", Scan, true),
            Ui.Button("Select visible non-SQL", () => Patches.CheckVisible(p => !p.Sql)),
            Ui.Button("Clear all", Patches.UncheckAll), Ui.Button("Details and terms", PatchDetail),
            Ui.Button("Review plan", () => window.ShowPage(Page.Plan))));

        Apps.Column("Application", 185, r => r.App.Name).Column("Installed", 92, r => r.App.Version, version: true)
            .Column("Available", 92, r => r.Available, version: true).Column("Arch", 60, r => r.App.Architecture)
            .Column("Status", 190, r => r.Status).Column("Publisher", 125, r => r.App.Publisher)
            .Column("Confirmed", 92, r => r.Good, version: true).Column("Tracking", 100, r => r.Association);
        Apps.Activated += AppDetail;
        Applications = Ui.Layout(Apps, Ui.Row(
            window.Command("Check archive", Local, true, true),
            window.Command("Check online", () => Discover(true), cancellable: true),
            Ui.Button("Select visible standard updates",
                () => Apps.CheckVisible(r => !r.App.Advanced && r.Offer.Action == PackageAction.Update)),
            Ui.Button("Clear all", Apps.UncheckAll), Ui.Button("Details", AppDetail),
            Ui.Button("Review plan", () => window.ShowPage(Page.Plan))),
            Ui.Row(window.Command("Confirm version", () => Rule(RuleAction.Confirm)),
                window.Command("Suspend version", () => Rule(RuleAction.Suspend)),
                window.Command("Resume offers", () => Rule(RuleAction.Resume)),
                window.Command("Track ID", Associate)));

        events.Column("Local time", 145, e => Summary.When(e.Utc)).Column("Update", 285, e => e.Title)
            .Column("Operation", 100, e => e.Operation).Column("Result", 110, e => e.Result)
            .Column("Later success", 145, e => Summary.When(e.LaterSuccessUtc))
            .Column("Code", 95, e => e.Code).Column("Client", 140, e => e.Client);
        events.Activated += () => _ = window.Run("Event details", EventDetail);
        var hideDefinitions = Ui.Check("Hide Defender updates (KB2267602, KB4052623)");
        var history = new List<UpdateEvent>();
        void DisplayHistory() => events.LoadRows(history.Where(e => !hideDefinitions.Checked || !e.DefinitionUpdate));
        hideDefinitions.CheckedChanged += (_, _) => DisplayHistory();
        Diagnostics = Ui.Layout(events, Ui.Row(
            window.Command("Read update history", async () =>
            {
                history = await window.Service.UpdateHistoryAsync();
                DisplayHistory();
            }, true),
            window.Command("Event details", EventDetail),
            window.Command("Diagnose restart", async () => Dialogs.Review(window, "Restart diagnostics",
                string.Join(Environment.NewLine, await window.Service.DiagnoseAsync()))), hideDefinitions));
    }

    public void Clear()
    {
        Apps.LoadRows(Array.Empty<AppRow>());
        Patches.LoadRows(Array.Empty<Patch>());
    }

    private async Task Scan()
    {
        Patches.LoadRows(Array.Empty<Patch>());
        Patches.LoadRows(await window.Service.ScanAsync());
    }

    private Task Local() => Discover(false);

    private async Task Discover(bool online)
    {
        Apps.LoadRows(Array.Empty<AppRow>());
        Apps.LoadRows(await window.Service.AppsAsync(online, window.Progress, window.Token));
    }

    private async Task Rule(RuleAction action)
    {
        var app = Apps.RequireRow().App;
        if (!Dialogs.Review(window, $"{action} · {app.Name}",
            $"Change the policy for {app.PackageId} on this server.\r\nInstalled version {app.Version}", action.ToString())) return;
        await window.Service.SetPolicyAsync(app, action);
        await Local();
    }

    private async Task Associate()
    {
        var row = Apps.RequireRow();
        string id = Dialogs.Prompt(window, $"Track {row.App.Name}",
            "Chocolatey ID for monitoring only. Leave empty to remove the association.", row.Association);
        if (id == null) return;
        await window.Service.AssociateAsync(row.App, id);
        await Local();
    }

    private void AppDetail()
    {
        var row = Apps.Current;
        if (row == null) return;
        var a = row.App;
        Dialogs.Review(window, a.Name,
            $"{a.Publisher}    {a.Version}    {a.Architecture}    {a.Locale}    {a.Channel}    {a.Installer}\n" +
            $"Scope    {(a.PerUser ? "Current user" : "Machine")}\nProduct    {a.ProductId}\n" +
            $"Package    {a.PackageId}\nUpstream    {a.UpstreamId}\nTracked ID    {row.Association}\n" +
            $"Advanced    {a.Advanced}\nLocal only    {a.LocalOnly}\n{a.Note}\n{row.Status}\n" +
            (row.Offer == null ? "" : Summary.Change(row.Offer)));
    }

    private void PatchDetail()
    {
        var p = Patches.Current;
        if (p == null) return;
        Dialogs.Review(window, p.Kb + "  " + p.Title, $"{Summary.Patch(p)}\n{p.Reason}\n\n{p.License}");
    }

    private async Task EventDetail()
    {
        var item = events.RequireRow();
        Dialogs.Review(window, item.Title, await window.Service.ExplainAsync(item));
    }
}
