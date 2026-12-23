using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class AcronisBackup : IBackup, IDisposable
{
    private const int MaxPageBytes = 8 * 1024 * 1024;
    private readonly IClock clock;
    private readonly HttpClient client;

    public AcronisBackup(IClock clock)
        : this(clock, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { }

    internal AcronisBackup(IClock clock, HttpMessageHandler handler)
    {
        this.clock = clock;
        client = new HttpClient(handler)
        {
            MaxResponseContentBufferSize = MaxPageBytes,
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public void Dispose() => client.Dispose();

    public async Task<BackupReport> CheckAsync(BackupRequest request, CancellationToken token)
    {
        string secret = request.Token;
        request.Token = "";
        try
        {
            token.ThrowIfCancellationRequested();
            string host = request.Host.Trim();
            string tenant = request.Tenant.Trim();
            if (host.Length == 0 || !(Regex.IsMatch(tenant, @"\A[0-9]{1,20}\z") || Guid.TryParseExact(tenant, "D", out _)))
                throw new ArgumentException("Specifica il nome del server e l'ID numerico o l'UUID del tenant.");

            bool import = !string.IsNullOrEmpty(request.JsonPath);
            string endpoint = import ? "" : Endpoint(request.ApiHost, tenant, secret);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int read = 0;
            int? expected = null;
            string after = "";
            BackupSnapshot match = null;
            do
            {
                token.ThrowIfCancellationRequested();
                var page = import ? ReadFile(request.JsonPath) :
                    await FetchAsync(endpoint, after, secret, token).ConfigureAwait(false);
                var observed = AcronisResponse.ParseTime(page.Timestamp)
                    ?? throw new InvalidDataException("La data e l'ora della richiesta ad Acronis mancano o non sono valide.");
                var cursors = page.Paging.Cursors;
                if (seen.Count == 0 && !string.IsNullOrEmpty(cursors.Before))
                    throw new InvalidDataException("Manca la prima pagina del riepilogo dei backup.");
                if (cursors.Total is int total)
                {
                    if (expected.HasValue && total != expected)
                        throw new InvalidDataException("I risultati di Acronis sono cambiati durante la lettura delle pagine.");
                    expected = total;
                }

                // Check every page. A second resource with the same name makes the result ambiguous.
                read += page.Items.Length;
                foreach (var item in page.Items)
                {
                    var identity = item?.Context;
                    if (identity == null || string.IsNullOrWhiteSpace(identity.Type))
                        throw new InvalidDataException("Mancano i dati identificativi della risorsa Acronis.");
                    if (identity.Type != "resource.machine") continue;
                    if (string.IsNullOrWhiteSpace(identity.TenantId) || string.IsNullOrWhiteSpace(identity.Name))
                        throw new InvalidDataException("Manca il nome del server o l'ID del tenant Acronis.");
                    if (!tenant.Equals(identity.TenantId, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = host.Contains(".") ? identity.Name : identity.Name.Split('.')[0];
                    if (!host.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (match != null)
                        throw new InvalidDataException("Più server corrispondono al tenant e al nome indicati.");
                    match = Snapshot(item, observed);
                }

                after = cursors.After;
                if (string.IsNullOrEmpty(after)) break;
                if (import) throw new InvalidDataException("Importa un riepilogo completo delle risorse in una sola pagina.");
                if (after.Length > 4096 || !seen.Add(after) || seen.Count > 1000)
                    throw new InvalidDataException("La paginazione di Acronis non è valida o supera i limiti consentiti.");
            } while (true);

            if (expected.HasValue && expected != read)
                throw new InvalidDataException("Il numero di risorse ricevute non corrisponde al totale indicato da Acronis.");
            if (match == null) throw new InvalidDataException("Nessun server corrisponde al tenant e al nome indicati.");
            token.ThrowIfCancellationRequested();
            return match.Assess(host, tenant, request.MaxHours, new DateTimeOffset(clock.UtcNow, TimeSpan.Zero));
        }
        finally { secret = null; }
    }

    private static BackupSnapshot Snapshot(AcronisResponse.Resource resource, DateTimeOffset observed)
    {
        var status = resource.Aggregate;
        var snapshot = new BackupSnapshot
        {
            Observed = observed,
            ProtectionHealthy = status?.Status == "idle",
            OperationActive = status?.Running?.State != "idle"
        };
        if (resource.Policies == null) return snapshot;
        foreach (var entry in resource.Policies)
        {
            if (string.IsNullOrWhiteSpace(entry?.Type))
                throw new InvalidDataException("Manca il tipo di una delle regole di protezione.");
            if (entry.Type != "policy.backup.machine") continue;
            snapshot.Policies.Add(new BackupAttempt
            {
                Started = AcronisResponse.ParseTime(entry.LastRun),
                Succeeded = AcronisResponse.ParseTime(entry.LastSuccess)
            });
        }
        return snapshot;
    }

    private static AcronisResponse ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxPageBytes) throw new InvalidDataException("Il riepilogo dei backup supera gli 8 MiB.");
        // Windows text exports may include a byte-order mark. The JSON reader expects bare UTF-8.
        using var text = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text.ReadToEnd()));
        return AcronisResponse.Read(input);
    }

    private static string Endpoint(string apiHost, string tenant, string secret)
    {
        string host = apiHost.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(host, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.acronis\.(?:com|cloud)\z"))
            throw new ArgumentException("Inserisci solo il nome host del centro dati Acronis, senza protocollo né percorso.");
        if (string.IsNullOrEmpty(secret) || !Regex.IsMatch(secret, @"\A[A-Za-z0-9._~+/-]+=*\z"))
            throw new ArgumentException("Inserisci un token temporaneo di sola lettura senza il prefisso Bearer.");
        return $"https://{host}/api/resource_management/v4/resource_statuses?type=resource.machine&tenant_id={tenant}&limit=100";
    }

    private async Task<AcronisResponse> FetchAsync(string endpoint, string after, string secret, CancellationToken token)
    {
        string url = after == "" ? endpoint : endpoint + "&after=" + Uri.EscapeDataString(after);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        try
        {
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException($"Acronis ha restituito il codice HTTP {(int)response.StatusCode}.");
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            return AcronisResponse.Read(input);
        }
        catch (HttpRequestException)
        {
            throw new IOException("Impossibile leggere una pagina di stato di Acronis. Verifica la connessione di rete e le dimensioni della risposta.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Tempo di attesa scaduto per la richiesta ad Acronis.");
        }
    }
}
