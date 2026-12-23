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
        Click("Cerca nell’archivio");
        Click("Seleziona standard visibili");
        Filter().Text = "Altra";
        Check(HiddenSelection(), "The hidden application was lost.");
        Click("Piano di intervento");
        VerifyGuide();
        Click("Anteprima");
        var draft = scenario.Draft;
        Check(draft?.Apps.Single().Target.Id == "example" && draft.Updates.Single().Kb == "KB54321",
            "Preview did not include the exact selected updates.");
        Check(!draft.LicenseApproved && !draft.BackupConfirmed, "Preview granted approval.");

        // Stale filters and consents from previous manual checks must not affect Check all.
        Check(string.IsNullOrEmpty(scenario.SettingsAsync().GetAwaiter().GetResult().OnlineSource),
            "This test must run without a configured Chocolatey source.");
        Visible(form).OfType<CheckBox>().Single(c => c.Text.StartsWith("Ho verificato")).Checked = true;
        Click("Windows Update");
        Filter().Text = "Aggiornamento SQL";
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(scenario.WindowsChecks == 2 && scenario.OnlineChecks == 1 && scenario.ArchiveChecks == 1,
            "Combined check must read Windows and online offers once, without opening an archive.");
        Check(Summary().Contains("Windows Update") && Summary().Contains("Applicazioni"), "Missing combined summary.");
        Click("Anteprima");
        draft = scenario.Draft;
        Check(draft.Apps.Single().Action == PackageAction.Online && draft.Apps.Single().Target.Id == "example" &&
            draft.Updates.Single().Kb == "KB54321", "Combined check did not select exactly the standard updates.");
        Check(!draft.LicenseApproved && !draft.BackupConfirmed && !draft.AdvancedApproved &&
            !draft.SqlApproved && !draft.AllowAdoption && draft.RestartUtc == 0, "Scan granted or retained consent.");

        scenario.WindowsUnavailable = true;
        scenario.PartialLookup = true;
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(Summary().Contains("WSUS non disponibile") && Summary().Contains("Ricerche non riuscite"),
            "Partial check did not surface source and product failures.");
        Click("Anteprima");
        Check(scenario.Draft.Updates.Count == 0 && scenario.Draft.Apps.Single().Action == PackageAction.Online,
            "Unavailable Windows source retained old patches or suppressed applications.");

        scenario.WindowsUnavailable = false;
        scenario.AppsUnavailable = true;
        Click("Server");
        Click("Cerca aggiornamenti");
        Check(Summary().Contains("Servizio del produttore non disponibile") && !Summary().Contains("WSUS non disponibile"),
            "Application failure or Windows recovery missing from the summary.");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Count == 0 && scenario.Draft.Updates.Single().Kb == "KB54321" &&
            scenario.ArchiveChecks == 1, "Online failure reused stale offers or switched to an archive.");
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
        Check(scenario.Draft.Apps.Single().Action == PackageAction.Online, "Online-only selection included advanced offers.");

        Click("Archivio pacchetti");
        VerifyGuide();
        Check(Grid().RowCount == 1, "Archive was not loaded.");
        Click("Cronologia");
        VerifyGuide();
        Click("Carica cronologia");
        Check(Grid().RowCount == 2, "History was not loaded.");
        Visible(form).OfType<CheckBox>().Single().Checked = true;
        Check(Grid().RowCount == 1 && Grid().Rows[0].Cells[1].Value.Equals("Altro aggiornamento"),
            "Definition update filter did not isolate KB2267602.");
        Click("Catalogo");
        VerifyGuide();
        Check(Visible(form).OfType<DataGridView>().Count(g => g.RowCount > 0) == 1, "Product catalog did not load.");

        Click("Server");
        Click("Aggiorna dati");
        Click("Piano di intervento");
        Click("Anteprima");
        Check(scenario.Draft.Apps.Count == 0 && scenario.Draft.Updates.Count == 0, "Refresh retained selections.");
        form.Close();
        Check(!scenario.Subscribed, "Window did not release its watcher.");
        Console.WriteLine($"Passed desktop smoke test at {size.Width} x {size.Height}.");
    }
}
