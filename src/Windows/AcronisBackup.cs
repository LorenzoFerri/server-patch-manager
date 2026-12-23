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
                throw new ArgumentException("Specify the machine name and its numeric tenant ID or tenant UUID.");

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
                    ?? throw new InvalidDataException("The Acronis query timestamp is missing or invalid.");
                var cursors = page.Paging.Cursors;
                if (seen.Count == 0 && !string.IsNullOrEmpty(cursors.Before))
                    throw new InvalidDataException("The first page of the backup snapshot is missing.");
                if (cursors.Total is int total)
                {
                    if (expected.HasValue && total != expected)
                        throw new InvalidDataException("The Acronis result set changed while reading pages.");
                    expected = total;
                }

                // Check every page. A second resource with the same name makes the result ambiguous.
                read += page.Items.Length;
                foreach (var item in page.Items)
                {
                    var identity = item?.Context;
                    if (identity == null || string.IsNullOrWhiteSpace(identity.Type))
                        throw new InvalidDataException("Missing Acronis resource identity.");
                    if (identity.Type != "resource.machine") continue;
                    if (string.IsNullOrWhiteSpace(identity.TenantId) || string.IsNullOrWhiteSpace(identity.Name))
                        throw new InvalidDataException("Missing Acronis machine name or tenant ID.");
                    if (!tenant.Equals(identity.TenantId, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = host.Contains(".") ? identity.Name : identity.Name.Split('.')[0];
                    if (!host.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (match != null)
                        throw new InvalidDataException("Multiple machines match this tenant and host.");
                    match = Snapshot(item, observed);
                }

                after = cursors.After;
                if (string.IsNullOrEmpty(after)) break;
                if (import) throw new InvalidDataException("Import a complete, single-page resource snapshot.");
                if (after.Length > 4096 || !seen.Add(after) || seen.Count > 1000)
                    throw new InvalidDataException("Invalid or excessive Acronis pagination.");
            } while (true);

            if (expected.HasValue && expected != read)
                throw new InvalidDataException("The Acronis resource count does not match the response.");
            if (match == null) throw new InvalidDataException("No machine matches this tenant and host.");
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
                throw new InvalidDataException("A policy is missing its type.");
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
        if (stream.Length > MaxPageBytes) throw new InvalidDataException("Backup snapshot exceeds 8 MiB.");
        // Windows text exports may include a byte-order mark. The JSON reader expects bare UTF-8.
        using var text = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text.ReadToEnd()));
        return AcronisResponse.Read(input);
    }

    private static string Endpoint(string apiHost, string tenant, string secret)
    {
        string host = apiHost.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(host, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.acronis\.(?:com|cloud)\z"))
            throw new ArgumentException("Use the Acronis datacenter host name without a URL or path.");
        if (string.IsNullOrEmpty(secret) || !Regex.IsMatch(secret, @"\A[A-Za-z0-9._~+/-]+=*\z"))
            throw new ArgumentException("Supply a temporary read-only bearer token without the Bearer prefix.");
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
                throw new InvalidDataException($"Acronis returned HTTP {(int)response.StatusCode}.");
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            return AcronisResponse.Read(input);
        }
        catch (HttpRequestException)
        {
            throw new IOException("Could not retrieve an Acronis status page. Check network access and response size.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The Acronis request timed out.");
        }
    }
}

