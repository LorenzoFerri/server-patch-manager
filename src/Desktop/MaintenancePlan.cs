using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class MaintenancePlan
{
    private readonly MainWindow window;
    private readonly Label counts = Ui.Heading("");
    private readonly CheckBox schedule = Ui.Check("Schedule this maintenance");
    private readonly CheckBox restart = Ui.Check("Permit one restart if required");
    private readonly CheckBox early = Ui.Check("Allow an earlier restart after installation");
    private readonly DateTimePicker start = Picker("Start");
    private readonly DateTimePicker end = Picker("End");
    private readonly DateTimePicker reboot = Picker("Restart");
    private readonly CheckBox backup = Ui.Check("I verified backup availability and recovery for this server.");
    private readonly CheckBox sql = Ui.Check("Allow SQL updates and database downtime.");
    private readonly CheckBox advanced = Ui.Check("Approve the selected advanced application changes.");
    private readonly CheckBox adoption = Ui.Check("Adopt selected existing installations into Chocolatey.");
    private readonly CheckBox missing = Ui.Check("Continue without all previous installer versions.");
    private readonly CheckBox rdp = Ui.Check("Allow disconnected RDP sessions. Unsaved work may be lost.");
    private readonly CheckBox hv = Ui.Check("Allow maintenance on this Hyper-V host.");
    private readonly CheckBox guests = Ui.Check("Accept the listed guest states for maintenance without a restart.");
    private readonly CheckBox hvRestart = Ui.Check("Allow a Hyper-V host restart when all guests are safely off.");
    private readonly CheckBox domain = Ui.Check("Approve a domain controller restart.");
    private readonly CheckBox single = Ui.Check("Accept downtime on the only domain controller.");
    private readonly CheckBox coordinate = Ui.Check("Coordinate domain controller restarts with the shared PDC lock.");

    public Control Content { get; }

    private static DateTimePicker Picker(string name) => new()
    {
        AccessibleName = name, ShowUpDown = true, Width = 185, Format = DateTimePickerFormat.Custom,
        CustomFormat = "yyyy-MM-dd HH:mm"
    };

    public MaintenancePlan(MainWindow window)
    {
        this.window = window;
        var approvals = Ui.Stack(
            counts, Ui.Heading("Window in server local time"), schedule,
            Ui.Row(Ui.Caption("Start"), start, Ui.Caption("End"), end),
            Ui.Row(restart, reboot), early,
            Ui.Heading("Operator approvals"), backup, sql, advanced, adoption, missing,
            Ui.Heading("Host-specific permissions"), rdp, hv, guests, hvRestart, domain, single, coordinate);
        Content = Ui.Layout(approvals, null, Ui.Row(
            window.Command("Preview only", () => Review(false)),
            window.Command("Review and authorize…", () => Review(true), true),
            Ui.Caption("Immediate maintenance never requests a restart.")));
        schedule.CheckedChanged += (_, _) => Toggle();
        restart.CheckedChanged += (_, _) => Toggle();
        hv.CheckedChanged += (_, _) => Toggle();
        domain.CheckedChanged += (_, _) => Toggle();
        window.Selection.Apps.ChecksChanged += Reset;
        window.Selection.Patches.ChecksChanged += Reset;
        Reset();
    }

    public void Configure(Settings profile)
    {
        start.Value = Timing.NextStart(profile, DateTime.Now);
        reboot.Value = start.Value.AddMinutes(profile.RestartAfterMinutes);
        end.Value = start.Value.AddMinutes(profile.WindowMinutes);
        schedule.Checked = false;
        Reset();
    }

    private void Reset()
    {
        foreach (var flag in new[] { backup, sql, advanced, adoption, missing, restart, hv, guests, hvRestart, domain, single, coordinate, early, rdp })
            flag.Checked = false;
        counts.Text = $"Applications    {window.Selection.Apps.Selected.Count}     /     Windows updates    {window.Selection.Patches.Selected.Count}";
        Toggle();
    }

    private void Toggle()
    {
        start.Enabled = end.Enabled = restart.Enabled = schedule.Checked;
        if (!schedule.Checked) restart.Checked = false;
        reboot.Enabled = early.Enabled = rdp.Enabled = domain.Enabled = restart.Checked;
        hvRestart.Enabled = hv.Checked && restart.Checked;
        guests.Enabled = hv.Checked && !restart.Checked;
        single.Enabled = coordinate.Enabled = domain.Checked;
        foreach (var option in new[] { early, rdp, domain, guests, hvRestart, single, coordinate })
            if (!option.Enabled) option.Checked = false;
    }

    private static long Utc(DateTimePicker picker) =>
        Timing.UtcTicks(picker.Value.Date.AddHours(picker.Value.Hour).AddMinutes(picker.Value.Minute));

    private async Task Review(bool authorize)
    {
        var draft = new Job
        {
            Apps = window.Selection.Apps.Selected.Select(row => row.Offer).ToList(),
            Updates = window.Selection.Patches.Selected.ToList(),
            Deferred = schedule.Checked,
            StartUtc = schedule.Checked ? Utc(start) : 0,
            EndUtc = schedule.Checked ? Utc(end) : 0,
            RestartUtc = restart.Checked ? Utc(reboot) : 0,
            EarlyRestart = early.Checked,
            BackupConfirmed = backup.Checked,
            SqlApproved = sql.Checked,
            AdvancedApproved = advanced.Checked,
            AllowAdoption = adoption.Checked,
            AllowMissing = missing.Checked,
            AllowDisconnected = rdp.Checked,
            AllowHyperV = hv.Checked,
            AllowRunningGuests = guests.Checked,
            AllowHyperVRestart = hvRestart.Checked,
            AllowDomainRestart = domain.Checked,
            AllowSingleDomain = single.Checked,
            CoordinateDomain = coordinate.Checked
        };
        if (!authorize)
        {
            var preview = await window.Service.InspectPlanAsync(draft);
            Dialogs.Review(window, "Maintenance preview", Summary.Session(preview));
            return;
        }
        var licenses = draft.Updates.Where(p => !string.IsNullOrEmpty(p.License)).GroupBy(p => p.LicenseHash).ToList();
        foreach (var license in licenses)
        {
            string appliesTo = string.Join("\n", license.Select(p => p.Title));
            if (!Dialogs.Review(window, "Windows license terms", appliesTo + "\n\n" + license.First().License,
                "Accept for selected updates")) return;
        }
        draft.LicenseApproved = licenses.Count > 0;
        var approved = await window.Service.PreviewAsync(draft);
        string action = approved.Deferred ? "Schedule maintenance" : "Install now without restart";
        if (!Dialogs.Review(window, "Authorize changes to this server", Summary.Session(approved), action)) return;
        var submitted = await window.Service.SubmitAsync(approved);
        window.Selection.Clear();
        await window.Sessions.Open(submitted.Id);
    }
}
