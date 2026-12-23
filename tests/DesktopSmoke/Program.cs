using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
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
        TextBox Filter() => Visible(form).OfType<TextBox>().Single(t => t.AccessibleName == "Filter rows");
        string Output() => Visible(form).OfType<TextBox>().Single(t => t.ReadOnly && t.Multiline).Text;
        bool HiddenSelection() => Visible(form).OfType<Label>().Any(l => l.Text.EndsWith("1 hidden", StringComparison.Ordinal));

        Check(scenario.Subscribed && form.Text.Contains("TEST-SERVER"), "Server inspection did not complete.");
        if (size.Width == 1280 && Environment.GetEnvironmentVariable("SERVERPATCH_PREVIEW") is string preview)
        {
            using var screenshot = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(screenshot, new Rectangle(Point.Empty, form.Size));
            screenshot.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
        }
        Click("View unfinished maintenance (1)");
        Check(Output().Contains("in-progress") && Output().Contains("00:12:00"), "Session focus or elapsed time was lost.");
        Click("View log");
        Check(Output() == "in-progress revision 0", "The wrong session log opened.");
        scenario.PublishChange();
        Application.DoEvents(); // Deliver the watcher notification queued by BeginInvoke.
        Check(Output() == "in-progress revision 1", "Log did not refresh after a change.");

        Click("Windows Update");
        Click("Scan Windows");
        var patches = Grid();
        Check(patches.RowCount == 3 && patches.Rows[2].Cells[0].ReadOnly, "Excluded update can be selected.");
        patches.Rows[1].Cells[0].Value = true;
        Filter().Text = "KB54321";
        Check(HiddenSelection(), "The hidden SQL selection was lost.");
        Click("Select visible non-SQL");
        Filter().Clear();
        Check(true.Equals(patches.Rows[0].Cells[0].Value) && false.Equals(patches.Rows[1].Cells[0].Value),
            "Bulk selection retained hidden SQL.");

        Click("Applications");
        Click("Check archive");
        Click("Select visible standard updates");
        Filter().Text = "Other";
        Check(HiddenSelection(), "The hidden application was lost.");
        Click("Maintenance plan");
        Click("Preview only");
        var draft = scenario.Draft;
        Check(draft?.Apps.Single().Target.Id == "example" && draft.Updates.Single().Kb == "KB54321",
            "Preview did not include the exact selected updates.");
        Check(!draft.LicenseApproved && !draft.BackupConfirmed, "Preview granted approval.");

        Click("Package archive");
        Check(Grid().RowCount == 1, "Archive was not loaded.");
        Click("Update history");
        Click("Read update history");
        Check(Grid().RowCount == 2, "History was not loaded.");
        Visible(form).OfType<CheckBox>().Single().Checked = true;
        Check(Grid().RowCount == 1 && Grid().Rows[0].Cells[1].Value.Equals("Other update"),
            "Definition update filter did not isolate KB2267602.");
        Click("Catalog");
        Check(Visible(form).OfType<DataGridView>().Count(g => g.RowCount > 0) == 1, "Product catalog did not load.");

        Click("Server");
        Click("Refresh server");
        Click("Maintenance plan");
        Click("Preview only");
        Check(scenario.Draft.Apps.Count == 0 && scenario.Draft.Updates.Count == 0, "Refresh retained selections.");
        form.Close();
        Check(!scenario.Subscribed, "Window did not release its watcher.");
        Console.WriteLine($"Passed desktop smoke test at {size.Width} x {size.Height}.");
    }
}
