using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Only the approved URL and SHA-256 come from the manifest. Local product rules own
// the installer type and silent switches. The injected HTTP handler never auto-redirects.
internal sealed class PublisherInstaller
{
    internal const long MaxBytes = 1L << 30;
    private readonly string root;
    private readonly HttpClient client;
    private readonly Func<string, ProcessStartInfo, int> run;
    private readonly Func<RunningProcess?> everythingService;
    private readonly Func<string, RunningProcess[]> findProcesses;
    private readonly Func<string, long> availableBytes;

    internal PublisherInstaller(string root, HttpClient client) : this(root, client, Execute) { }

    internal PublisherInstaller(string root, HttpClient client, Func<string, ProcessStartInfo, int> run,
        Func<RunningProcess?> everythingService = null, Func<string, RunningProcess[]> findProcesses = null,
        Func<string, long> availableBytes = null)
    {
        this.root = root;
        this.client = client;
        this.run = run;
        this.everythingService = everythingService ?? EverythingService;
        this.findProcesses = findProcesses ?? FindProcesses;
        this.availableBytes = availableBytes ?? (path => new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace);
    }

    internal readonly struct RunningProcess
    {
        internal readonly int Id, Session;
        internal RunningProcess(int id, int session) { Id = id; Session = session; }
    }

    private static RunningProcess[] FindProcesses(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Select(p => new RunningProcess(p.Id, p.SessionId)).ToArray(); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static RunningProcess? EverythingService()
    {
        using var search = new ManagementObjectSearcher(@"root\cimv2",
            "SELECT Name, State, ProcessId FROM Win32_Service WHERE Name = 'Everything' OR Name = 'Winmgmt'");
        using var services = search.Get();
        int everythingPid = 0, wmiPid = 0;
        foreach (ManagementBaseObject service in services)
        {
            using (service)
            {
                string name = (string)service["Name"];
                int pid = service["State"] is "Running" && service["ProcessId"] is uint id ? checked((int)id) : 0;
                if (string.Equals(name, "Winmgmt", StringComparison.OrdinalIgnoreCase)) wmiPid = pid;
                if (!string.Equals(name, "Everything", StringComparison.OrdinalIgnoreCase)) continue;
                if (service["State"] is "Stopped") return null;
                if (pid <= 0)
                    throw new InvalidOperationException("Verifica lo stato del servizio Everything prima di continuare.");
                everythingPid = pid;
            }
        }
        if (everythingPid == 0) return null;
        if (wmiPid == 0) throw new InvalidOperationException("Impossibile verificare la sessione dei servizi Windows.");
        // The service session can have a nonzero ID inside a Windows container.
        using var wmi = Process.GetProcessById(wmiPid);
        return new RunningProcess(everythingPid, wmi.SessionId);
    }

    internal bool CheckIdle(string productId)
    {
        // Everything 1.4 uses the same executable for its service and its desktop client.
        var service = productId == "everything" ? everythingService() : null;
        bool matched = false;
        foreach (var name in Products.ProcessNames(productId))
            foreach (var process in findProcesses(name))
            {
                if (matched || service is not RunningProcess expected ||
                    process.Id != expected.Id || process.Session != expected.Session)
                    throw new InvalidOperationException($"Chiudi {name} prima di aggiornare l’applicazione.");
                matched = true;
            }
        if (service.HasValue && !matched)
            throw new InvalidOperationException("Impossibile identificare il processo del servizio Everything.");
        return matched;
    }

    private static void ValidateInstaller(AppInfo app, PackageInfo target, bool fromArchive)
    {
        if (target.FromArchive != fromArchive || app.Installer is not ("exe" or "msi") ||
            target.FileName != "installer." + app.Installer || target.Hash?.Length != 64 || !target.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("I dati del programma di installazione approvato non sono validi.");
    }

    // The caller owns the private staging directory and discards the file on failure.
    internal async Task DownloadVerifiedAsync(AppInfo app, PackageInfo target, string path, int reserveGb, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateInstaller(app, target, false);
        if (reserveGb is < 10 or > 9999) throw new ArgumentOutOfRangeException(nameof(reserveGb));
        path = Path.GetFullPath(path);
        var directory = Directory.GetParent(path) ?? throw new InvalidDataException("Percorso dell’archivio non valido.");
        StoreDirectory.CheckParents(directory);
        StoreDirectory.VerifyDirectory(directory.FullName);
        await DownloadAsync(app, target.Source, path, (long)reserveGb << 30, token).ConfigureAwait(false);
        StoreDirectory.VerifyFile(path);
        using var file = File.OpenRead(path);
        Verify(file, app.Installer, target.Hash, token);
    }

    internal async Task<ItemResult> ApplyAsync(AppChange change, Action<ProgressEvent> progress, Action beforeInstall,
        Action verifyInstalled, Action<string> copyArchived = null)
    {
        if (verifyInstalled == null) throw new ArgumentNullException(nameof(verifyInstalled));
        var app = change.Before;
        var target = change.Target;
        ValidateInstaller(app, target, copyArchived != null);
        var result = new ItemResult { Id = target.Id, Name = app.Name, Version = target.Version };
        StoreDirectory.VerifyDirectory(root);
        var directory = StoreDirectory.Create(Path.Combine(root, "Installer-" + Guid.NewGuid().ToString("N")));
        var path = Path.Combine(directory, target.FileName);
        bool starting = false;
        Exception failure = null;
        try
        {
            var command = Command(app, path);
            progress?.Invoke(new ProgressEvent
            {
                Stage = target.FromArchive ? "Archivio" : "Download", Message = $"{app.Name} {target.Version}"
            });
            if (copyArchived != null) copyArchived(path);
            else await DownloadAsync(app, target.Source, path, 0, CancellationToken.None).ConfigureAwait(false);
            StoreDirectory.VerifyFile(path);
            // Deny writes and replacement from verification through installer exit.
            using (var file = File.OpenRead(path))
            {
                Verify(file, app.Installer, target.Hash);
                if (app.ProductId == "putty") PuttyMsi.Verify(change, path);
                bool serviceWasRunning = CheckIdle(app.ProductId);
                progress?.Invoke(new ProgressEvent
                {
                    Stage = "Installazione",
                    Message = $"Verifica di {app.Name} {target.Version} completata. Nuovo controllo del server in corso."
                });
                beforeInstall();
                starting = true;
                int code = run(app.ProductId, command);
                result.Code = code.ToString(CultureInfo.InvariantCulture);
                result.Success = code is 0 or 3010;
                result.Restart = code is 3010 or 1641 or 350 or 1604;
                result.RequiredReview = !result.Success;
                if (!result.Success)
                    result.Message = code == 1641
                        ? "Il programma di installazione ha richiesto il riavvio. Verifica il server manualmente."
                        : $"Il programma di installazione ha restituito il codice {code}. Verifica l’installazione prima di continuare.";
                if (result.Success && serviceWasRunning && !everythingService().HasValue)
                {
                    result.Success = false;
                    result.RequiredReview = true;
                    result.Message = "Il servizio Everything era attivo prima dell’aggiornamento e ora è fermo o assente. Verifica il servizio.";
                }
            }
            if (result.Success)
            {
                verifyInstalled();
                result.Message = result.Restart ? "Versione verificata. Riavvio necessario." : "Versione verificata.";
            }
        }
        catch (Exception error)
        {
            failure = error;
            if (!starting || error is OutOfMemoryException) throw;
            result.Success = false;
            result.RequiredReview = true;
            result.Message = error.Message;
        }
        finally
        {
            if (failure is not InstallerProcess.PendingException)
                Cleanup(directory, path, result, starting ? null : failure);
        }
        return result;
    }

    private static void Cleanup(string directory, string path, ItemResult result, Exception preflightFailure)
    {
        string current = directory;
        try
        {
            StoreDirectory.VerifyDirectory(directory);
            current = path;
            File.Delete(path);
            current = directory;
            Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            string attributes;
            try { attributes = File.GetAttributes(current).ToString(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                attributes = "non disponibili";
            }
            string exit = result.Code.Length > 0 ? $" Codice di uscita del programma di installazione {result.Code}." : "";
            string detail = $"Pulizia della cartella temporanea non riuscita.{exit} {current} " +
                $"(HRESULT 0x{error.HResult:X8}, attributi {attributes}). {error.Message}";
            if (preflightFailure != null) throw new IOException(preflightFailure.Message + " " + detail, preflightFailure);
            result.Success = false;
            result.RequiredReview = true;
            result.Message += " " + detail;
        }
    }

    private async Task DownloadAsync(AppInfo app, string source, string path, long reserve, CancellationToken token)
    {
        // ResponseHeadersRead only applies the HTTP client's timeout through receipt of headers.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            await TransferAsync(app, new Uri(source, UriKind.Absolute), path, reserve, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException or ObjectDisposedException)
        {
            // Disposing a response to interrupt a blocked read can surface as an I/O error.
            token.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested || error is OperationCanceledException)
                throw new IOException("Tempo scaduto durante il download dal sito del produttore.", error);
            if (error is HttpRequestException)
                throw new IOException("Connessione al sito del produttore non riuscita. Verifica rete, proxy e TLS.", error);
            throw;
        }
    }

    private async Task TransferAsync(AppInfo app, Uri url, string path, long reserve, CancellationToken token)
    {
        void RequireSpace(long bytes)
        {
            if (reserve > 0 && availableBytes(path) < reserve + bytes)
                throw new IOException("Spazio insufficiente per il download senza intaccare la riserva del disco.");
        }

        var headers = client.DefaultRequestHeaders;
        if (headers.Authorization != null || headers.ProxyAuthorization != null || headers.Contains("Cookie"))
            throw new InvalidOperationException("Il download dal sito del produttore richiede una connessione HTTPS senza credenziali né cookie.");

        token.ThrowIfCancellationRequested();
        RequireSpace(1);
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (!OnlineRules.AllowedUri(app, url, redirects != 0))
                throw new InvalidDataException("Indirizzo del produttore o reindirizzamento non autorizzato.");
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Manca l’indirizzo di destinazione del reindirizzamento.");
                url = new Uri(url, location);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
                throw new IOException($"Download dal sito del produttore non riuscito (HTTP {(int)response.StatusCode}).");
            var length = response.Content.Headers.ContentLength;
            if (length is <= 0 or > MaxBytes) throw new InvalidDataException("La dimensione del programma di installazione non è valida.");
            token.ThrowIfCancellationRequested();
            RequireSpace(length ?? 1);
            using var abort = token.Register(response.Dispose);
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var output = StoreDirectory.CreateFile(path);
            var buffer = new byte[65536];
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
            {
                if (output.Position + count > MaxBytes) throw new InvalidDataException("Il programma di installazione supera il limite di 1 GiB.");
                token.ThrowIfCancellationRequested();
                RequireSpace(count);
                output.Write(buffer, 0, count);
            }
            token.ThrowIfCancellationRequested();
            if (output.Length == 0 || length.HasValue && length.Value != output.Length)
                throw new InvalidDataException("Download del programma di installazione incompleto.");
            return;
        }
        throw new InvalidDataException("Troppi reindirizzamenti dal sito del produttore.");
    }

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiVerifyPackageW(string path);

    internal static void Verify(FileStream file, string kind, string expected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (kind is not ("exe" or "msi") || file.Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Il formato o la dimensione del programma di installazione non sono validi.");
        file.Position = 0;
        using var sha = SHA256.Create();
        var buffer = new byte[65536];
        int count;
        while ((count = file.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, count, buffer, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        token.ThrowIfCancellationRequested();
        var digest = BitConverter.ToString(sha.Hash).Replace("-", "");
        if (!string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("L’impronta SHA-256 del programma di installazione non corrisponde a quella approvata.");
        if (kind == "msi")
        {
            if (MsiVerifyPackageW(file.Name) != 0)
                throw new InvalidDataException("Pacchetto di Windows Installer non valido.");
            return;
        }
        // A 32-bit bootstrapper can carry a 64-bit application.
        var arch = InventoryImage.Architecture(file);
        if (arch == "unknown" || arch == "x64" && !Environment.Is64BitOperatingSystem)
            throw new InvalidDataException("Eseguibile Windows non valido o incompatibile.");
        // The COFF characteristics must mark an executable image and exclude DLLs.
        using var header = new BinaryReader(file, System.Text.Encoding.ASCII, leaveOpen: true);
        file.Position = 0x3c;
        file.Position = header.ReadUInt32() + 22L;
        if ((header.ReadUInt16() & 0x2002) != 0x0002)
            throw new InvalidDataException("Il programma di installazione deve essere un file eseguibile.");
    }

    internal static ProcessStartInfo Command(AppInfo app, string path)
    {
        bool msi = app.Installer == "msi";
        var switches = OnlineRules.Arguments(app);
        return new ProcessStartInfo
        {
            FileName = msi ? Path.Combine(Environment.SystemDirectory, "msiexec.exe") : path,
            Arguments = msi ? $"/i \"{path}\" {switches}" : switches,
            WorkingDirectory = Path.GetDirectoryName(path),
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    private static int Execute(string productId, ProcessStartInfo command)
    {
        if (productId is "winrar" or "sumatrapdf") return InstallerProcess.Run(command);
        using var process = Process.Start(command) ?? throw new InvalidOperationException("Impossibile avviare il programma di installazione.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
