using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class SoftwareArchive
{
    private const string ZipFilter = "Archivio delle applicazioni (*.zip)|*.zip";
    private readonly MainWindow window;
    private readonly ItemTable<ArchiveRow> table = new("Archivio delle applicazioni", row => row.CanDownload);
    private readonly TextBox result = Ui.Output("Esito operazione archivio");
    private readonly Button refreshAll, export;
    private string[] archived = Array.Empty<string>();
    public Control Content { get; }

    public SoftwareArchive(MainWindow window)
    {
        this.window = window;
        table.Column("Applicazione", 180, row => row.App.Name)
            .Column("Arch.", 65, row => row.App.Architecture)
            .Column("Formato", 78, row => row.App.Installer.ToUpperInvariant())
            .Column("Lingua", 75, row => row.App.Locale)
            .Column("Installata", 99, row => row.Installed.Length == 0 ? "Assente" : row.Installed, version: true)
            .Column("Archiviata", 105, row => row.Version, version: true)
            .Column("Stato", 140, row => row.Status);
        var download = window.Command("Scarica selezionati",
            () => Download(table.Selected.Select(row => row.App.PackageId).ToArray()), true, true);
        download.Enabled = false;
        table.ChecksChanged += () => download.Enabled = table.Selected.Count != 0;
        refreshAll = window.Command("Aggiorna archivio", () => Download(archived), cancellable: true);
        export = window.Command("Esporta archivio…", Export, cancellable: true);
        result.Visible = false;
        result.Height = 58;
        Content = Ui.Layout(table, Ui.Row(download, refreshAll, export,
            window.Command("Importa archivio…", Import, cancellable: true),
            window.Selection.SearchArchiveButton(), window.Selection.InstallFromArchiveButton()), result);
    }

    public async Task Refresh()
    {
        refreshAll.Enabled = export.Enabled = false;
        table.LoadRows(Array.Empty<ArchiveRow>());
        var rows = await window.Service.ArchiveAsync();
        table.LoadRows(rows);
        archived = rows.Where(row => row.CanDownload && row.Version.Length != 0)
            .Select(row => row.App.PackageId).ToArray();
        refreshAll.Enabled = archived.Length != 0;
        export.Enabled = rows.Any(row => row.Version.Length != 0);
    }

    private void Report(string text)
    {
        result.Text = Ui.Lines(text);
        result.Select(0, 0);
        result.Visible = true;
    }

    private async Task Download(string[] variantIds)
    {
        result.Visible = false;
        try
        {
            var messages = await window.Service.DownloadArchiveAsync(variantIds, window.Progress, window.Token);
            Report(string.Join(Environment.NewLine, messages));
        }
        finally
        {
            // A cancellation can leave an earlier package successfully archived.
            window.Selection.ArchiveChanged();
            await Refresh();
        }
    }

    private async Task Export()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Crea un nuovo archivio ZIP", Filter = ZipFilter, DefaultExt = "zip",
            AddExtension = true, OverwritePrompt = false, RestoreDirectory = true
        };
        if (dialog.ShowDialog(window) != DialogResult.OK) return;
        if (File.Exists(dialog.FileName))
            throw new InvalidOperationException("Il file esiste già. Scegli un nuovo nome per l’archivio.");
        string hash = await window.Service.ExportArchiveAsync(dialog.FileName, window.Progress, window.Token);
        Report($"SHA-256    {hash}\n{dialog.FileName}");
        Dialogs.Review(window, "Archivio esportato", $"{dialog.FileName}\n\n" +
            "Copia l’impronta SHA-256 e comunicala tramite un canale fidato, separato dal file ZIP.\n\n" + hash);
    }

    private async Task Import()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Importa archivio ZIP", Filter = ZipFilter, CheckFileExists = true, RestoreDirectory = true
        };
        if (dialog.ShowDialog(window) != DialogResult.OK) return;
        string hash = RequestDigest(dialog.FileName);
        if (hash == null) return;
        result.Visible = false;
        int count = await window.Service.ImportArchiveAsync(dialog.FileName, hash, window.Progress, window.Token);
        Report($"Pacchetti importati    {count}\nLe varianti incompatibili con il server vengono ignorate.\n{dialog.FileName}");
        window.Selection.ArchiveChanged();
        await Refresh();
    }

    private string RequestDigest(string path)
    {
        using var form = new Form
        {
            Text = "Verifica archivio", Font = window.Font, BackColor = Ui.Canvas, ForeColor = Ui.Ink,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            Size = new Size(710, 295), Padding = new Padding(16)
        };
        var digest = Ui.Entry("Impronta SHA-256 attesa", 630);
        var confirm = Ui.Button("Verifica e importa", () => form.DialogResult = DialogResult.OK, true);
        confirm.Enabled = false;
        digest.TextChanged += (_, _) =>
        {
            string value = digest.Text.Trim();
            confirm.Enabled = value.Length == 64 && value.All(Uri.IsHexDigit);
        };
        var cancel = Ui.Button("Annulla", () => form.DialogResult = DialogResult.Cancel);
        form.CancelButton = cancel;
        var fields = Ui.Stack(Ui.Heading("Impronta SHA-256 attesa"), Ui.Caption(path),
            Ui.Caption("Inserisci i 64 caratteri ricevuti da una fonte fidata tramite un canale separato dallo ZIP."), digest);
        form.Controls.Add(Ui.Layout(fields, null, Ui.Row(confirm, cancel)));
        return form.ShowDialog(window) == DialogResult.OK ? digest.Text.Trim() : null;
    }
}
