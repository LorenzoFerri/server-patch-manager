using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
        Install();
        Check.True(server.EulaAccepted && source.Installed && source.Rechecked, "License and host checks precede install");
        Check.True(source.ForceQuiet && !source.AllowSourcePrompts, "No interactive installation");
        Check.True(source.Progress.Select(x => x.Percent).SequenceEqual(new[] { -1, 27, -1, 62 }), "Progress comes from notifications");
        Check.True(source.Results.Count == 2 && source.Results.All(x => x.Success), "Each item gets a result");
        Check.Equal(cleaned + 3, source.Cleaned, "Search, download and installation release their callbacks");

        sql.RevisionNumber++;
        var verification = adapter.Verify(batch);
        Check.True(!source.Online && source.Criteria.Contains("IsInstalled=1"), "Installed updates are verified locally");
        Check.True(verification[0].Success && verification[1].RequiredReview, "Another revision is not proof of installation");
        source.Rows.Clear();
        Check.True(adapter.Verify(batch).All(x => !x.Success), "Disappearing from the catalog does not confirm installation");
        Check.True(adapter.Diagnose().Any(x => x.Contains("did not identify")), "Unknown restart cause stays unknown");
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
        LateCompletion();
    }

    private static void LateCompletion()
    {
        // No waiting for the job: a sub-millisecond deadline gives WaitAny a zero budget.
        using var released = new ManualResetEventSlim();
        var job = new UpdateSourceDouble { Released = released };
        UpdateNotification finish = null;
        Check.Throws<TimeoutException>(() => WindowsUpdateJob.Run("Unresponsive worker",
            (_, done) => { finish = done; return job; }, _ => job, TimeSpan.FromTicks(1), null),
            "An unresponsive job cannot hold the caller indefinitely");
        Check.True(!released.IsSet, "Never block in CleanUp while an operation is in flight");
        finish.Invoke(job, null);
        Check.True(released.Wait(TimeSpan.FromSeconds(5)), "Late completion releases the callback");
    }
}

// Public doubles expose the same late-bound member names that COM automation uses.
public sealed class UpdateDouble
{
    public UpdateDouble Identity => this;
    public string UpdateID { get; } = Guid.NewGuid().ToString();
    public int RevisionNumber { get; set; } = 7;
    public string Title { get; set; } = "Update";
    public string[] KBArticleIDs => new[] { "1234" };
    public string Product { get; set; } = "Windows Server 2019";
    public string Classification { get; set; } = "0fa1201d-4330-4fa8-8ae9-b877473b6441";
    public UpdateDouble[] Categories => new[] { new UpdateDouble { Type = "Product", Product = Product },
        new UpdateDouble { Type = "UpdateClassification", Classification = Classification } };
    public string Type { get; set; }
    public string Name => Product;
    public string CategoryID => Classification;
    public UpdateDouble InstallationBehavior => this;
    public int Impact { get; set; }
    public bool CanRequestUserInput { get; set; }
    public bool BrowseOnly { get; set; }
    public bool CanRequireSource => false;
    public int DeploymentAction => 1;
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
    public object EndSearch(object job) => this;
    public object BeginDownload(UpdateNotification changed, UpdateNotification done, object state)
    {
        changed.Invoke(this, new ProgressArgs(27));
        done.Invoke(this, null);
        return this;
    }
    public object EndDownload(object job) => this;
    public object BeginInstall(UpdateNotification changed, UpdateNotification done, object state)
    {
        if (!Rechecked) throw new Exception("Host guard skipped");
        Installed = true;
        changed.Invoke(this, new ProgressArgs(62));
        done.Invoke(this, null);
        return this;
    }
    public object EndInstall(object job) => this;
    public int ResultCode => Installed ? InstallResult : 2;
    public bool RebootRequired => false;
    public int HResult => 0;
    public object GetUpdateResult(int index) => this;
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
        public ProgressArgs(int percent) => PercentComplete = percent;
        public ProgressArgs Progress => this;
        public int PercentComplete { get; }
    }
}
