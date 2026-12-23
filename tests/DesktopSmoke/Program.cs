using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ServerPatch.Core;
using ServerPatch.Desktop;

namespace ServerPatch.DesktopSmoke;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.EnterThreadModal += (_, _) =>
            {
                // Fail a CI run immediately if a regression requests interactive confirmation.
                Console.Error.WriteLine("Unexpected modal dialog during the desktop smoke test.");
                Environment.Exit(1);
            };
            Exercise(new Size(790, 590));
            Exercise(new Size(1280, 820));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Check(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private static IEnumerable<Control> Visible(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!child.Visible) continue;
            yield return child;
            foreach (var control in Visible(child)) yield return control;
        }
    }

    private static void Exercise(Size size)
    {
        using var scenario = new Scenario();
        // Host the form as a child of an unattached panel. This exercises native controls
        // and their events without presenting a top-level window or taking desktop focus.
        using var host = new Panel { Size = size };
        host.CreateControl();
        using var form = new MainWindow(scenario)
        {
            TopLevel = false, Parent = host, Size = size,
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual
        };
        form.Show();
        Application.DoEvents(); // Deliver the queued Shown event.

        void Click(string caption)
        {
            var button = Visible(form).OfType<Button>().SingleOrDefault(b => b.Text == caption);
            Check(button?.Enabled == true, $"Missing or disabled button '{caption}'.");
            button.PerformClick();
            Application.DoEvents();
        }

        DataGridView Grid() => Visible(form).OfType<DataGridView>().Single();
        void CheckGridSpace()
        {
            var grid = Grid();
            int minHeight = grid.ColumnHeadersHeight + grid.Rows[0].Height + SystemInformation.HorizontalScrollBarHeight;
            Check(grid.Height >= minHeight, $"Clipped first row of {grid.AccessibleName} ({grid.Height} < {minHeight}).");
        }
        TextBox Filter() => Visible(form).OfType<TextBox>().Single(t => t.AccessibleName == "Filtra righe");
        string Output() => Visible(form).OfType<TextBox>().Single(t => t.ReadOnly && t.Multiline).Text;
        bool HiddenSelection() => Visible(form).OfType<Label>().Any(l => l.Text.EndsWith("Nascoste 1", StringComparison.Ordinal));
        string Summary() => Visible(form).OfType<Label>().Single(l => l.AccessibleName == "Riepilogo aggiornamenti").Text;

        void VerifyGuide()
        {
            var controls = Visible(form).ToArray();
            var guide = controls.Single(c => c.AccessibleName == "Guida ai comandi");
            Check(guide.Width > 0 && guide.Height > 0, "Action guide has no visible space.");
            var explanations = Visible(guide).OfType<Label>().Select(l => l.Text).ToArray();
            foreach (var button in controls.OfType<Button>())
            {
                Check(!string.IsNullOrWhiteSpace(button.AccessibleDescription), "Missing guide for " + button.Text);
                if (button.Dock == DockStyle.Top || button.Text == "Nascondi guida") continue;
                Check(explanations.Contains(button.AccessibleDescription), "Invisible explanation for " + button.Text);
                Check(button.Width > 0 && button.Height > 0 && button.Right <= button.Parent.ClientSize.Width,
                    "Clipped action button " + button.Text);
            }
            foreach (var grid in controls.OfType<DataGridView>())
                Check(grid.Height > grid.ColumnHeadersHeight, "Clipped table " + grid.AccessibleName);
        }

        Check(scenario.Subscribed && form.Text.Contains("TEST-SERVER"), "Server inspection did not complete.");
        Check(Visible(form).OfType<Button>().Count(b => b.Dock == DockStyle.Top) == 8,
            "Unexpected navigation pages.");
        VerifyGuide();
        if (size.Width == 1280 && Environment.GetEnvironmentVariable("SERVERPATCH_PREVIEW") is string preview)
        {
            using var screenshot = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(screenshot, new Rectangle(Point.Empty, form.Size));
            screenshot.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
        }
        Click("Nascondi guida");
        Click("Applicazioni");
        Check(!Visible(form).Any(c => c.AccessibleName == "Guida ai comandi"), "Compact mode lost after navigation.");
        Click("Mostra guida");
        VerifyGuide();
        Click("Server");
        Click("Interventi in sospeso (1)");
        VerifyGuide();
        Check(Output().Contains("in-corso") && Output().Contains("00:12:00"), "Session focus or elapsed time was lost.");
        Click("Apri registro");
        VerifyGuide();
        Check(Output() == "in-corso revisione 0", "The wrong session log opened.");
        scenario.PublishChange();
        Application.DoEvents(); // Deliver the watcher notification queued by BeginInvoke.
        Check(Output() == "in-corso revisione 1", "Log did not refresh after a change.");

        Click("Windows Update");
        Click("Scansiona Windows");
        VerifyGuide();
        var patches = Grid();
        Check(patches.RowCount == 4 && patches.Rows[2].Cells[0].ReadOnly, "Excluded update can be selected.");
        patches.Rows[1].Cells[0].Value = true;
        Filter().Text = "KB54321";
        Check(HiddenSelection(), "The hidden SQL selection was lost.");
        Click("Seleziona visibili non SQL");
        Filter().Clear();
        Check(true.Equals(patches.Rows[0].Cells[0].Value) && false.Equals(patches.Rows[1].Cells[0].Value),
            "Bulk selection retained hidden SQL.");

        Click("Applicazioni");
        Click("Cerca online");
        Check(scenario.OnlineChecks == 1 && Grid().RowCount == 3 && Grid().Rows[1].Cells[0].ReadOnly,
            "Direct search should show all applications and prevent selecting an unavailable update.");
        CheckGridSpace();
        Click("Seleziona standard visibili");
        Filter().Text = "Altra";
        Check(HiddenSelection(), "The hidden application was lost.");
        Click("Piano di intervento");
        VerifyGuide();
        Click("Anteprima");
        var draft = scenario.Draft;
        var target = draft?.Apps.Single().Target;
        Check(target?.Id == "example" && target.Version == "7.1" && target.Source == "https://example.org/example.exe" &&
            target.Hash == new string('a', 64) && draft.Updates.Single().Kb == "KB54321",
            "Preview did not include the exact selected updates.");
        Check(!draft.LicenseApproved && !draft.BackupConfirmed, "Preview granted approval.");

        // Stale filters and consents from previous manual checks must not affect Check all.
        Visible(form).OfType<CheckBox>().Single(c => c.Text.StartsWith("Ho verificato")).Checked = true;
        Click("Windows Update");
        Filter().Text = "Aggiornamento SQL";
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(scenario.WindowsChecks == 2 && scenario.OnlineChecks == 2,
            "Combined check must read Windows and online offers once.");
        Check(Summary().Contains("Windows Update") && Summary().Contains("Applicazioni"), "Missing combined summary.");
        Click("Anteprima");
        draft = scenario.Draft;
        Check(draft.Apps.Single().Target.Id == "example" &&
            draft.Updates.Single().Kb == "KB54321", "Combined check did not select exactly the standard updates.");
        Check(!draft.LicenseApproved && !draft.BackupConfirmed && !draft.AdvancedApproved &&
            !draft.SqlApproved && draft.RestartUtc == 0, "Scan granted or retained consent.");

        scenario.WindowsUnavailable = true;
        scenario.PartialLookup = true;
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(Summary().Contains("WSUS non disponibile") && Summary().Contains("Ricerche non riuscite"),
            "Partial check did not surface source and product failures.");
        Click("Anteprima");
        Check(scenario.Draft.Updates.Count == 0 && scenario.Draft.Apps.Single().Target.Id == "example",
            "Unavailable Windows source retained old patches or suppressed applications.");

        scenario.WindowsUnavailable = false;
        scenario.AppsUnavailable = true;
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(Summary().Contains("Servizio del produttore non disponibile") && !Summary().Contains("WSUS non disponibile"),
            "Application failure or Windows recovery missing from the summary.");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Count == 0 && scenario.Draft.Updates.Single().Kb == "KB54321",
            "Online failure reused stale offers or suppressed Windows updates.");
        scenario.WindowsUnavailable = true;
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(Summary().Contains("WSUS non disponibile") && Summary().Contains("Servizio del produttore non disponibile") &&
            !Visible(form).OfType<Button>().Single(b => b.Text == "Verifica e autorizza…").Enabled,
            "A failed scan should show both failures and prevent empty submissions.");
        scenario.WindowsUnavailable = scenario.AppsUnavailable = scenario.PartialLookup = false;
        Click("Applicazioni");
        Click("Cerca online");
        Check(Filter().Text == "" && Grid().RowCount == 3, "Combined check retained the old application filter.");
        Click("Seleziona standard visibili");
        Click("Rivedi piano");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Single().Target.Id == "example", "Online-only selection included advanced offers.");

        // Keep the existing selection until a replacement is confirmed and lookup succeeds.
        Click("Windows Update");
        Click("Scansiona Windows");
        Click("Seleziona visibili non SQL");
        Click("Applicazioni");
        Click("Installa applicazione…");
        VerifyGuide();
        Check(!Visible(form).OfType<Button>().Single(b => b.Text == "Aggiungi al piano").Enabled,
            "A new installation could silently replace earlier selections.");
        Click("Annulla");
        Click("Installa applicazione…");
        Visible(form).OfType<CheckBox>().Single().Checked = true;
        scenario.CancelInstall = true;
        Click("Aggiungi al piano");
        Click("Annulla");
        Click("Rivedi piano");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Single().Target.Id == "example" && scenario.Draft.Updates.Count > 0,
            "Canceling an installation discarded existing selections.");
        scenario.CancelInstall = false;
        Visible(form).OfType<CheckBox>().Single(c => c.Text == "Pianifica intervento").Checked = true;
        Click("Applicazioni");
        Click("Installa applicazione…");
        Visible(form).OfType<CheckBox>().Single().Checked = true;
        var variants = Visible(form).OfType<ComboBox>().Single();
        variants.SelectedValue = "example.x64";
        Click("Aggiungi al piano");
        Check(scenario.RequestedVariant == "example.x64" && Summary().Contains("Nuova installazione") &&
            Summary().Contains("8.2") && !Summary().Contains("Windows Update"), "Wrong installation summary.");
        Click("Anteprima");
        draft = scenario.Draft;
        Check(draft.Apps.Single().IsInstall && draft.Apps.Single().Target.Id == "example.x64" &&
            draft.Apps.Single().Before.Version == "" && draft.Updates.Count == 0 && !draft.Deferred &&
            !draft.BackupConfirmed && !draft.AdvancedApproved, "New installation retained a prior selection or approval.");
        Click("Applicazioni");
        Check(Grid().RowCount == 1 && true.Equals(Grid().Rows[0].Cells[0].Value) &&
            Grid().Rows[0].Cells[3].Value.Equals("8.2"), "Missing selected installation in inventory.");

        Click("Cronologia");
        VerifyGuide();
        Click("Carica cronologia");
        Check(Grid().RowCount == 2, "History was not loaded.");
        Visible(form).OfType<CheckBox>().Single().Checked = true;
        Check(Grid().RowCount == 1 && Grid().Rows[0].Cells[1].Value.Equals("Altro aggiornamento"),
            "Definition update filter did not isolate KB2267602.");

        Click("Server");
        Click("Aggiorna dati");
        Click("Piano di intervento");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Count == 0 && scenario.Draft.Updates.Count == 0, "Refresh retained selections.");
        Click("Applicazioni");
        Click("Installa applicazione…");
        Click("Aggiungi al piano");
        Check(Summary().Contains("Nuova installazione"), "Could not install with a fresh selection.");
        ExerciseArchive();

        void ExerciseArchive()
        {
            int online = scenario.OnlineChecks;
            Click("Archivio");
            VerifyGuide();
            Check(Grid().AccessibleName == "Archivio delle applicazioni" && Grid().RowCount == 3 &&
                Grid().Rows[0].Cells[5].Value.Equals("6.1") && Grid().Rows[0].Cells[6].Value.Equals("7.0") &&
                Grid().Rows[2].Cells[0].ReadOnly, "Archive failed to load installed and restricted variants.");
            Filter().Text = "it-IT";
            var absent = Grid().Rows[0];
            Check(Grid().RowCount == 1 && absent.Cells[2].Value.Equals("x64") && absent.Cells[3].Value.Equals("MSI") &&
                absent.Cells[5].Value.Equals("Assente") && !absent.Cells[0].ReadOnly, "Absent variant cannot be prepared.");
            absent.Cells[0].Value = true;
            Filter().Text = "x86";
            Check(HiddenSelection(), "The hidden archive selection was lost.");
            Click("Scarica selezionati");
            VerifyGuide();
            CheckGridSpace();
            Check(scenario.Downloads.SequenceEqual(new[] { "example.x64" }) && Output().Contains("example.x64"),
                "Download ignored a hidden selected variant.");
            Click("Aggiorna archivio");
            Check(scenario.Downloads.SequenceEqual(new[] { "example", "example.x64" }) && Grid().RowCount == 1,
                "Updating the archive must include all archived variants, regardless of active filter.");
            Filter().Clear();
            Check(Grid().Rows[1].Cells[6].Value.Equals("8.2"), "The archive was not refreshed after download.");
            Click("Piano di intervento");
            Click("Anteprima");
            Check(scenario.Draft.Apps.Single().IsInstall && !scenario.Draft.Apps.Single().Target.FromArchive,
                "Preparing the archive changed the online plan.");

            Click("Archivio");
            Click("Cerca in archivio");
            Check(scenario.ArchiveChecks == 1 && Grid().RowCount == 1 && Grid().Rows[0].Cells[3].Value.Equals("7.0"),
                "The shortcut failed to find the archived offer.");
            Click("Seleziona standard visibili");
            Click("Rivedi piano");
            Check(Summary().Contains("Archivio locale"), "The update summary is missing its source.");
            Click("Anteprima");
            var update = scenario.Draft.Apps.Single();
            Check(update.Target.FromArchive && !update.IsInstall && update.Target.Version == "7.0",
                "The plan used the wrong update source.");
            Click("Applicazioni");
            Click("Installa da archivio…");
            VerifyGuide();
            var choices = Visible(form).OfType<ComboBox>().Single();
            Check(choices.Items.Count == 1 && choices.SelectedValue.Equals("example.x64"),
                "The chooser offered a variant missing from the archive.");
            Click("Annulla");
            Click("Cerca in archivio");
            Click("Archivio");
            Click("Installa da archivio…");
            Click("Aggiungi al piano");
            Check(Summary().Contains("Nuova installazione da archivio"), "Missing installation source.");
            Click("Anteprima");
            var install = scenario.Draft.Apps.Single();
            Check(install.IsInstall && install.Target.FromArchive && scenario.InstallFromArchive &&
                scenario.RequestedVariant == "example.x64" && scenario.ArchiveChecks == 2 && scenario.OnlineChecks == online,
                "Archive selection unexpectedly contacted the online catalog.");

            Click("Archivio");
            Click("Aggiorna archivio");
            Click("Piano di intervento");
            Click("Anteprima");
            Check(scenario.Draft.Apps.Count == 0, "Refreshing the archive retained a stale archive selection.");
        }

        void CheckRoles(int role, bool? hyperV, string expectedRole)
        {
            scenario.Server.Role = role;
            scenario.Server.HyperV = hyperV;
            Click("Server");
            Click("Aggiorna dati");
            string Property(string name) => (string)Grid().Rows.Cast<DataGridViewRow>()
                .Single(row => name.Equals(row.Cells[0].Value)).Cells[1].Value;
            Check(Property("Sistema operativo") == "Microsoft Windows Server 2022 Datacenter",
                "Display the Windows product name without SKU numbers.");
            Check(Property("Ruolo nel dominio") == expectedRole &&
                Property("Host Hyper-V") == (hyperV.HasValue ? DisplayText.YesNo(hyperV.Value) : "Dato non disponibile"),
                "The server roles are independent.");
            Click("Piano di intervento");
            var boxes = Visible(form).OfType<CheckBox>().Select(c => c.Text).ToList();
            Check(boxes.Contains("Autorizzo l’intervento su questo host Hyper-V.") == (hyperV == true) &&
                boxes.Contains("Autorizzo il riavvio del controller di dominio.") == (role is 4 or 5),
                "Server-specific authorizations must correspond to the detected roles.");
            var roles = Visible(form).OfType<Label>().Single(l => l.AccessibleName == "Ruoli del server").Text;
            Check(roles.StartsWith(expectedRole, StringComparison.Ordinal), "The plan lost the domain role.");
        }
        CheckRoles(3, true, "Server membro del dominio");
        CheckRoles(4, false, "Controller di dominio");
        CheckRoles(5, true, "Controller di dominio");
        CheckRoles(4, null, "Controller di dominio");
        CheckRoles(-1, false, "Ruolo non verificato");
        Click("Applicazioni");
        Click("Installa applicazione…");
        Click("Aggiungi al piano");
        Check(!Visible(form).OfType<Button>().Single(b => b.Text == "Verifica e autorizza…").Enabled,
            "Unknown roles must block authorization even with a selected application.");
        form.Close();
        Check(!scenario.Subscribed, "Window did not release its watcher.");
        Console.WriteLine($"Passed desktop smoke test at {size.Width} x {size.Height}.");
    }
}
