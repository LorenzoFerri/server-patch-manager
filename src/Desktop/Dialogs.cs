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

    private static Control Footer(Form form, string accept, Action<Form> submit = null)
    {
        var cancel = Ui.Button(accept == null ? "Close" : "Cancel", () => form.DialogResult = DialogResult.Cancel);
        form.CancelButton = cancel;
        var row = Ui.Row(cancel);
        row.FlowDirection = FlowDirection.RightToLeft;
        row.Padding = new Padding(0, 10, 0, 0);
        if (accept != null)
        {
            row.Controls.Add(Ui.Button(accept, () =>
            {
                if (submit == null) form.DialogResult = DialogResult.OK;
                else submit(form);
            }, true));
        }
        return row;
    }

    public static bool Review(IWin32Window owner, string title, string details, string accept = null)
    {
        using var form = Window(owner, title, 800, 580);
        var document = Ui.Output(title);
        document.Text = Ui.Lines(details);
        document.Select(0, 0);
        form.Controls.Add(Ui.Layout(document, Ui.Row(Ui.Heading(title)), Footer(form, accept)));
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static string Prompt(IWin32Window owner, string title, string label, string value = "")
    {
        using var form = Window(owner, title, 670, 205);
        var input = Ui.Entry(label, 590);
        input.Text = value;
        form.Controls.Add(Ui.Layout(Ui.Stack(Ui.Caption(label), input), null, Footer(form, "Continue")));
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
        dialog.Filter = "JSON documents|*.json";
        dialog.Title = purpose;
        dialog.RestoreDirectory = true;
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    public static bool EditProfile(IWin32Window owner, Settings settings)
    {
        using var form = Window(owner, "Server settings", 680, 490);
        NumericUpDown Number(string name, int value) => new()
        {
            AccessibleName = name, Maximum = int.MaxValue, Minimum = int.MinValue, Value = value, Width = 80
        };
        var source = Ui.Entry("Approved HTTPS package source", 565);
        source.Text = settings.OnlineSource;
        var exclusions = Ui.Entry("Excluded products", 565);
        exclusions.Text = string.Join(", ", settings.Exclusions);
        var reserve = Number("Minimum disk reserve", settings.ReserveGb);
        var hour = Number("Hour", settings.StartHour);
        var minute = Number("Minute", settings.StartMinute);
        var duration = Number("Window length", settings.WindowMinutes);
        var restart = Number("Restart offset", settings.RestartAfterMinutes);
        var grace = Number("Start tolerance", settings.GraceMinutes);
        var fields = Ui.Stack(Ui.Heading("Packages"),
            Ui.Caption("Approved HTTPS source for online discovery. Leave blank for local use only."), source,
            Ui.Caption("Excluded product IDs, separated by commas"), exclusions,
            Ui.Heading("Maintenance defaults"),
            Ui.Row(Ui.Caption("Start hour"), hour, Ui.Caption("Minute"), minute, Ui.Caption("Reserve in GiB"), reserve),
            Ui.Row(Ui.Caption("Window in minutes"), duration, Ui.Caption("Restart offset in minutes"), restart),
            Ui.Row(Ui.Caption("Start tolerance in minutes"), grace));
        form.Controls.Add(Ui.Layout(fields, null, Footer(form, "Save settings")));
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
        using var form = Window(owner, "Check Acronis backup", 630, 480);
        var tenant = Ui.Entry("Tenant ID", 450);
        var age = new NumericUpDown { Minimum = 1, Maximum = 168, Value = 24, AccessibleName = "Maximum age in hours" };
        var api = Ui.Entry("Data center host", 450);
        var token = Ui.Entry("Temporary bearer token", 450);
        token.UseSystemPasswordChar = true;
        string path = "";
        var load = Ui.Button("Import response JSON", () =>
        {
            string choice = JsonFile(form, "Acronis resource status");
            if (choice == null) return;
            path = choice;
            form.DialogResult = DialogResult.OK;
        });
        var fields = Ui.Stack(Ui.Heading("Backup status for " + host),
            Ui.Caption("Tenant ID or UUID, required for both API and JSON"), tenant,
            Ui.Row(Ui.Caption("Maximum backup age in hours"), age),
            Ui.Caption("Data center host"), api, Ui.Caption("Temporary read-only token without the Bearer prefix"), token,
            Ui.Caption("For offline checks, select a complete single-page resource response."), load);
        form.Controls.Add(Ui.Layout(fields, null, Footer(form, "Check via API")));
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
