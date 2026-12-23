using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal static class Dialogs
{
    private static Form Window(IWin32Window owner, string title, int width, int height)
    {
        var area = Screen.FromHandle(owner.Handle).WorkingArea;
        return new Form
        {
            Text = title, Font = new Font("Segoe UI", 9.5f),
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            BackColor = Ui.Canvas, ForeColor = Ui.Ink, MinimizeBox = false,
            Size = new Size(Math.Min(width, area.Width), Math.Min(height, area.Height)),
            Padding = new Padding(16)
        };
    }

    private static Control Footer(Form form, string accept, string dismiss = "Annulla")
    {
        var cancel = Ui.Button(accept == null ? "Chiudi" : dismiss, () => form.DialogResult = DialogResult.Cancel);
        form.CancelButton = cancel;
        var row = Ui.Row(cancel);
        row.FlowDirection = FlowDirection.RightToLeft;
        row.Padding = new Padding(0, 10, 0, 0);
        if (accept != null)
            row.Controls.Add(Ui.Button(accept, () => form.DialogResult = DialogResult.OK, true));
        return row;
    }

    public static bool Review(IWin32Window owner, string title, string details, string accept = null,
        string dismiss = "Annulla")
    {
        using var form = Window(owner, title, 800, 580);
        var document = Ui.Output(title);
        document.Text = Ui.Lines(details);
        document.Select(0, 0);
        form.Controls.Add(Ui.Layout(document, Ui.Row(Ui.Heading(title)), Footer(form, accept, dismiss)));
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static string Prompt(IWin32Window owner, string title, string label, string value = "")
    {
        using var form = Window(owner, title, 670, 205);
        var input = Ui.Entry(label, 590);
        input.Text = value;
        form.Controls.Add(Ui.Layout(Ui.Stack(Ui.Caption(label), input), null, Footer(form, "Continua")));
        return form.ShowDialog(owner) == DialogResult.OK ? input.Text.Trim() : null;
    }

    public static string Folder(IWin32Window owner, string purpose)
    {
        using var dialog = new FolderBrowserDialog { Description = purpose };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    public static string JsonFile(IWin32Window owner, string purpose, bool save = false)
    {
        using FileDialog dialog = save ? new SaveFileDialog() : new OpenFileDialog();
        dialog.Filter = "Documenti JSON|*.json";
        dialog.Title = purpose;
        dialog.RestoreDirectory = true;
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    public static bool EditProfile(IWin32Window owner, Settings settings)
    {
        using var form = Window(owner, "Impostazioni server", 680, 490);
        NumericUpDown Number(string name, int value) => new()
        {
            AccessibleName = name, Maximum = int.MaxValue, Minimum = int.MinValue, Value = value, Width = 80
        };
        var source = Ui.Entry("Origine Chocolatey facoltativa", 565);
        source.Text = settings.OnlineSource;
        var exclusions = Ui.Entry("Prodotti esclusi", 565);
        exclusions.Text = string.Join(", ", settings.Exclusions);
        var reserve = Number("Spazio minimo da lasciare libero", settings.ReserveGb);
        var hour = Number("Ora", settings.StartHour);
        var minute = Number("Minuti", settings.StartMinute);
        var duration = Number("Durata intervento", settings.WindowMinutes);
        var restart = Number("Minuti dall’inizio al riavvio", settings.RestartAfterMinutes);
        var grace = Number("Tolleranza di avvio", settings.GraceMinutes);
        var fields = Ui.Stack(Ui.Heading("Pacchetti"),
            Ui.Caption("Origine HTTPS per il catalogo Chocolatey (facoltativa)"), source,
            Ui.Caption("ID dei prodotti esclusi, separati da virgole"), exclusions,
            Ui.Heading("Valori predefiniti per gli interventi"),
            Ui.Row(Ui.Caption("Ora di inizio"), hour, Ui.Caption("Minuti"), minute, Ui.Caption("Riserva (GiB)"), reserve),
            Ui.Row(Ui.Caption("Durata (min)"), duration, Ui.Caption("Riavvio dopo (min)"), restart),
            Ui.Row(Ui.Caption("Ritardo di avvio consentito (min)"), grace));
        form.Controls.Add(Ui.Layout(fields, null, Footer(form, "Salva")));
        if (form.ShowDialog(owner) != DialogResult.OK) return false;
        settings.OnlineSource = source.Text.Trim();
        settings.Exclusions = exclusions.Text.Split(',').Select(s => s.Trim()).Where(s => s != "").ToList();
        settings.ReserveGb = (int)reserve.Value;
        settings.StartHour = (int)hour.Value;
        settings.StartMinute = (int)minute.Value;
        settings.WindowMinutes = (int)duration.Value;
        settings.RestartAfterMinutes = (int)restart.Value;
        settings.GraceMinutes = (int)grace.Value;
        return true;
    }

    public static BackupRequest Backup(IWin32Window owner, string host)
    {
        using var form = Window(owner, "Verifica backup Acronis", 630, 480);
        var tenant = Ui.Entry("ID tenant", 450);
        var age = new NumericUpDown { Minimum = 1, Maximum = 168, Value = 24, AccessibleName = "Età massima in ore" };
        var api = Ui.Entry("Nome host del data center", 450);
        var token = Ui.Entry("Token Bearer temporaneo", 450);
        token.UseSystemPasswordChar = true;
        string path = "";
        var load = Ui.Button("Importa risposta JSON", () =>
        {
            string choice = JsonFile(form, "Stato delle risorse Acronis");
            if (choice == null) return;
            path = choice;
            form.DialogResult = DialogResult.OK;
        });
        var fields = Ui.Stack(Ui.Heading("Stato del backup di " + host),
            Ui.Caption("ID o UUID del tenant, obbligatorio per API e JSON"), tenant,
            Ui.Row(Ui.Caption("Età massima del backup (ore)"), age),
            Ui.Caption("Nome host del data center"), api, Ui.Caption("Token temporaneo di sola lettura, senza il prefisso Bearer"), token,
            Ui.Caption("Per la verifica offline, importa la risposta completa in una sola pagina."), load);
        form.Controls.Add(Ui.Layout(fields, null, Footer(form, "Verifica tramite API")));
        if (form.ShowDialog(owner) != DialogResult.OK) return null;

        var request = new BackupRequest
        {
            Host = host, Tenant = tenant.Text.Trim(), MaxHours = (int)age.Value, JsonPath = path,
            ApiHost = path.Length > 0 ? "" : api.Text.Trim(),
            Token = path.Length > 0 ? "" : token.Text.Trim()
        };
        token.Clear();
        return request;
    }
}
