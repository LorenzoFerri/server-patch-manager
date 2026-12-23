using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class WindowsUpdateTests
{
    public static void Run()
    {
        var source = new UpdateSourceDouble();
        var adapter = new WindowsUpdates(source.Create, host => host.PendingRestart = true);
        var server = new UpdateDouble { Title = "セキュリティ更新プログラム", EulaAccepted = false, EulaText = "Example terms" };
        var sql = new UpdateDouble { Title = "Aggiornamento di sicurezza", Product = "Microsoft SQL Server 2022" };
        source.Rows.AddRange(new[] { server, sql, new UpdateDouble { Title = "Windows Server 2019", Product = "Other" },
            new UpdateDouble { BrowseOnly = true }, new UpdateDouble { CanRequestUserInput = true },
            new UpdateDouble { Classification = Guid.NewGuid().ToString() }, new UpdateDouble { EulaAccepted = false } });

        var offers = adapter.Scan();
        Check.True(source.Online && source.Criteria.Contains("IsAssigned=1"), "Search requests assigned updates");
        Check.Equal(1033, source.UserLocale, "Session specifies a stable metadata locale");
        Check.True(offers[0].Allowed && !offers[0].Sql && offers[0].LicenseHash.Length == 64, "Server patch has a license digest");
        Check.True(offers[1].Allowed && offers[1].Sql, "SQL category is independent of the title");
        Check.True(offers.Skip(2).All(p => !p.Allowed && p.Reason.Length > 0), "Unknown, optional and interactive offers are blocked");
        Check.True(!server.EulaAccepted, "Search leaves the license untouched");

        var batch = offers.Take(2).ToList();
        void Install() => adapter.InstallAsync(batch, source.Progress.Add, source.Results.Add,
            () => source.Rechecked = true).GetAwaiter().GetResult();
        sql.RevisionNumber++;
        Check.Throws<InvalidOperationException>(Install, "New revision invalidates approval");
        Check.True(!server.EulaAccepted, "A change in the last item leaves earlier licenses untouched");
        sql.RevisionNumber--;
        server.EulaText += " changed";
        Check.Throws<InvalidOperationException>(() => adapter.Validate(batch), "Changed license blocks the batch");
        server.EulaText = "Example terms";
        sql.Impact = 2;
        Check.Throws<InvalidOperationException>(() => adapter.Validate(adapter.Scan().Take(2).ToList()), "Exclusive updates require a dedicated batch");
        sql.Impact = 0;
        sql.Product = "Windows Server 2019";
        Check.Throws<InvalidOperationException>(() => adapter.Validate(batch), "Product changes require a new approval");
        sql.Product = "Microsoft SQL Server 2022";
        sql.Title = "Sicherheitsupdate";
        adapter.Validate(batch);

        int cleaned = source.Cleaned;
        source.RebootRequired = true;
        source.RestartIndex = 1;
        Install();
        Check.True(server.EulaAccepted && source.Installed && source.Rechecked, "License and host checks precede install");
        Check.True(source.ForceQuiet && !source.AllowSourcePrompts, "No interactive installation");
        Check.True(source.Progress.Select(x => x.Percent).SequenceEqual(new[] { -1, 27, -1, 62 }), "Progress comes from notifications");
        Check.True(source.Progress[1].Message.Contains("1/2") && source.Progress[1].Message.Contains(batch[0].Title),
            "Download progress identifies the current patch");
        Check.True(source.Progress[3].Message.Contains("2/2") && source.Progress[3].Message.Contains(batch[1].Title),
            "Installation progress uses the zero-based WUA index");
        Check.True(source.Results.Count == 2 && source.Results.All(x => x.Success), "Each item gets a result");
        Check.True(source.Results.All(x => x.BatchRestart), "The batch restart is captured independently");
        Check.True(!source.Results[0].Restart && source.Results[1].Restart, "Only the requesting patch is marked for restart");
        Check.Equal(cleaned + 3, source.Cleaned, "Search, download and installation release their callbacks");

        sql.RevisionNumber++;
        var verification = adapter.Verify(batch);
        Check.True(!source.Online && source.Criteria.Contains("IsInstalled=1"), "Installed updates are verified locally");
        Check.True(verification[0].Success && verification[1].RequiredReview, "Another revision is not proof of installation");
        source.SearchError = unchecked((int)0x80248014);
        var unavailable = adapter.Verify(batch);
        Check.True(unavailable.Count == batch.Count && unavailable.All(outcome =>
            !outcome.Success && outcome.RequiredReview && outcome.Code == "0x80248014"),
            "An uninitialized local catalog cannot confirm any patch");
        Check.True(!source.Online, "A missing local service must not redirect to an online service");
        source.SearchError = unchecked((int)0x80070005);
        Check.Throws<System.Runtime.InteropServices.COMException>(() => adapter.Verify(batch),
            "An unrelated Windows Update error keeps its own identity");
        source.SearchError = 0;
        source.Rows.Clear();
        Check.True(adapter.Verify(batch).All(x => !x.Success), "Disappearing from the catalog does not confirm installation");
        Check.True(adapter.Diagnose().Any(x => x.Contains("non ha identificato")), "Unknown restart cause stays unknown");
        Check.Equal(0, adapter.History().Count, "An empty history needs no range query");

        source.Rows.Add(server);
        batch = adapter.Scan();
        source.Installed = false;
        server.IsDownloaded = false;
        Check.Throws<InvalidOperationException>(Install, "An incomplete item blocks the download batch");
        Check.True(!source.Installed && source.Results.Last().RequiredReview, "No install until all files are present");
        server.IsDownloaded = true;
        Check.Throws<InvalidOperationException>(() => adapter.InstallAsync(batch, source.Progress.Add, source.Results.Add,
            () => throw new InvalidOperationException("Window closed")).GetAwaiter().GetResult(), "Guard can reject after download");
        Check.True(!source.Installed, "Guard failure prevents installation");
        source.InstallResult = 3;
        Check.Throws<InvalidOperationException>(Install, "Partial success is reported");
        Check.True(!source.Results.Last().Success && source.Results.Last().RequiredReview, "Per-item failure survives an aggregate error");

        source.Events.Add(new UpdateSourceDouble.Event { UpdateIdentity = server });
        var entry = adapter.History().Single();
        Check.Equal(server.RevisionNumber, entry.Revision, "History includes the exact revision");
        Check.Equal("Uninstall", entry.Operation, "Uninstall is distinguished from installation");
        Check.Equal("0x80070005", entry.Code, "Negative HRESULT retains its bits");
        Check.Equal("Failed", entry.Result, "Failed history entry is not counted as a success");
        LegacyProducts();
        LateCompletion();
        ConcurrentProgress();
    }

    private static void LegacyProducts()
    {
        const string rollup = "28bc880e-0592-4cbf-8f95-c79b17911d5f";
        const string servicePack = "68c5b0a3-d1a6-4553-ae49-01d3a7827828";
        const string definitions = "e0789628-ce08-4437-be74-2495b842f43b";
        const string critical = "e6cf1350-c01b-414d-a61f-263d14d133b4";
        var source = new UpdateSourceDouble();
        var adapter = new WindowsUpdates(source.Create, _ => { });

        // Product and article pairs from the Microsoft Update Catalog. The localized
        // display text deliberately contains no clue about the product family.
        foreach (var example in new[]
        {
            new[] { "Windows Server 2008", "5012658" }, new[] { "Windows Server 2008 R2", "5021291" },
            new[] { "Windows Server 2012", "5071505" }, new[] { "Windows Server 2012 R2", "5055557" },
            new[] { "SQL Server 2008", "4057114" }, new[] { "SQL Server 2008 R2", "4057113" },
            new[] { "Microsoft SQL Server 2012", "4532098" }, new[] { "Microsoft SQL Server 2014", "4032542" }
        })
            source.Rows.Add(new UpdateDouble { Product = example[0], KBArticleIDs = new[] { example[1] }, Title = "更新プログラム" });

        source.Rows[4].EulaAccepted = false;
        source.Rows[4].EulaText = "Legacy SQL terms";
        var approved = adapter.Scan();
        Check.Equal(8, approved.Count, "The scan retains all legacy catalog entries");
        Check.True(approved.Take(4).All(p => p.Allowed && !p.Sql), "All four legacy server security rollups are eligible");
        Check.True(approved.Skip(4).All(p => p.Allowed && p.Sql), "Every legacy SQL product needs dedicated approval");
        Check.True(source.Criteria.Contains("IsAssigned=1") && source.Criteria.Contains("DeploymentAction='Installation'"),
            "Legacy products use the same WUA assignment and deployment criteria");
        Check.True(source.UserLocale == 1033 && !source.CanAutomaticallyUpgradeService,
            "Catalog language is stable and the search cannot upgrade the agent");
        var plan = new Job
        {
            BackupConfirmed = true, StartUtc = Timing.Minute, EndUtc = 61 * Timing.Minute, Updates = approved
        };
        Check.Throws<InvalidOperationException>(() => Safety.CheckPlan(plan, plan.StartUtc), "SQL approval remains mandatory");
        plan.SqlApproved = true;
        Check.Throws<InvalidOperationException>(() => Safety.CheckPlan(plan, plan.StartUtc), "SQL consent cannot replace license approval");
        plan.LicenseApproved = true;
        Safety.CheckPlan(plan, plan.StartUtc);
        adapter.Validate(approved);
        Check.True(!source.Rows[4].EulaAccepted, "Revalidating a consented plan never accepts the license");
        approved[4].Sql = false;
        Check.Throws<InvalidOperationException>(() => adapter.Validate(approved), "A legacy SQL offer cannot be reclassified as Windows");
        approved[4].Sql = true;
        source.Rows[0].RevisionNumber++;
        Check.Throws<InvalidOperationException>(() => adapter.Validate(approved), "A changed rollup revision requires fresh approval");

        source.Rows.Clear();
        source.Rows.AddRange(new[]
        {
            new UpdateDouble { Product = "SQL Server 2008 R2", Classification = critical },
            new UpdateDouble { Product = "Windows Server 2008 R2", Classification = rollup },
            new UpdateDouble { Product = "SQL Server 2008", Classification = servicePack },
            new UpdateDouble { Product = "Microsoft SQL Server 2012", Classification = definitions },
            new UpdateDouble { Product = "Windows Server 2012 R2", BrowseOnly = true },
            new UpdateDouble { Product = "Windows Server 2012", DeploymentAction = 4 },
            new UpdateDouble { Product = "Windows Server 2012 R2 Preview" },
            new UpdateDouble { Product = "SQL Server 2008 R2 Reporting Services" },
            new UpdateDouble { Product = "Windows Server 2008", OtherProduct = "SQL Server 2008" },
            new UpdateDouble { Product = "Windows 7", Title = "Windows Server 2008 R2 Security Monthly Quality Rollup" }
        });
        var filtered = adapter.Scan();
        Check.True(filtered[0].Allowed && filtered[0].Sql, "A critical SQL update retains the SQL approval requirement");
        Check.True(filtered.Skip(1).All(p => !p.Allowed), "Optional, mixed, near-match and non-security legacy offers stay excluded");
    }

    private static void LateCompletion()
    {
        // No waiting for the job: a sub-millisecond deadline gives WaitAny a zero budget.
        using var released = new ManualResetEventSlim();
        var job = new UpdateSourceDouble { Released = released };
        UpdateNotification finish = null;
        UpdateNotification report = null;
        int writes = 0;
        Check.Throws<TimeoutException>(() => WindowsUpdateJob.Run("Unresponsive worker",
            (changed, done) => { report = changed; finish = done; return job; },
            _ => job, TimeSpan.FromTicks(1), (_, _) => writes++),
            "An unresponsive job cannot hold the caller indefinitely");
        Check.True(!released.IsSet, "Never block in CleanUp while an operation is in flight");
        report.Invoke(job, new UpdateSourceDouble.ProgressArgs(99, 0));
        Check.Equal(0, writes, "Late progress cannot overwrite a timeout");
        finish.Invoke(job, null);
        Check.True(released.Wait(TimeSpan.FromSeconds(5)), "Late completion releases the callback");
    }

    private static void ConcurrentProgress()
    {
        using var writing = new ManualResetEventSlim();
        using var allowWrite = new ManualResetEventSlim();
        using var cleaned = new ManualResetEventSlim();
        var job = new UpdateSourceDouble { Released = cleaned };
        var args = new UpdateSourceDouble.ProgressArgs(90, 0);
        int writes = 0;
        UpdateNotification report = null;
        Task callback = null;
        var operation = Task.Run(() =>
        {
            WindowsUpdateJob.Run("Concurrent progress", (changed, done) =>
            {
                report = changed;
                callback = Task.Run(() => changed.Invoke(job, args));
                if (!writing.Wait(TimeSpan.FromSeconds(5))) throw new Exception("Observer did not start");
                done.Invoke(job, null);
                return job;
            }, _ => job, TimeSpan.FromSeconds(10), (_, _) =>
            {
                writing.Set();
                allowWrite.Wait();
                Interlocked.Increment(ref writes);
            });
            return Volatile.Read(ref writes);
        });
        try
        {
            Check.True(cleaned.Wait(TimeSpan.FromSeconds(10)), "Completion runs independently of the progress callback");
            Check.True(!operation.IsCompleted, "The journal cannot return while its observer is writing");
        }
        finally { allowWrite.Set(); }
        Check.Equal(1, operation.GetAwaiter().GetResult(), "The active write completes before the operation returns");
        callback.GetAwaiter().GetResult();
        report.Invoke(job, args);
        Check.Equal(1, writes, "No observer writes after a successful return");
    }
}

// Public doubles expose the same late-bound member names that COM automation uses.
public sealed class UpdateDouble
{
    public UpdateDouble Identity => this;
    public string UpdateID { get; } = Guid.NewGuid().ToString();
    public int RevisionNumber { get; set; } = 7;
    public string Title { get; set; } = "Update";
    public string[] KBArticleIDs { get; set; } = new[] { "1234" };
    public string Product { get; set; } = "Windows Server 2019";
    public string OtherProduct { get; set; }
    public string Classification { get; set; } = "0fa1201d-4330-4fa8-8ae9-b877473b6441";
    public IEnumerable<UpdateDouble> Categories
    {
        get
        {
            yield return new UpdateDouble { Type = "Product", Product = Product };
            if (OtherProduct != null) yield return new UpdateDouble { Type = "Product", Product = OtherProduct };
            yield return new UpdateDouble { Type = "UpdateClassification", Classification = Classification };
        }
    }
    public string Type { get; set; }
    public string Name => Product;
    public string CategoryID => Classification;
    public UpdateDouble InstallationBehavior => this;
    public int Impact { get; set; }
    public bool CanRequestUserInput { get; set; }
    public bool BrowseOnly { get; set; }
    public bool CanRequireSource => false;
    public int DeploymentAction { get; set; } = 1;
    public bool EulaAccepted { get; set; } = true;
    public string EulaText { get; set; } = "";
    public void AcceptEula() => EulaAccepted = true;
    public bool IsDownloaded { get; set; } = true;
}

public sealed class UpdateSourceDouble
{
    public readonly List<UpdateDouble> Rows = new();
    public readonly List<ProgressEvent> Progress = new();
    public readonly List<ItemResult> Results = new();
    public readonly List<Event> Events = new();
    public ManualResetEventSlim Released { get; set; }
    public string Criteria { get; private set; }
    public bool Rechecked { get; set; }
    public bool Installed { get; set; }
    public int InstallResult { get; set; } = 2;
    public int Cleaned { get; private set; }
    public bool Online { get; set; }
    public string ClientApplicationID { get; set; }
    public int UserLocale { get; set; }
    public bool CanAutomaticallyUpgradeService { get; set; }
    public bool IncludePotentiallySupersededUpdates { get; set; }
    public bool IsBusy => false;
    public bool RebootRequiredBeforeInstallation => false;
    public bool ForceQuiet { get; set; }
    public bool AllowSourcePrompts { get; set; } = true;
    public object Updates { get; set; }

    public object Create(string name) => name switch
    {
        "Session" => this, "UpdateColl" => new List<UpdateDouble>(), _ => throw new NotSupportedException()
    };
    public object CreateUpdateSearcher() => this;
    public object CreateUpdateDownloader() => this;
    public object CreateUpdateInstaller() => this;
    public int GetTotalHistoryCount() => Events.Count;
    public List<Event> QueryHistory(int start, int count) => Events.GetRange(start, count);
    public object BeginSearch(string criteria, UpdateNotification done, object state)
    {
        Criteria = criteria;
        Updates = Rows;
        done.Invoke(this, null);
        return this;
    }
    public int SearchError;
    public object EndSearch(object job) => SearchError == 0 ? this :
        throw new System.Runtime.InteropServices.COMException("Local catalog error", SearchError);
    public object BeginDownload(UpdateNotification changed, UpdateNotification done, object state)
    {
        changed.Invoke(this, new ProgressArgs(27, 0));
        done.Invoke(this, null);
        return this;
    }
    public object EndDownload(object job) => this;
    public object BeginInstall(UpdateNotification changed, UpdateNotification done, object state)
    {
        if (!Rechecked) throw new Exception("Host guard skipped");
        Installed = true;
        changed.Invoke(this, new ProgressArgs(62, 1));
        done.Invoke(this, null);
        return this;
    }
    public object EndInstall(object job) => this;
    public int ResultCode => Installed ? InstallResult : 2;
    public bool RebootRequired { get; set; }
    public int RestartIndex { get; set; } = -1;
    public object GetUpdateResult(int index) => new UpdateSourceDouble
    {
        Installed = Installed, InstallResult = InstallResult, RebootRequired = index == RestartIndex
    };
    public int HResult => 0;
    public void CleanUp()
    {
        Cleaned++;
        Released?.Set();
    }

    public sealed class Event
    {
        public UpdateDouble UpdateIdentity { get; set; }
        public string Title => UpdateIdentity.Title;
        public string ClientApplicationID => "History fixture";
        public DateTime Date => new(2026, 1, 1);
        public int HResult => unchecked((int)0x80070005);
        public int Operation => 2;
        public int ResultCode => 4;
    }

    public sealed class ProgressArgs
    {
        public ProgressArgs(int percent, int index)
        {
            PercentComplete = percent;
            CurrentUpdateIndex = index;
        }
        public ProgressArgs Progress => this;
        public int PercentComplete { get; }
        public int CurrentUpdateIndex { get; }
    }
}
