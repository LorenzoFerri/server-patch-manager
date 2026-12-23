using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Reports can be regenerated entirely from a job, without repeating a maintenance step.</summary>
public sealed class Reports : IReports
{
    readonly string root;
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    public Reports(string root) => this.root = root;

    public string Write(Job job)
    {
        string reports = StoreDirectory.Create(Path.Combine(root, "Reports"));
        string directory = StoreDirectory.Create(Path.Combine(reports, FileStore.JobKey(job.Id)));
        WriteBundle(job, directory, StoreJson.Commit);
        return Path.Combine(directory, "report.html");
    }

    public void Export(Job job, string directory, bool diagnostic)
    {
        var parent = new DirectoryInfo(directory);
        StoreDirectory.CheckParents(parent);
        string name = "ServerPatch-" + FileStore.JobKey(job.Id);
        if (diagnostic)
        {
            StoreJson.ExportNew(Path.Combine(parent.FullName, name + "-diagnostic.zip"),
                output => Diagnostic(job, output));
            return;
        }

        // The exporting administrator may differ from the operator who approved this job.
        // Grant the exporter read access for viewing the files without elevation.
        string destination = Path.Combine(parent.FullName, name);
        var staging = Path.Combine(parent.FullName, Guid.NewGuid().ToString("N"));
        using var exporter = Environment.OSVersion.Platform == PlatformID.Win32NT ? WindowsIdentity.GetCurrent() : null;
        StoreDirectory.Create(staging, exporter?.User.Value);
        try
        {
            WriteBundle(job, staging, StoreJson.ExportNew);
            Directory.Move(staging, destination);
        }
        catch
        {
            Directory.Delete(staging, true);
            throw;
        }
    }

    // Construct the reduced export exclusively from safe fields. Never include a free-form
    // error, CBS text, machine name, package path, domain, SID, tenant or network address.
    static void Diagnostic(Job job, Stream output)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, true);
        using var log = new StreamWriter(zip.CreateEntry("diagnostic.txt").Open(), Utf8);
        log.WriteLine("Build di Windows " + job.Baseline.Build.ToString(CultureInfo.InvariantCulture));
        log.WriteLine("Stato " + DisplayText.PhaseName(job.Phase));
        log.WriteLine($"Inizio {Time(job.StartedUtc)} / Fine {Time(job.EndedUtc)}");
        log.WriteLine($"Applicazioni {job.Apps.Count} / Aggiornamenti Windows {job.Updates.Count} / Avvisi {job.Warnings.Count}");
        var products = new HashSet<string>(Products.Catalog().Select(item => item.ProductId), StringComparer.Ordinal);
        foreach (var app in job.Apps)
            if (products.Contains(app.Before.ProductId) && (app.IsInstall || Versions.Valid(app.Before.Version))
                && Versions.Valid(app.Target.Version))
                log.WriteLine($"{app.Before.ProductId} {ChangeVersion(app)}");
        foreach (var result in job.Results)
        {
            string code = result.Code ?? "";
            if (!Regex.IsMatch(code, @"\A(?:0[xX][0-9A-Fa-f]{1,8}|-?[0-9]{1,10})\z")) code = "";
            log.WriteLine($"Operazione riuscita {DisplayText.YesNo(result.Success)} / Riavvio {DisplayText.YesNo(result.Restart)} / " +
                $"Controllo richiesto {DisplayText.YesNo(result.RequiredReview)} / Codice {code}");
        }
    }

    static string ChangeVersion(AppChange item) => item.IsInstall
        ? "Nuova installazione · " + item.Target.Version
        : item.Before.Version + " → " + item.Target.Version;

    static string Time(long ticks) => ticks == 0 ? "—" :
        new DateTime(ticks, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture);

    static void WriteBundle(Job job, string directory, Action<string, Action<Stream>> publish)
    {
        publish(Path.Combine(directory, "report.json"), stream => StoreJson.Write(stream, job));
        publish(Path.Combine(directory, "report.txt"), stream => Render(stream, job, false));
        publish(Path.Combine(directory, "report.html"), stream => Render(stream, job, true));
    }

    static void Render(Stream stream, Job job, bool html)
    {
        using var writer = new StreamWriter(stream, Utf8, 8192, true);
        void Line(string tag, string value)
        {
            writer.WriteLine(html ? $"<{tag}>{WebUtility.HtmlEncode(value)}</{tag}>" : value);
        }
        void Section(string name, IEnumerable<string> lines)
        {
            bool first = true;
            foreach (string line in lines)
            {
                if (first)
                {
                    writer.WriteLine();
                    Line("h2", name);
                    first = false;
                }
                Line("p", line);
            }
        }

        if (html)
        {
            writer.WriteLine("<!doctype html><html lang=\"it\"><meta charset=\"utf-8\">");
            writer.WriteLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            writer.WriteLine("<title>Server Patch Manager</title><style>" +
                "body{font:16px/1.45 'Segoe UI',sans-serif;color:#14232d;margin:4% auto;max-width:60rem;padding:0 1.5rem}" +
                "h1{font-size:1.8rem}h2{font-size:1.2rem;margin:1.6rem 0 .3rem;color:#005e60;break-after:avoid}" +
                "p{border-top:1px solid #d1dce2;padding:.4rem 0;margin:0;white-space:pre-wrap;overflow-wrap:anywhere}" +
                "</style><body>");
        }
        Line("h1", job.Host + " / " + DisplayText.PhaseName(job.Phase));
        Line("p", job.Status);
        var baseline = job.Baseline;
        Section("Sessione", new[]
        {
            $"Attività {job.Id} / Operatore {job.OperatorSid}",
            $"{baseline.OS} / Build {baseline.Build} / Origine aggiornamenti {baseline.Source}",
            $"Finestra di manutenzione {Time(job.StartUtc)} – {Time(job.EndUtc)} / Riavvio previsto {Time(job.RestartUtc)}",
            $"Inizio {Time(job.StartedUtc)} / Fine {Time(job.EndedUtc)} / Ultimo aggiornamento {Time(job.UpdatedUtc)}",
            $"Riavvio necessario {DisplayText.YesNo(job.RestartNeeded)} / Verifica completata {DisplayText.YesNo(job.Checked)} / " +
                $"Controllo richiesto {DisplayText.YesNo(job.NeedsReview)}",
            $"Applicazioni {job.Apps.Count} / Aggiornamenti Windows {job.Updates.Count} / Risultati {job.Results.Count}"
        });
        Section("Avvisi", job.Warnings);
        Section("Risultati", job.Results.Select(item =>
            $"{(item.Success ? "Operazione riuscita" : "Operazione non riuscita")} · {item.Name} {item.Version} [{item.Code}] " +
            $"{item.Message}{(item.Restart ? " · Riavvio necessario" : "")}{(item.RequiredReview ? " · Controllo richiesto" : "")}"));
        Section("Applicazioni approvate", job.Apps.Select(item =>
            $"{item.Before.Name} {ChangeVersion(item)} · {item.Before.Architecture} · {item.Target.Id} · " +
            (item.Target.FromArchive ? "Archivio locale" : "WinGet online")));
        Section("Aggiornamenti Windows selezionati", job.Updates.Select(item =>
            $"{item.Kb} {item.Title} · {item.Id} rev. {item.Revision}"));
        if (job.Backup != null) Section("Verifica del backup", new[] { Time(job.Backup.CheckedUtc) + " · " + job.Backup.Summary });
        Section("Controlli sul server", baseline.Issues.Concat(baseline.Notes));
        Section("Registro eventi", job.Log);
        if (html) writer.WriteLine("</body></html>");
    }
}
