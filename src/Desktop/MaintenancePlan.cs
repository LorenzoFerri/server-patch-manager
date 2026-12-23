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
    private readonly Label summary = Ui.Caption("");
    private readonly Label roles = Ui.Caption("");
    private bool rolesVerified;
    private readonly Button authorize;
    private readonly CheckBox schedule = Ui.Check("Pianifica intervento");
    private readonly CheckBox restart = Ui.Check("Consenti un riavvio se necessario");
    private readonly CheckBox early = Ui.Check("Consenti il riavvio anticipato dopo l’installazione");
    private readonly DateTimePicker start = Picker("Inizio");
    private readonly DateTimePicker end = Picker("Fine");
    private readonly DateTimePicker reboot = Picker("Riavvio");
    private readonly CheckBox backup = Ui.Check("Ho verificato il backup e la possibilità di ripristinare il server.");
    private readonly CheckBox sql = Ui.Check("Autorizzo gli aggiornamenti SQL e il fermo dei database.");
    private readonly CheckBox advanced = Ui.Check("Approvo le modifiche avanzate alle applicazioni selezionate.");
    private readonly CheckBox rdp = Ui.Check("Consenti sessioni RDP disconnesse. Rischio di perdere dati non salvati.");
    private readonly CheckBox hv = Ui.Check("Autorizzo l’intervento su questo host Hyper-V.");
    private readonly CheckBox guests = Ui.Check("Accetto lo stato indicato delle VM per l’intervento senza riavvio.");
    private readonly CheckBox hvRestart = Ui.Check("Consenti il riavvio dell’host Hyper-V con tutte le VM spente e inattive.");
    private readonly CheckBox domain = Ui.Check("Autorizzo il riavvio del controller di dominio.");
    private readonly CheckBox single = Ui.Check("Accetto il fermo dell’unico controller di dominio.");
    private readonly CheckBox coordinate = Ui.Check("Coordina i riavvii dei controller con il blocco condiviso sul PDC.");

    public Control Content { get; }

    private static DateTimePicker Picker(string name) => new()
    {
        AccessibleName = name, ShowUpDown = true, Width = 185, Format = DateTimePickerFormat.Custom,
        CustomFormat = "yyyy-MM-dd HH:mm"
    };

    public MaintenancePlan(MainWindow window)
    {
        this.window = window;
        summary.AccessibleName = "Riepilogo aggiornamenti";
        summary.MaximumSize = new System.Drawing.Size(500, 0);
        roles.AccessibleName = "Ruoli del server";
        roles.MaximumSize = new System.Drawing.Size(500, 0);
        var approvals = Ui.Stack(
            counts, summary, Ui.Heading("Intervento in ora locale del server"), schedule,
            Ui.Row(Ui.Caption("Inizio"), start, Ui.Caption("Fine"), end),
            Ui.Row(restart, reboot), early,
            Ui.Heading("Autorizzazioni dell’operatore"), backup, sql, advanced,
            Ui.Heading("Autorizzazioni per questo server"), roles, rdp, hv, guests, hvRestart, domain, single, coordinate);
        authorize = window.Command("Verifica e autorizza…", () => Review(true), true);
        Content = Ui.Layout(approvals, null, Ui.Row(
            window.Command("Anteprima", () => Review(false)), authorize,
            Ui.Caption("Nessun riavvio automatico per gli interventi immediati.")));
        schedule.CheckedChanged += (_, _) => Toggle();
        restart.CheckedChanged += (_, _) => Toggle();
        hv.CheckedChanged += (_, _) => Toggle();
        domain.CheckedChanged += (_, _) => Toggle();
        window.Selection.Apps.ChecksChanged += Reset;
        window.Selection.Patches.ChecksChanged += Reset;
        Reset();
    }

    public void Configure(Settings profile, HostSnapshot host)
    {
        rolesVerified = host.Role is >= 2 and <= 5 && host.HyperV.HasValue;
        roles.Text = Italian.HostRoles(host) + (rolesVerified ? "" : ". Verifica i dati nella pagina Server.");
        roles.ForeColor = rolesVerified ? Ui.Muted : Ui.Warning;
        rdp.Visible = host.Role == 3 && host.HyperV == false;
        hv.Visible = guests.Visible = hvRestart.Visible = host.HyperV == true;
        domain.Visible = host.Role is 4 or 5;
        single.Visible = host.Role is 4 or 5 && host.DomainControllers == 1;
        coordinate.Visible = host.Role is 4 or 5 && host.DomainControllers > 1;
        start.Value = Timing.NextStart(profile, DateTime.Now);
        reboot.Value = start.Value.AddMinutes(profile.RestartAfterMinutes);
        end.Value = start.Value.AddMinutes(profile.WindowMinutes);
        schedule.Checked = false;
        Reset();
    }

    public void ShowScanSummary()
    {
        summary.Text = window.Selection.ScanSummary;
        summary.ForeColor = window.Selection.Incomplete ? Ui.Warning : Ui.Muted;
        summary.Visible = summary.Text.Length != 0;
    }

    private void Reset()
    {
        foreach (var flag in new[] { backup, sql, advanced, restart, hv, guests, hvRestart, domain, single, coordinate, early, rdp })
            flag.Checked = false;
        var apps = window.Selection.Apps.Selected;
        var patches = window.Selection.Patches.Selected;
        if (apps.Any(r => r.Offer.IsInstall)) schedule.Checked = false;
        authorize.Enabled = rolesVerified && patches.Count + apps.Count > 0;
        counts.Text = $"Selezione    Windows Update {patches.Count}    /    Applicazioni {apps.Count}";
        sql.Visible = patches.Any(p => p.Sql);
        advanced.Visible = apps.Any(r => r.App.Advanced);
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
            Dialogs.Review(window, "Anteprima intervento", Summary.Session(preview));
            return;
        }
        var licenses = draft.Updates.Where(p => !string.IsNullOrEmpty(p.License)).GroupBy(p => p.LicenseHash).ToList();
        foreach (var license in licenses)
        {
            string appliesTo = string.Join("\n", license.Select(p => p.Title));
            if (!Dialogs.Review(window, "Condizioni di licenza di Windows", appliesTo + "\n\n" + license.First().License,
                "Accetta per gli aggiornamenti selezionati")) return;
        }
        draft.LicenseApproved = licenses.Count > 0;
        var approved = await window.Service.PreviewAsync(draft);
        string action = approved.Deferred ? "Pianifica intervento" : "Installa ora senza riavviare";
        if (!Dialogs.Review(window, "Autorizza le modifiche a questo server", Summary.Session(approved), action)) return;
        var submitted = await window.Service.SubmitAsync(approved);
        window.Selection.Clear();
        await window.Sessions.Open(submitted.Id);
    }
}
