using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class StoreTests
{
    public static void Run()
    {
        string parent = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "server-patch-store-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            if (windows)
            {
                using var user = WindowsIdentity.GetCurrent();
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    Check.Throws<UnauthorizedAccessException>(() => StoreDirectory.Create(parent),
                        "An unprivileged user directory cannot serve as the machine store");
                    Console.WriteLine("Store integration checks require an elevated Windows runner.");
                    return;
                }
            }
            var store = new FileStore(Path.Combine(parent, "Machine"));
            string id = Guid.NewGuid().ToString("N");
            Check.Throws<InvalidDataException>(() => store.Load("../other"), "No arbitrary job paths");
            Check.Throws<InvalidDataException>(() => store.Lease(""), "No empty job leases");
            using (store.Acquire())
            {
                Check.Throws<IOException>(() => store.Acquire(), "Only one coordinator can commit");
                using (store.Lease(id))
                    Check.Throws<IOException>(() => store.Lease(id), "Only one worker per job");
            }
            using (store.Lease(id)) { }
            using (store.Acquire()) { }

            var job = new Job
            {
                Id = id, OperatorSid = "S-1-5-21-1-2-3-1001", Host = "Fixture", Phase = Phase.Running,
                Status = "Localized test <script> & \"text\"",
                StartUtc = DateTime.UtcNow.Ticks, UpdatedUtc = DateTime.UtcNow.Ticks
            };
            job.Log.Add("Sensitive details");
            job.Baseline.Guests.Add(new Guest { OperationalStatus = { 2, 32772 } });
            job.Results.Add(new ItemResult { Name = "Package", Code = "0x80240016", Message = "Sensitive details" });

            var notice = new TaskCompletionSource<bool>();
            using (store.Watch(() => notice.TrySetResult(true)))
            {
                store.Save(job);
                Check.True(notice.Task.Wait(TimeSpan.FromSeconds(5)), "A committed document signals readers");
            }
            var first = store.Load(id);
            Check.Equal(job.StartUtc, first.StartUtc, "Preserve exact UTC ticks");
            Check.Equal(32772, first.Baseline.Guests.Single().OperationalStatus.Last(), "Persist complete VM state");
            Check.Equal(job.Status, first.Status, "Round-trip operator text");

            string file = Path.Combine(store.Root, "Jobs", id + ".json");
            Check.Throws<IOException>(() => StoreJson.Commit(file, stream =>
            {
                stream.WriteByte(42);
                throw new IOException("Simulated failed write");
            }), "A partial write is not a new state");
            Check.Equal(Phase.Running, store.Load(id).Phase, "A failed write leaves the prior job readable");
            job.Phase = Phase.Completed;
            using (var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                store.Save(job);
                using var snapshot = new StreamReader(reader);
                Check.True(snapshot.ReadToEnd().Contains(job.Id), "Readers can finish a snapshot during replacement");
            }
            var secondProcess = new FileStore(store.Root);
            Check.Equal(Phase.Completed, secondProcess.History().Single().Phase, "One durable terminal snapshot");
            // An operator can refresh History while a worker publishes progress.
            // Every read must see a full revision, never a disappearing file.
            if (windows)
            {
                using var start = new System.Threading.Barrier(3);
                void ReadSnapshots()
                {
                    start.SignalAndWait();
                    for (int i = 0; i < 40; ++i)
                        if (secondProcess.History().Single().Id != id || secondProcess.Load(id).Phase != Phase.Completed)
                            throw new InvalidDataException("Lost a session during publication.");
                }
                Parallel.Invoke(ReadSnapshots, ReadSnapshots, () =>
                {
                    start.SignalAndWait();
                    for (int i = 0; i < 20; ++i) store.Save(job);
                });
                Console.WriteLine("Concurrent Windows session publication and history reads passed.");
            }
            Check.Equal(0, Directory.GetFiles(Path.Combine(store.Root, "Jobs"), "*.tmp").Length,
                "Clean up failed temporary writes");

            Profiles(store, parent);
            Render(store, parent, job);
            if (windows)
            {
                string test = Path.Combine(store.Root, "acl-fixture");
                using (StoreDirectory.CreateFile(test)) { }
                StoreDirectory.VerifyFile(test);
                var acl = File.GetAccessControl(test);
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(
                    WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
                File.SetAccessControl(test, acl);
                Check.Throws<UnauthorizedAccessException>(() => StoreDirectory.VerifyFile(test),
                    "Reject machine files with an unexpected access grant");
            }
        }
        finally { Directory.Delete(parent, true); }
    }

    static void Profiles(FileStore store, string parent)
    {
        var settings = store.ReadSettings();
        settings.StartHour = 7;
        const string product = "spm.googlechrome.x64.msi";
        settings.Policies.Add(product, new Policy { Good = "1.0.0", Bad = { "2.0.0" } });
        store.SaveSettings(settings);
        Check.Equal(7, store.ReadSettings().StartHour, "Persist settings");
        Check.Equal("2.0.0", store.ReadSettings().Policies[product].Bad.Single(),
            "Persist version suspensions");
        string profile = Path.Combine(parent, "profile.json");
        settings.StartHour = 12;
        settings.StartMinute = 30;
        settings.ReserveGb = 15;
        settings.Exclusions.Add("firefox");
        settings.Policies[product].Good = "1.5.0";
        store.ExportSettings(settings, profile);
        string portable = File.ReadAllText(profile);
        Check.True(!portable.Contains(product) && !portable.Contains("Policies"), "Keep version policies out of portable profiles");
        var imported = store.ImportSettings(profile);
        Check.Equal(12, imported.StartHour, "Load a portable schedule");
        Check.Equal(30, imported.StartMinute, "Transfer schedule minutes");
        Check.Equal(15, imported.ReserveGb, "Transfer disk reserve");
        Check.Equal("firefox", imported.Exclusions.Single(), "Transfer exclusions");
        Check.Equal("1.0.0", imported.Policies[product].Good, "Keep local version approvals");
        if (File.Exists("ServerPatch.sln"))
        {
            var sample = store.ImportSettings(Path.Combine("examples", "profile.json"));
            Check.Equal(22, sample.StartHour, "Import the documented sample profile");
        }
        File.WriteAllText(profile, portable.Replace("\"Schema\":1", "\"Schema\":2"));
        Check.Throws<InvalidDataException>(() => store.ImportSettings(profile), "Reject incompatible profile versions");
        Check.Equal(7, store.ReadSettings().StartHour, "Import is separate from commit");
        Check.Throws<IOException>(() => store.ExportSettings(settings, profile), "No silent profile overwrite");
    }

    static void Render(FileStore store, string parent, Job job)
    {
        var reports = new Reports(store.Root);
        job.Apps.Add(new AppChange
        {
            Before = new AppInfo { Name = "Example", ProductId = "7zip", Version = "1.0", Architecture = "x64" },
            Target = new PackageInfo { Id = "spm.7zip.x64.exe", Version = "2.0" }
        });
        job.Apps.Add(new AppChange
        {
            IsInstall = true, Before = new AppInfo { Name = "WinMerge", ProductId = "winmerge", Architecture = "x64" },
            Target = new PackageInfo { Id = "spm.winmerge.x64.exe", Version = "2.16.60" }
        });
        string html = reports.Write(job);
        string document = File.ReadAllText(html);
        Check.True(document.Contains("lang=\"it\"") && document.Contains("Fixture / Completata")
            && document.Contains("Riavvio necessario No") && document.Contains("Risultati"),
            "Italian report labels independent of process culture");
        Check.True(System.Net.WebUtility.HtmlDecode(document).Contains("Example 1.0 → 2.0 · x64 · spm.7zip.x64.exe"),
            "Display application versions and architecture");
        Check.True(System.Net.WebUtility.HtmlDecode(document).Contains("WinMerge Nuova installazione · 2.16.60"),
            "Distinguish new installations from updates in the report");
        Check.True(document.Contains("&lt;script&gt;") && !document.Contains("<script>"), "Escape report fields");
        Check.True(File.ReadAllText(Path.ChangeExtension(html, ".txt")).Contains(job.Status),
            "Preserve literal text in plain report");
        Check.True(File.ReadAllText(Path.ChangeExtension(html, ".json")).Contains(job.Id),
            "Export complete machine-readable report");
        reports.Export(job, parent, false);
        string bundle = Path.Combine(parent, "ServerPatch-" + job.Id);
        Check.True(File.Exists(Path.Combine(bundle, "report.html")), "Export the report bundle");
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var exporter = WindowsIdentity.GetCurrent();
            StoreDirectory.VerifyDirectory(bundle, exporter.User);
            var expected = exporter.IsSystem ? FileSystemRights.FullControl :
                FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
            foreach (string name in new[] { "report.html", "report.txt", "report.json" })
            {
                var acl = File.GetAccessControl(Path.Combine(bundle, name));
                var inherited = acl.GetAccessRules(false, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
                Check.True(inherited.Any(rule => rule.IdentityReference.Equals(exporter.User) &&
                    rule.AccessControlType == AccessControlType.Allow && rule.FileSystemRights == expected),
                    name + " inherits read access for the exporting user");
            }
        }
        reports.Export(job, parent, true);
        using (var zip = ZipFile.OpenRead(Directory.GetFiles(parent, "*.zip").Single()))
        using (var reader = new StreamReader(zip.Entries.Single().Open()))
        {
            string reduced = reader.ReadToEnd();
            Check.True(reduced.Contains("Stato Completata") && reduced.Contains("Operazione riuscita No"),
                "Italian diagnostic output uses readable phase and Boolean labels");
            Check.True(reduced.Contains("winmerge Nuova installazione · 2.16.60"), "New installation in reduced report");
            Check.True(reduced.Contains("80240016") && !reduced.Contains(job.Host) &&
                !reduced.Contains(job.Log[0]) && !reduced.Contains("Package"), "Reduced diagnostics omit identifying fields");
        }
        File.Delete(html);
        Directory.CreateDirectory(html);
        Check.Throws<IOException>(() => reports.Write(job), "Report destination is unavailable");
        Check.Equal(Phase.Completed, store.Load(job.Id).Phase, "Reports cannot change job state");
    }
}
