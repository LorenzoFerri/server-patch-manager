using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class BackupTests
{
    private const string Page = @"{
        ""timestamp"": ""2026-02-04T09:00:00Z"",
        ""items"": [{
            ""context"": {""type"":""resource.machine"",""tenant_id"":""314"",""name"":""NODE.example.invalid""},
            ""aggregate"": {""status"":""idle"",""running"":{""state"":""idle""}},
            ""policies"": [{
                ""type"":""policy.backup.machine"",
                ""last_run_time"":""2026-02-04T07:00:00.123456789Z"",
                ""last_success_run_time"":""2026-02-04T09:00:00+01:00""
            }]
        }],
        ""paging"": {""cursors"":{""total"":1}}
    }";

    private sealed class Clock : IClock
    {
        public long UtcNow => new DateTime(2026, 2, 4, 9, 1, 0, DateTimeKind.Utc).Ticks;
    }

    private sealed class Endpoint : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Func<int, string> Body { get; set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check.True(request.Method == HttpMethod.Get && request.RequestUri.Host == "eu2.acronis.cloud" &&
                       request.RequestUri.Scheme == "https" && request.RequestUri.Query.Contains("tenant_id=314"),
                       "Acronis only reads the requested tenant on the selected host");
            Check.True(request.Headers.Authorization?.Scheme == "Bearer", "Acronis uses bearer authentication");
            if (Calls == 2)
                Check.True(request.RequestUri.Query.Contains("&after=p%2B%2F%3D"), "Acronis escapes pagination cursors");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body(Calls)) });
        }
    }

    private static BackupRequest Request() => new()
    {
        Host = "node", Tenant = "314", ApiHost = "eu2.acronis.cloud", Token = "stub.token"
    };

    public static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        var server = new Endpoint();
        using var reader = new AcronisBackup(new Clock(), server);
        BackupReport Import(string json)
        {
            File.WriteAllText(path, json, new UTF8Encoding(false));
            var input = Request();
            input.JsonPath = path;
            return reader.CheckAsync(input, CancellationToken.None).GetAwaiter().GetResult();
        }

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            var good = Import(Page);
            Check.True(good.Healthy, "Acronis reads v4 fractional and offset timestamps under a non-Gregorian locale");
            Check.True(Import("\uFEFF" + Page).Healthy, "Read a UTF-8 JSON file written by Windows PowerShell");
            Check.Equal(new Clock().UtcNow - TimeSpan.TicksPerMinute, good.CheckedUtc, "Backup freshness uses query time");
            Check.Equal(new Clock().UtcNow - 61 * TimeSpan.TicksPerMinute, good.LastSuccessUtc, "Backup success in UTC");

            Check.True(!Import(Page.Replace("04T09:00:00Z", "04T08:31:00Z")).Healthy, "Reject stale backup snapshots");
            Check.True(!Import(Page.Replace("04T09:00:00Z", "04T09:05:00Z")).Healthy, "Reject future backup snapshots");
            Check.True(!Import(Page.Replace("+01:00", "")).Healthy, "Reject backup dates without offsets");
            Check.True(!Import(Page.Replace("07:00", "08:30")).Healthy, "Flag later unconfirmed attempts");
            Check.True(!Import(Page.Replace("04T07:", "02T07:").Replace("04T09:00:00+", "02T09:00:00+")).Healthy,
                "Flag stale successful backups");
            Check.True(!Import(Page.Replace("status\":\"idle", "status\":\"warning")).Healthy, "Flag protection warnings");
            Check.True(!Import(Page.Replace("state\":\"idle", "state\":\"running")).Healthy,
                "Block an ongoing protection operation");
            Check.True(!Import(Page.Replace("\"running\"", "\"missing\"")).Healthy, "Reject unknown activity status");
            Check.True(!Import(Page.Replace("status\":\"idle", "status\":\"ok")).Healthy, "Reject undocumented status");
            Check.True(!Import(Page.Replace("last_success_run_time", "last_success_run")).Healthy, "Reject missing v4 dates");
            Check.True(!Import(Page.Replace("\"policies\": [", "\"policies\": [{\"type\":\"policy.backup.machine\"},")).Healthy,
                "Every machine backup policy must pass");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("314", "315")), "Reject a different tenant");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("NODE.", "OTHER.")), "Reject a different server");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("\"total\":1", "\"total\":2")), "Reject a partial count");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("\"total\":1", "\"after\":\"next\"")), "Reject a partial file");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("\"total\":1", "\"before\":\"previous\"")), "Reject missing first page");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("timestamp", "unknown")), "Require query timestamp");
            Check.Throws<InvalidDataException>(() => Import(Page.Replace("paging", "unknown")), "Require paging metadata");
            Check.Throws<InvalidDataException>(() => Import("not json"), "Reject a malformed response");
            Check.Equal(0, server.Calls, "JSON imports make no HTTP requests");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            File.Delete(path);
        }

        BackupReport Fetch(BackupRequest input) => reader.CheckAsync(input, CancellationToken.None).GetAwaiter().GetResult();
        var invalid = Request();
        var cancelled = Request();
        Check.Throws<OperationCanceledException>(() => reader.CheckAsync(cancelled, new CancellationToken(true))
            .GetAwaiter().GetResult(), "A cancelled check does not contact the service");
        Check.Equal("", cancelled.Token, "Clear the token even on cancellation");
        invalid.ApiHost = "eu2.acronis.cloud.example.invalid";
        Check.Throws<ArgumentException>(() => Fetch(invalid), "Reject foreign Acronis endpoints before sending credentials");
        Check.Equal(0, server.Calls, "No request to a foreign endpoint");

        const string after = "\"total\":2,\"after\":\"p+/=\"";
        string first = Page.Replace("\"total\":1", after);
        string last = Page.Replace("\"total\":1", "\"total\":2,\"before\":\"prev\"");
        server.Body = n => n == 1 ? first.Replace("NODE.", "OTHER.") : last;
        var request = Request();
        Check.True(Fetch(request).Healthy && server.Calls == 2, "Find the target machine beyond the first page");
        Check.Equal("", request.Token, "Remove the bearer token from the request model");

        server.Body = n => n == 3 ? first : last;
        Check.Throws<InvalidDataException>(() => Fetch(Request()), "Reject duplicate machines across pages");
        server.Body = n => first;
        Check.Throws<InvalidDataException>(() => Fetch(Request()), "Reject a repeated pagination cursor");
        server.Status = HttpStatusCode.Unauthorized;
        server.Body = n => "stub.token";
        try
        {
            Fetch(Request());
            throw new Exception("Acronis accepted an invalid authorization response.");
        }
        catch (InvalidDataException error)
        {
            Check.True(error.Message.Contains("401") && !error.ToString().Contains("stub.token"),
                "Acronis reports status without exposing response bodies or credentials");
        }
    }
}

