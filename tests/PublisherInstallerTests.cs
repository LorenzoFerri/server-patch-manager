using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;
using RunningProcess = ServerPatch.Windows.PublisherInstaller.RunningProcess;

namespace ServerPatch.Tests;

internal static class PublisherInstallerTests
{
    private const string Source = "https://www.7-zip.org/a/7z2501-x64.exe";
    private const string Release = "https://github.com/ip7z/7zip/releases/download/25.01/7z2501-x64.exe";

    private sealed class Endpoint : HttpMessageHandler
    {
        public int Calls;
        public Func<Uri, HttpResponseMessage> Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Reply(request.RequestUri));
        }
    }

    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) }
    };

    private static HttpResponseMessage Download(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    public static void Run()
    {
        var msi = new AppInfo { ProductId = "7zip", Installer = "msi", Architecture = "x64" };
        var file = Path.Combine(Path.GetTempPath(), "test folder", "installer.msi");
        var command = PublisherInstaller.Command(msi, file);
        Check.True(command.FileName == Path.Combine(Environment.SystemDirectory, "msiexec.exe") &&
            command.Arguments == $"/i \"{file}\" {OnlineRules.Arguments(msi)}" && !command.UseShellExecute,
            "MSI uses the native system executable and one quoted path");

        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("Publisher staging checks require an elevated Windows runner.");
                return;
            }
        }
        var root = StoreDirectory.Create(Path.Combine(Path.GetTempPath(), "Publisher tests " + Guid.NewGuid().ToString("N")));
        try
        {
            Archive(root);
            Exercise(root);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT &&
                Array.IndexOf(Environment.GetCommandLineArgs(), "--windows") >= 0)
                VerifyNativeChildCompletion(root);
        }
        finally { Directory.Delete(root, true); }
    }

    private const string EventPrefix = "ServerPatchInstallerTest-";

    // Use the same test executable for both generations. PowerShell is optional
    // on Server 2008 and the installer itself does not depend on it.
    internal static int RunProcessFixture(bool launcher, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return 87;
        if (launcher)
        {
            using var child = Process.Start(new ProcessStartInfo
            {
                FileName = typeof(PublisherInstallerTests).Assembly.Location,
                Arguments = "--signal-test-event " + id,
                UseShellExecute = false, CreateNoWindow = true
            });
            return 37;
        }
        using var done = EventWaitHandle.OpenExisting(EventPrefix + id);
        return done.Set() ? 0 : 1;
    }

    private static void VerifyNativeChildCompletion(string root)
    {
        // The launcher exits immediately. Only its separate child signals completion.
        string id = Guid.NewGuid().ToString("N");
        using var done = new EventWaitHandle(false, EventResetMode.ManualReset, EventPrefix + id);
        var command = new ProcessStartInfo
        {
            FileName = typeof(PublisherInstallerTests).Assembly.Location,
            Arguments = "--launch-test-child " + id,
            WorkingDirectory = root,
            UseShellExecute = false, CreateNoWindow = true
        };
        Check.Equal(37, InstallerProcess.Run(command), "Preserve the launcher's exit code");
        Check.True(done.WaitOne(0), "Wait for the child process even after the launcher exits");
    }

    private static void Archive(string root)
    {
        var image = File.ReadAllBytes(typeof(PublisherInstallerTests).Assembly.Location);
        var target = new PackageInfo
        {
            Id = "spm.7zip.x64.exe", Version = "25.01", Hash = Hash(image), Source = Source, FileName = "installer.exe"
        };
        var app = new AppInfo { Name = "7-Zip", ProductId = "7zip", Installer = "exe", Architecture = "x64" };
        var change = new AppChange { Before = app, Target = target };
        var endpoint = new Endpoint { Reply = _ => Download(image) };
        using var client = new HttpClient(endpoint);
        var path = Path.Combine(root, "archive.part");
        const long reserve = 10L << 30;
        int admissions = 0, launches = 0, checks = 0, copies = 0;
        Func<long> space = () => reserve;
        var installer = new PublisherInstaller(root, client, (_, command) =>
        {
            launches++;
            Check.Equal(1, admissions, "Archived installation must be admitted");
            StoreDirectory.VerifyFile(command.FileName);
            Check.Throws<IOException>(() => File.OpenWrite(command.FileName).Dispose(), "Archived copy stays locked");
            return 0;
        }, findProcesses: _ => Array.Empty<RunningProcess>(), availableBytes: file =>
        {
            Check.Equal(path, file, "Check the destination volume");
            return space();
        });

        void Fetch(CancellationToken token = default) =>
            installer.DownloadVerifiedAsync(app, target, path, 10, token).GetAwaiter().GetResult();
        Check.Throws<OperationCanceledException>(() => Fetch(new CancellationToken(true)), "Cancel before contacting the publisher");
        Check.Throws<IOException>(() => Fetch(), "Refuse a full disk before the HTTP request");
        Check.Equal(0, endpoint.Calls, "No network work when the request cannot start");
        space = () => reserve + image.Length - 1;
        Check.Throws<IOException>(() => Fetch(), "Check the announced content length before staging");
        Check.True(!File.Exists(path), "Insufficient space must not create an output file");

        int probes = 0;
        space = () => ++probes <= 2 ? reserve + image.Length : reserve;
        Check.Throws<IOException>(() => Fetch(), "Refuse a chunk if space disappears during transfer");
        Check.Equal(0L, new FileInfo(path).Length, "Check disk reserve before writing the chunk");
        File.Delete(path);
        space = () => reserve + image.Length;
        using (var cancel = new CancellationTokenSource())
        {
            endpoint.Reply = _ => { cancel.Cancel(); return Download(image); };
            Check.Throws<OperationCanceledException>(() => Fetch(cancel.Token), "Distinguish user cancellation from timeout");
            Check.True(!File.Exists(path), "A cancelled response is never staged");
        }

        endpoint.Reply = _ => Download(image);
        target.Hash = new string('0', 64);
        Check.Throws<InvalidDataException>(() => Fetch(), "The archive download must match its trusted hash");
        File.Delete(path);
        target.Hash = Hash(image);
        Fetch();
        StoreDirectory.VerifyFile(path);
        Check.Throws<IOException>(() => Fetch(), "Do not replace an existing file");
        using (var staged = File.OpenRead(path))
        {
            staged.Position = staged.Length;
            PublisherInstaller.Verify(staged, app.Installer, target.Hash);
            Check.Throws<OperationCanceledException>(() => PublisherInstaller.Verify(staged, app.Installer, target.Hash,
                new CancellationToken(true)), "Honour cancellation when checking archived content");
        }

        int requests = endpoint.Calls;
        endpoint.Reply = _ => throw new Exception("No HTTP requests are allowed for archive installs");
        ItemResult Apply(Action<string> copy) => installer.ApplyAsync(change, null, () => admissions++, () => checks++, copy)
            .GetAwaiter().GetResult();
        void Copy(string destination)
        {
            copies++;
            using var source = File.OpenRead(path);
            using var output = StoreDirectory.CreateFile(destination);
            source.CopyTo(output);
        }
        Check.Throws<InvalidDataException>(() => Apply(Copy), "Online approval cannot select a local file");
        target.FromArchive = true;
        Check.Throws<InvalidDataException>(() => Apply(null), "Archive approval cannot start an online installation");
        Check.Throws<InvalidDataException>(() => Fetch(), "Archive metadata cannot be downloaded as an online release");
        Check.Equal(0, copies, "Reject a mismatch before invoking the copy callback");
        Check.Throws<InvalidDataException>(() => Apply(destination =>
        {
            using var output = StoreDirectory.CreateFile(destination);
            output.WriteByte(0);
        }), "Re-hash the actual staged file after the copy");
        Check.True(admissions == 0 && launches == 0 && checks == 0, "Reject tampering before the installation boundary");
        var result = Apply(Copy);
        Check.True(result.Success && copies == 1 && launches == 1 && checks == 1 && endpoint.Calls == requests,
            "Install and verify a valid archived file exactly once without accessing the network");
        Check.True(File.Exists(path) && Directory.GetFileSystemEntries(root).Length == 1,
            "Clean the staged copy without removing the source");
        File.Delete(path);
    }

    private static void Exercise(string root)
    {
        // Reuse the harness as PE data. No live HTTP request or process launch.
        var image = File.ReadAllBytes(typeof(PublisherInstallerTests).Assembly.Location);
        var target = new PackageInfo
        {
            Id = "7zip.7zip", Version = "25.01", Hash = Hash(image), Source = Source, FileName = "installer.exe"
        };
        var app = new AppInfo { Name = "7-Zip", ProductId = "7zip", Installer = "exe", Architecture = "x64" };
        var change = new AppChange { Before = app, Target = target };
        var endpoint = new Endpoint();
        using var client = new HttpClient(endpoint);
        int admissions = 0, launches = 0, checks = 0, exit = 3010;
        string staged = null;
        var installer = new PublisherInstaller(root, client, (productId, start) =>
        {
            launches++;
            staged = start.FileName;
            Check.Equal(app.ProductId, productId, "Route by approved product identity");
            Check.Equal(launches, admissions, "Guard runs before every launch");
            Check.True(!start.UseShellExecute && start.CreateNoWindow && start.Arguments == OnlineRules.Arguments(app)
                && start.FileName == Path.Combine(start.WorkingDirectory, "installer.exe"), "Only locally configured switches");
            StoreDirectory.VerifyFile(start.FileName);
            Check.Throws<IOException>(() => File.OpenWrite(start.FileName).Dispose(), "Read lock excludes writers");
            if (exit < 0) throw new IOException("Uncertain process outcome");
            return exit;
        });
        void VerifyInstalled()
        {
            checks++;
            // The execution lease is released, but cleanup has not yet started.
            using var released = File.Open(staged, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        ItemResult Apply() => installer.ApplyAsync(change, null, () => admissions++, VerifyInstalled).GetAwaiter().GetResult();
        void Blocked()
        {
            Check.Throws<InvalidDataException>(() => Apply(), "Reject unsafe installer input");
            Check.True(admissions == 0 && launches == 0 && Directory.GetFileSystemEntries(root).Length == 0,
                "Invalid data never reach the maintenance boundary or leave staging files");
        }

        target.FileName = "../installer.exe";
        Blocked();
        target.FileName = "installer.exe";
        target.Hash = new string('z', 64);
        Blocked();
        target.Hash = Hash(image);
        target.Source = "http://www.7-zip.org/a/7z2501-x64.exe";
        Blocked();
        target.Source = Source;
        client.DefaultRequestHeaders.Add("Cookie", "test=1");
        Check.Throws<InvalidOperationException>(() => Apply(), "Keep credentials off publisher hosts");
        client.DefaultRequestHeaders.Remove("Cookie");
        Check.Equal(0, endpoint.Calls, "Reject untrusted inputs before download");
        foreach (var url in new[] { "http://www.7-zip.org/unsafe", "https://example.org/installer.exe",
            "https://user:pass@www.7-zip.org/installer.exe", "https://127.0.0.1/installer.exe" })
        {
            int initial = endpoint.Calls;
            endpoint.Reply = _ => Redirect(url);
            Blocked();
            Check.Equal(initial + 1, endpoint.Calls, "Never follow a rejected redirect");
        }
        endpoint.Reply = _ => Redirect(Source);
        Blocked();
        endpoint.Reply = _ => throw new HttpRequestException("Transport failure");
        Check.True(Check.Throws<IOException>(() => Apply(), "Transport error").Message.Contains("Verifica rete"),
            "Provide local connection guidance independent of the OS language");
        endpoint.Reply = _ => new HttpResponseMessage(HttpStatusCode.PartialContent);
        Check.True(Check.Throws<IOException>(() => Apply(), "Partial response").Message.Contains("206"),
            "Keep the HTTP status for troubleshooting");
        endpoint.Reply = _ => Download(Array.Empty<byte>());
        Blocked();
        foreach (long length in new[] { image.Length + 1L, (1L << 30) + 1 })
        {
            endpoint.Reply = _ =>
            {
                var response = Download(image);
                response.Content.Headers.ContentLength = length;
                return response;
            };
            Blocked();
        }
        endpoint.Reply = _ => Download(image);
        target.Hash = new string('0', 64);
        Blocked();
        foreach (var invalid in new[] { new byte[120], File.ReadAllBytes(typeof(PublisherInstaller).Assembly.Location) })
        {
            target.Hash = Hash(invalid);
            endpoint.Reply = _ => Download(invalid);
            Blocked();
        }

        target.Hash = Hash(image);
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            target.Source = Source.Replace(".exe", ".msi");
            app.Installer = "msi";
            target.FileName = "installer.msi";
            endpoint.Reply = _ => Download(image);
            Blocked();
            target.Source = Source;
            app.Installer = "exe";
            target.FileName = "installer.exe";
        }
        endpoint.Reply = url => url.AbsoluteUri == Source ? Redirect(Release) : Download(image);
        Check.Throws<ArgumentNullException>(() => installer.ApplyAsync(change, null, () => admissions++, null)
            .GetAwaiter().GetResult(), "Require the inventory check before installation");
        Check.Throws<InvalidOperationException>(() => installer.ApplyAsync(change, null,
            () => throw new InvalidOperationException("Maintenance window expired"), VerifyInstalled).GetAwaiter().GetResult(),
            "Recheck the window after download");
        Check.True(launches == 0 && Directory.GetFileSystemEntries(root).Length == 0, "Failed guard cleans staging");
        foreach (int code in new[] { 0, 3010, 1641, 1603, -1 })
        {
            exit = code;
            var result = Apply();
            Check.True(result.Success == (code is 0 or 3010) && result.Restart == (code is 3010 or 1641) &&
                result.RequiredReview == !result.Success, "Installer outcome " + code + " " + result.Message);
            Check.Equal(0, Directory.GetFileSystemEntries(root).Length, "Remove staged installer after execution");
        }
        Check.Equal(5, launches, "Exactly one execution per verified and admitted update");
        Check.Equal(2, checks, "Only completed installs with exit 0 or 3010 require inventory verification");
        exit = 0;
        var blockedFile = installer.ApplyAsync(change, null, () => admissions++, () =>
        {
            // Force File.Delete to fail on both Windows and Mono without changing permissions.
            File.Delete(staged);
            Directory.CreateDirectory(staged);
        }).GetAwaiter().GetResult();
        Check.True(!blockedFile.Success && blockedFile.RequiredReview && !blockedFile.Restart && blockedFile.Code == "0" &&
            blockedFile.Message.Contains("Versione verificata.") && blockedFile.Message.Contains(staged) &&
            blockedFile.Message.Contains("HRESULT 0x") && Directory.Exists(staged),
            "Report an installer path that cannot be deleted without removing its replacement. " + blockedFile.Message);
        exit = 3010;
        foreach (bool rejectVersion in new[] { false, true })
        {
            string marker = null;
            var result = installer.ApplyAsync(change, null, () => admissions++, () =>
            {
                VerifyInstalled();
                marker = Path.Combine(Path.GetDirectoryName(staged), "extra.txt");
                File.WriteAllText(marker, "Do not remove unrelated files");
                if (rejectVersion) throw new InvalidOperationException("Versione inattesa.");
            }).GetAwaiter().GetResult();
            Check.True(!result.Success && result.RequiredReview && result.Restart && result.Code == "3010" &&
                result.Message.Contains(rejectVersion ? "Versione inattesa." : "Versione verificata.") &&
                result.Message.Contains("Pulizia della cartella temporanea") && result.Message.Contains("3010") &&
                result.Message.Contains("HRESULT 0x") && result.Message.Contains("attributi"),
                "A cleanup failure preserves the inventory outcome and restart requirement. " + result.Message);
            Check.True(!File.Exists(staged) && File.Exists(marker), "Delete only the staged installer");
        }
        Everything(root, image);
        SelfExtractors(root, image);
    }

    private static void SelfExtractors(string root, byte[] image)
    {
        using var client = new HttpClient(new Endpoint { Reply = _ => Download(image) });
        foreach (var product in new[] { "winrar", "sumatrapdf" })
        {
            var app = new AppInfo { ProductId = product, Installer = "exe", Architecture = "x64", Locale = "it" };
            var target = new PackageInfo
            {
                Id = product, Hash = Hash(image), FileName = "installer.exe",
                Source = product == "winrar" ? "https://www.rarlab.com/rar/winrar-x64-723it.exe" :
                    "https://www.sumatrapdfreader.org/dl/rel/3.6/SumatraPDF-3.6-64-install.exe"
            };
            var change = new AppChange { Before = app, Target = target };
            string pendingPath = null;
            var installer = new PublisherInstaller(root, client, (id, start) =>
            {
                Check.Equal(product, id, "The injected executor receives the self-extractor");
                pendingPath = start.FileName;
                throw new InstallerProcess.PendingException(start.WorkingDirectory, new TimeoutException());
            }, findProcesses: _ => Array.Empty<RunningProcess>());
            bool verified = false;
            var result = installer.ApplyAsync(change, null, () => { }, () => verified = true).GetAwaiter().GetResult();
            Check.True(!result.Success && result.RequiredReview && !verified && File.Exists(pendingPath),
                "A pending child requires review and keeps its protected installer");
            using var released = File.Open(pendingPath, FileMode.Open, FileAccess.Read, FileShare.None);
        }
    }

    private static void Everything(string root, byte[] image)
    {
        using var client = new HttpClient(new Endpoint { Reply = _ => Download(image) });
        var change = new AppChange
        {
            Before = new AppInfo { Name = "Everything", ProductId = "everything", Installer = "exe", Architecture = "x64" },
            Target = new PackageInfo
            {
                Id = "spm.everything.x64.exe", Version = "1.4.1.1028", Hash = Hash(image), FileName = "installer.exe",
                Source = "https://www.voidtools.com/Everything-1.4.1.1028.x64-Setup.exe"
            }
        };
        int pid = 0, nextPid = 0, exit = 0, serviceSession = 0, queries = 0;
        var service = new RunningProcess(42, 0);
        var processes = Array.Empty<RunningProcess>();
        RunningProcess? ReadService()
        {
            queries++;
            return pid > 0 ? new RunningProcess(pid, serviceSession) : null;
        }
        var installer = new PublisherInstaller(root, client, (_, _) => { pid = nextPid; return exit; },
            ReadService, name => name == "everything64" ? Array.Empty<RunningProcess>() : processes);
        int checks = 0;
        ItemResult Apply() => installer.ApplyAsync(change, null, () => { }, () => checks++).GetAwaiter().GetResult();
        void Block(string reason) => Check.Throws<InvalidOperationException>(() => installer.CheckIdle("everything"), reason);

        Check.True(Apply().Success, "The Everything service is optional");
        Check.Equal(1, queries, "Do not re-query a service that was absent");
        processes = new[] { service };
        Block("Session zero alone does not identify a service");
        pid = 43;
        Block("The service PID must match");
        pid = 42;
        int previousQueries = queries;
        Check.Throws<InvalidOperationException>(() => installer.CheckIdle("7zip"), "No unrelated service exemption");
        Check.Equal(previousQueries, queries, "Other applications never query the Everything service");
        processes = new[] { new RunningProcess(pid, 1) };
        Block("An interactive process is never exempt");
        serviceSession = 1;
        Check.True(installer.CheckIdle("everything"), "An exact service PID is valid in the Windows container service session");
        processes = new[] { service };
        Block("Session zero cannot override the trusted Windows service session");
        processes = new[] { new RunningProcess(pid, 1), new RunningProcess(43, 1) };
        Block("No additional client is exempt even in the service session");
        serviceSession = 0;
        processes = new[] { service, new RunningProcess(43, 2) };
        Block("The service does not exempt a second process");
        processes = Array.Empty<RunningProcess>();
        Block("Do not trust a service PID with no matching executable");
        processes = new[] { service };
        nextPid = 44;
        Check.True(Apply().Success, "The vendor installer can restart its service with a different PID");
        foreach (int code in new[] { 0, 3010 })
        {
            exit = code;
            pid = 42;
            nextPid = 0;
            var result = Apply();
            Check.True(!result.Success && result.RequiredReview && result.Message.Contains("servizio Everything") &&
                result.Restart == (code == 3010), "A previously running service must be running after exit " + code);
        }
        Check.Equal(2, checks, "A failed service check cannot be overwritten by inventory verification");
    }
}
