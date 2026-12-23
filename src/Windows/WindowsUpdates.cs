using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Uses the machine's configured Windows Update service. Never registers another service.</summary>
public sealed class WindowsUpdates : IUpdates
{
    private const string Available = "Type='Software' and IsInstalled=0 and IsHidden=0 and IsAssigned=1 and DeploymentAction='Installation'";
    private const int Succeeded = 2;
    private readonly Func<string, object> activate;
    private readonly Action<HostSnapshot> readState;

    public WindowsUpdates() : this(
        name => Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update." + name, true)),
        ReadDiagnostics) { }

    internal WindowsUpdates(Func<string, object> activate, Action<HostSnapshot> readState)
    {
        this.activate = activate;
        this.readState = readState;
    }

    private object Session()
    {
        dynamic session = activate("Session");
        session.ClientApplicationID = "Server Patch Manager";
        // Stable product metadata and license bytes for both the operator and SYSTEM.
        // This applies only to the searchers created in this session.
        session.UserLocale = 1033;
        return session;
    }

    private static List<object> Search(dynamic session, string criteria, bool online)
    {
        dynamic searcher = session.CreateUpdateSearcher();
        searcher.Online = online;
        searcher.CanAutomaticallyUpgradeService = false;
        if (!online) searcher.IncludePotentiallySupersededUpdates = true;
        dynamic result = WindowsUpdateJob.Run("Ricerca degli aggiornamenti con Windows Update",
            (_, done) => searcher.BeginSearch(criteria, done, null),
            job => searcher.EndSearch(job), TimeSpan.FromMinutes(30), null);
        if ((int)result.ResultCode != Succeeded)
            throw new InvalidOperationException("Windows Update ha restituito risultati di ricerca incompleti.");
        var rows = new List<object>();
        foreach (object update in result.Updates) rows.Add(update);
        return rows;
    }

    public List<Patch> Scan() => Search(Session(), Available, true).Select(Describe).ToList();

    private static readonly Dictionary<string, string> Classifications = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0fa1201d-4330-4fa8-8ae9-b877473b6441"] = "Security",
        ["e6cf1350-c01b-414d-a61f-263d14d133b4"] = "Critical",
        ["e0789628-ce08-4437-be74-2495b842f43b"] = "Definitions"
    };

    // Exact catalog products, never substrings of an update title. Unknown and mixed
    // product families remain visible for review and cannot be installed here.
    private static readonly HashSet<string> SystemProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        // WUA marks the monthly security rollups as Security Updates. The generic
        // Update Rollups classification includes non-security releases and stays excluded.
        "Windows Server 2008", "Windows Server 2008 R2", "Windows Server 2012", "Windows Server 2012 R2",
        "Windows Server 2016", "Windows Server 2019",
        "Microsoft Server operating system-21H2", "Microsoft Server Operating System-24H2",
        "Microsoft Defender Antivirus", "Windows Defender"
    };

    private static readonly HashSet<string> SqlProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        // The 2008 catalog products do not have the Microsoft prefix.
        "SQL Server 2008", "SQL Server 2008 R2", "Microsoft SQL Server 2012", "Microsoft SQL Server 2014",
        "Microsoft SQL Server 2016", "Microsoft SQL Server 2017", "Microsoft SQL Server 2019",
        "Microsoft SQL Server 2022", "Microsoft SQL Server 2025"
    };

    private static string Id(dynamic identity) => Guid.Parse((string)identity.UpdateID).ToString("D");

    private static string Digest(string terms)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(terms))).Replace("-", "");
    }

    private static Patch Describe(object raw)
    {
        dynamic update = raw;
        var products = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var classes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (dynamic category in update.Categories)
        {
            switch ((string)category.Type)
            {
                case "Product":
                    products.Add((string)category.Name);
                    break;
                case "UpdateClassification":
                    string key = (string)category.CategoryID;
                    classes.Add(Classifications.TryGetValue(key, out string label) ? label : "Unsupported");
                    break;
            }
        }

        bool sql = products.Count > 0 && products.All(SqlProducts.Contains);
        bool system = products.Count > 0 && products.All(SystemProducts.Contains);
        var articles = new List<string>();
        foreach (string article in update.KBArticleIDs) articles.Add("KB" + article);
        dynamic behavior = update.InstallationBehavior;
        int impact = behavior.Impact;
        var patch = new Patch
        {
            Id = Id(update.Identity),
            Revision = update.Identity.RevisionNumber,
            Title = update.Title,
            Kb = string.Join(", ", articles),
            Category = string.Join(", ", classes.Concat(products)),
            Sql = sql,
            Exclusive = impact == 2
        };

        if (!system && !sql) patch.Reason = "Metadati di prodotto non riconosciuti o misti.";
        else if (classes.Count == 0 || classes.Contains("Unsupported")) patch.Reason = "Classificazione dell’aggiornamento non supportata.";
        else if (sql && classes.Any(c => c is not ("Security" or "Critical")))
            patch.Reason = "Per SQL Server sono ammessi solo aggiornamenti di sicurezza o critici.";
        else if ((int)update.DeploymentAction != 1 || (bool)update.BrowseOnly) patch.Reason = "Aggiornamento facoltativo o non assegnato.";
        else if (impact is < 0 or > 2 || (bool)behavior.CanRequestUserInput || (bool)update.CanRequireSource)
            patch.Reason = "L’installazione potrebbe richiedere un intervento dell’utente o il supporto di installazione.";
        else if (!(bool)update.EulaAccepted)
        {
            patch.License = (string)update.EulaText ?? "";
            if (string.IsNullOrWhiteSpace(patch.License)) patch.Reason = "Testo della licenza non disponibile.";
            else patch.LicenseHash = Digest(patch.License);
        }
        patch.Allowed = patch.Reason.Length == 0;
        if (patch.Allowed)
        {
            patch.Reason = patch.Sql ? "Approvazione SQL richiesta" : "Idoneo";
            if (patch.Exclusive) patch.Reason += " · Da installare separatamente";
            if (patch.LicenseHash.Length > 0) patch.Reason += " · Esaminare la licenza";
        }
        return patch;
    }

    public void Validate(List<Patch> patches)
    {
        if (patches.Count > 0) Resolve(Session(), patches);
    }

    private static List<object> Resolve(object session, List<Patch> patches)
    {
        if (patches.Count > 1 && patches.Any(p => p.Exclusive))
            throw new InvalidOperationException("Un aggiornamento esclusivo deve essere pianificato separatamente.");
        if (patches.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != patches.Count)
            throw new InvalidOperationException("Lo stesso aggiornamento è stato selezionato più volte.");

        var offers = Search(session, Available, true).ToDictionary(x => (string)Id(((dynamic)x).Identity));
        var resolved = new List<object>();
        foreach (var selected in patches)
        {
            if (!selected.Allowed || !offers.TryGetValue(selected.Id, out var offer))
                throw new InvalidOperationException($"L’aggiornamento {selected.Id} non è disponibile. Ripetere la ricerca.");
            var current = Describe(offer);
            if (!current.Allowed || current.Revision != selected.Revision || current.Sql != selected.Sql ||
                current.Exclusive != selected.Exclusive || current.Category != selected.Category ||
                current.LicenseHash != selected.LicenseHash || current.License != selected.License)
                throw new InvalidOperationException($"L’aggiornamento {selected.Id} è cambiato. Ripetere la ricerca e l’approvazione.");
            resolved.Add(offer);
        }
        return resolved;
    }

    public Task InstallAsync(List<Patch> patches, Action<ProgressEvent> progress,
        Action<ItemResult> result, Action beforeInstall) =>
        Task.Run(() => Install(patches, progress, result, beforeInstall));

    private void Install(List<Patch> patches, Action<ProgressEvent> progress,
        Action<ItemResult> result, Action beforeInstall)
    {
        if (patches.Count == 0) return;
        object session = Session();
        var offers = Resolve(session, patches);
        dynamic collection = activate("UpdateColl");
        foreach (dynamic update in offers) collection.Add(update);

        // The plan owner confirms every license and SQL selection before calling us.
        // Resolve the entire batch before accepting even the first agreement.
        foreach (dynamic update in offers)
            if (!(bool)update.EulaAccepted) update.AcceptEula();

        void Report(string stage, int percent, int index = -1)
        {
            string message = index >= 0 && index < patches.Count
                ? $"Windows Update {index + 1}/{patches.Count} · {patches[index].Title}"
                : $"Windows Update ({patches.Count})";
            progress(new ProgressEvent { Stage = stage, Message = message, Percent = percent });
        }

        dynamic downloader = ((dynamic)session).CreateUpdateDownloader();
        downloader.Updates = collection;
        Report("Download", -1);
        dynamic download = WindowsUpdateJob.Run("Download degli aggiornamenti con Windows Update",
            (changed, done) => downloader.BeginDownload(changed, done, null),
            job => downloader.EndDownload(job), TimeSpan.FromHours(2), (p, i) => Report("Download", p, i));

        var failures = new Dictionary<int, int>();
        for (int i = 0; i < offers.Count; ++i)
        {
            dynamic item = download.GetUpdateResult(i);
            if ((int)item.ResultCode != Succeeded || !(bool)((dynamic)offers[i]).IsDownloaded)
                failures.Add(i, (int)item.HResult);
        }
        if (failures.Count != 0 || (int)download.ResultCode != Succeeded)
        {
            for (int i = 0; i < offers.Count; ++i)
                result(failures.TryGetValue(i, out int hr)
                    ? Outcome(patches[i], false, false, hr, "Download degli aggiornamenti tramite Windows Update non riuscito.")
                    : Outcome(patches[i], false, false, null, "Aggiornamento non installato. Download del gruppo incompleto."));
            throw new InvalidOperationException("Download di Windows Update incompleto. L’installazione degli aggiornamenti di Windows non è stata avviata.");
        }

        dynamic installer = ((dynamic)session).CreateUpdateInstaller();
        installer.Updates = collection;
        installer.ForceQuiet = true;
        installer.AllowSourcePrompts = false;
        beforeInstall();
        if ((bool)installer.IsBusy || (bool)installer.RebootRequiredBeforeInstallation)
            throw new InvalidOperationException("Windows Update è occupato o richiede un riavvio prima dell’installazione.");

        Report("Installazione", -1);
        dynamic installation;
        try
        {
            installation = WindowsUpdateJob.Run("Installazione degli aggiornamenti con Windows Update",
                (changed, done) => installer.BeginInstall(changed, done, null),
                job => installer.EndInstall(job), TimeSpan.FromHours(4), (p, i) => Report("Installazione", p, i));
        }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException)
        {
            foreach (var patch in patches)
                result(Outcome(patch, false, false, null, "Stato dell’installazione sconosciuto. Verificare Windows Update prima di continuare."));
            throw;
        }

        bool complete = (int)installation.ResultCode == Succeeded;
        bool batchRestart = (bool)installation.RebootRequired;
        for (int i = 0; i < offers.Count; ++i)
        {
            dynamic item = installation.GetUpdateResult(i);
            int status = item.ResultCode;
            bool ok = status == Succeeded;
            complete &= ok;
            var outcome = Outcome(patches[i], ok, (bool)item.RebootRequired, (int)item.HResult,
                ok ? "Windows Update ha segnalato che l’installazione è riuscita. In attesa della verifica locale." : "Installazione · " + DisplayText.Result(Status(status)));
            outcome.BatchRestart = batchRestart;
            result(outcome);
        }
        if (!complete) throw new InvalidOperationException("Installazione tramite Windows Update incompleta. Verificare i singoli risultati.");
    }

    private static ItemResult Outcome(Patch patch, bool success, bool restart, int? code, string message) => new()
    {
        Id = patch.Id, Name = patch.Title, Version = patch.Revision.ToString(CultureInfo.InvariantCulture),
        Success = success, Restart = restart, RequiredReview = !success,
        Code = code.HasValue ? $"0x{code.Value:X8}" : "", Message = message
    };

    public List<ItemResult> Verify(List<Patch> patches)
    {
        if (patches.Count == 0) return new();
        List<object> entries;
        try { entries = Search(Session(), "Type='Software' and IsInstalled=1", false); }
        catch (COMException unavailable) when (unavailable.ErrorCode == unchecked((int)0x80248014))
        {
            // The local service can be absent on a newly provisioned image. Do not
            // register a service, change the source or claim a successful verification.
            return patches.Select(p => Outcome(p, false, false, unavailable.ErrorCode,
                "0x80248014. Windows Update non riconosce il servizio configurato nel proprio archivio locale. " +
                "Controllare l’origine degli aggiornamenti e completare una ricerca prima di ripetere la verifica.")).ToList();
        }
        var installed = entries.ToLookup(x => (string)Id(((dynamic)x).Identity), x => (int)((dynamic)x).Identity.RevisionNumber);
        return patches.Select(patch =>
        {
            bool verified = installed[patch.Id].Contains(patch.Revision);
            return new ItemResult
            {
                Id = patch.Id, Name = patch.Title, Version = patch.Revision.ToString(CultureInfo.InvariantCulture),
                Success = verified, RequiredReview = !verified,
                Message = verified ? "Il catalogo locale di Windows Update conferma l’installazione della revisione." :
                    installed.Contains(patch.Id) ? "È installata solo una revisione diversa." :
                    "Il catalogo locale di Windows Update non ha potuto confermare l’installazione."
            };
        }).ToList();
    }

    private static string Status(int result) => result switch
    {
        0 => "Not started", 1 => "In progress", 2 => "Succeeded", 3 => "Succeeded with errors",
        4 => "Failed", 5 => "Aborted", _ => "Unknown"
    };

    public List<UpdateEvent> History()
    {
        dynamic searcher = ((dynamic)Session()).CreateUpdateSearcher();
        searcher.Online = false;
        int count = Math.Min(2000, (int)searcher.GetTotalHistoryCount());
        var history = new List<UpdateEvent>();
        if (count == 0) return history;
        foreach (dynamic entry in searcher.QueryHistory(0, count))
        {
            history.Add(new UpdateEvent
            {
                Id = Id(entry.UpdateIdentity), Revision = entry.UpdateIdentity.RevisionNumber,
                Utc = ((DateTime)entry.Date).Ticks, Title = entry.Title,
                Client = entry.ClientApplicationID, Code = $"0x{(int)entry.HResult:X8}",
                Operation = (int)entry.Operation switch { 1 => "Install", 2 => "Uninstall", _ => "Unknown" },
                Result = Status((int)entry.ResultCode)
            });
        }
        var successes = history.Where(e => e.Result == "Succeeded")
            .ToLookup(e => new { e.Id, e.Operation });
        foreach (var failed in history.Where(e => e.Result != "Succeeded"))
            failed.LaterSuccessUtc = successes[new { failed.Id, failed.Operation }]
                .Where(e => e.Utc > failed.Utc).Select(e => e.Utc).DefaultIfEmpty().Min();
        return history;
    }

    public List<string> Diagnose()
    {
        var host = new HostSnapshot();
        readState(host);
        var lines = new List<string>
        {
            $"Servizio di aggiornamento · {host.Source}", $"Riavvio in sospeso · {DisplayText.YesNo(host.PendingRestart)}",
            $"Programma di installazione occupato · {DisplayText.YesNo(host.Busy)}", $"Criterio di riavvio automatico rilevato · {DisplayText.YesNo(host.ForcedRestart)}"
        };
        lines.AddRange(host.Issues);
        lines.AddRange(host.Notes);
        if (host.PendingRestart) WindowsHost.Probe(lines, "Origine locale della richiesta di riavvio", () =>
        {
            var pending = Search(Session(), "RebootRequired=1", false);
            if (pending.Count == 0) lines.Add("Windows Update non ha identificato un aggiornamento specifico che richieda il riavvio.");
            foreach (dynamic entry in pending)
                lines.Add($"Riavvio richiesto · {entry.Title} ({Id(entry.Identity)}, revisione {entry.Identity.RevisionNumber})");
        });
        return lines;
    }

    private static void ReadDiagnostics(HostSnapshot host)
    {
        WindowsHost.ReadUpdateState(host);
        // Corroborating signals only. A pending rename does not establish which update ran.
        WindowsHost.Probe(host.Notes, "Operazioni sui file in sospeso", () =>
        {
            using var manager = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            var paths = manager?.GetValue("PendingFileRenameOperations") as string[];
            if (paths?.Any(s => !string.IsNullOrEmpty(s)) == true)
                host.Notes.Add("Rilevate operazioni sui file in sospeso. L’origine è sconosciuta.");
        });
        WindowsHost.Probe(host.Notes, "Nome computer", () =>
        {
            using var names = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName");
            using var current = names?.OpenSubKey("ActiveComputerName");
            using var planned = names?.OpenSubKey("ComputerName");
            if (current?.GetValue("ComputerName") is string active && planned?.GetValue("ComputerName") is string next &&
                !string.Equals(active, next, StringComparison.OrdinalIgnoreCase))
                host.Notes.Add("È in sospeso una modifica del nome del computer.");
        });
        WindowsHost.Probe(host.Notes, "Appartenenza al dominio", () =>
        {
            using var netlogon = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Netlogon");
            if (netlogon?.GetValue("JoinDomain") != null || netlogon?.GetValue("AvoidSpnSet") != null)
                host.Notes.Add("Potrebbe essere in sospeso una modifica dell’appartenenza al dominio.");
        });
    }
}
