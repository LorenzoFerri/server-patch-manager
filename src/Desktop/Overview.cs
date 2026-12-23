using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class Overview
{
    private readonly MainWindow window;
    private readonly Label hostName = Ui.Heading("");
    private readonly Label alerts = Ui.Caption("");
    private readonly Button pending;
    private string pendingId;
    private readonly ItemTable<Fact> facts = new("Machine inventory");
    private HostSnapshot host;
    private sealed class Fact
    {
        public string Name { get; }
        public string Value { get; }
        public Fact(string name, object value)
        {
            Name = name;
            Value = value switch
            {
                true => "Yes",
                false => "No",
                -1 => "Unknown",
                _ => Convert.ToString(value)
            };
        }
    }

    public Control Content { get; }
    public bool Loaded => host != null;

    public Overview(MainWindow window)
    {
        this.window = window;
        var commands = Ui.Row(
            window.Command("Refresh server", Refresh, true),
            window.Command("Check Acronis", Backup, cancellable: true),
            window.Command("Generate audit", async () => await window.Sessions.Open((await window.Service.AuditAsync()).Id)),
            window.Command("Settings", Edit),
            window.Command("Import profile", Import),
            window.Command("Export profile", Export));
        facts.Column("Property", 180, f => f.Name).Column("Value", 520, f => f.Value);
        facts.Activated += () => Dialogs.Review(window, facts.Current.Name, facts.Current.Value);
        alerts.MaximumSize = new System.Drawing.Size(570, 0);
        hostName.Margin = new Padding(0, 5, 14, 8);
        pending = window.Command("View unfinished maintenance", () => window.Sessions.Open(pendingId));
        pending.Visible = false;
        pending.ForeColor = Ui.Warning;
        var hostBar = Ui.Row(hostName, alerts, pending);
        Content = Ui.Layout(Ui.Layout(facts, hostBar), commands);
    }

    public async Task Refresh()
    {
        host = await window.Service.InspectAsync();
        var settings = await window.Service.SettingsAsync();
        window.Text = $"{host.Host}  |  Server Patch Manager";
        hostName.Text = host.Host;
        alerts.ForeColor = host.Issues.Count == 0 ? Ui.Muted : Ui.Warning;
        alerts.Text = host.Issues.Count == 0 ? "Inventory loaded. Double-click any row for details."
            : $"Checks needing attention    {host.Issues.Count}";
        var rows = new List<Fact>();
        rows.AddRange(host.Issues.Select(s => new Fact("Attention", s)));
        rows.AddRange(host.Notes.Select(s => new Fact("Note", s)));
        rows.AddRange(new Fact[]
        {
            new("Operating system", $"{host.OS}  /  build {host.Build}"),
            new("Machine role", host.Role switch
            {
                0 or 1 => "Workstation",
                2 => "Standalone server",
                3 => "Member server",
                4 or 5 => "Domain controller",
                _ => $"Unknown ({host.Role})"
            }),
            new("Cluster", host.Cluster), new("Hyper-V", host.HyperV),
            new("System volume", $"{host.FreeBytes / 1073741824d:N1} GiB free   /   {settings.ReserveGb} GiB requested reserve"),
            new("Boot identity", host.BootId), new("Time zone", host.Zone), new("Update source", host.Source),
            new("Application upgrades", string.IsNullOrEmpty(host.ApplicationIssue)
                ? "Check archive to verify Chocolatey and installed versions." : host.ApplicationIssue),
            new("Restart pending", host.PendingRestart), new("Forced restart policy", host.ForcedRestart),
            new("Installer busy", host.Busy), new("Active sessions", host.ActiveSessions),
            new("Disconnected RDP", host.DisconnectedRdp), new("Open SMB files", host.OpenFiles),
            new("Running services", string.Join(", ", host.RunningServices)), new("Shares", string.Join(", ", host.Shares)),
            new("Package archive", settings.CachePath.Length == 0 ? "Default machine storage" : settings.CachePath),
            new("Online source", settings.OnlineSource.Length == 0 ? "Disabled" : settings.OnlineSource),
            new("Profile exclusions", string.Join(", ", settings.Exclusions))
        });
        if (host.Role is 4 or 5) rows.AddRange(new Fact[]
        {
            new("Domain", host.Domain), new("Domain healthy", host.DomainHealthy),
            new("Controllers", host.DomainControllers), new("PDC", host.Pdc), new("Partner", host.Partner)
        });
        rows.AddRange(host.Guests.Select(g => new Fact(g.Name, Summary.Guest(g))));
        facts.LoadRows(rows);
        window.Configure(settings);
        await LoadNotice();
    }

    public async Task LoadNotice()
    {
        var unfinished = (await window.Service.HistoryAsync()).Where(job => Safety.Active(job.Phase)).ToList();
        if (window.IsDisposed) return;
        pendingId = unfinished.FirstOrDefault()?.Id;
        pending.Visible = pendingId != null;
        pending.Text = $"View unfinished maintenance ({unfinished.Count})";
    }

    private async Task Backup()
    {
        var request = Dialogs.Backup(window, host?.Host ?? "");
        if (request == null) return;
        try
        {
            var report = await window.Service.CheckBackupAsync(request, window.Token);
            Dialogs.Review(window, report.Healthy ? "Recent backup reported" : "Backup needs attention", report.Summary);
        }
        finally { request.Token = ""; }
    }

    private async Task Import()
    {
        string file = Dialogs.JsonFile(window, "Import settings");
        if (file == null || !Dialogs.Review(window, "Replace the current profile?",
            $"Review the maintenance defaults, package mappings, tracking IDs and exclusions in {Path.GetFileName(file)}. " +
            "This server keeps its current archive, online source and version policies.",
            "Import profile")) return;
        await window.Service.ImportSettingsAsync(file);
        await Refresh();
    }

    private async Task Export()
    {
        string file = Dialogs.JsonFile(window, "Export settings", true);
        if (file != null) await window.Service.ExportSettingsAsync(file);
    }

    private async Task Edit()
    {
        var settings = await window.Service.SettingsAsync();
        if (!Dialogs.EditProfile(window, settings)) return;
        await window.Service.SaveSettingsAsync(settings);
        await Refresh();
    }
}
