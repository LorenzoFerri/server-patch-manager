using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class SessionLogs : ISessionLogs, IEventDetails
{
    private const int MaxBytes = 256 * 1024;
    private const int MaxLines = 600;
    private readonly IClock clock;
    private readonly string path;
    private readonly TimeZoneInfo zone;

    public SessionLogs(IClock clock) : this(clock,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Logs", "CBS", "CBS.log"),
        TimeZoneInfo.Local) { }

    internal SessionLogs(IClock clock, string path, TimeZoneInfo zone)
    {
        this.clock = clock;
        this.path = path;
        this.zone = zone;
    }

    public string Read(Job job, bool cbs, bool errorsOnly)
    {
        if (!cbs) return Tail(JobLines(job, errorsOnly), "No matching session entries.");

        long end = job.EndedUtc == 0 ? clock.UtcNow : job.EndedUtc;
        if (job.StartedUtc <= 0 || end < job.StartedUtc) return "No session time window is available.";
        if (job.Baseline.Zone.Length > 0 && job.Baseline.Zone != zone.Id)
            return "The time zone changed since this session. CBS timestamps cannot be matched reliably.";
        try
        {
            return Tail(CbsLines(job.StartedUtc, end, errorsOnly), "No matching entries in the last 256 KiB of CBS.log.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return "CBS.log is unavailable. Check access to the current servicing log.";
        }
    }

    private static string Tail(IEnumerable<string> lines, string empty)
    {
        var result = new Queue<string>(MaxLines);
        foreach (string line in lines)
        {
            if (result.Count == MaxLines) result.Dequeue();
            result.Enqueue(line.Replace('\r', ' ').Replace('\n', ' '));
        }
        return result.Count == 0 ? empty : string.Join(Environment.NewLine, result);
    }

    private static IEnumerable<string> JobLines(Job job, bool errorsOnly)
    {
        if (!errorsOnly)
            foreach (var entry in job.Log) yield return entry;
        foreach (var item in job.Results)
        {
            if (errorsOnly && item.Success && !item.RequiredReview) continue;
            string status = !item.Success ? "Failed" : item.RequiredReview ? "Review" : "Succeeded";
            string restart = item.Restart ? " Restart required." : "";
            yield return $"{status}  {item.Name} {item.Version} ({item.Id})  {item.Code} {item.Message}{restart}";
        }
        foreach (var warning in job.Warnings) yield return "Warning  " + warning;
        if (!errorsOnly || job.Phase is Phase.Failed or Phase.ReviewRequired or Phase.Warnings)
            yield return $"{job.Phase}  {job.Status}";
    }

    // CBS stamps have second precision and use the host's wall clock.
    private static readonly Regex Header = new(@"^(?<time>.{19}),\s+(?<level>\S+)");

    private IEnumerable<string> CbsLines(long start, long end, bool errorsOnly)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = file.Length;
        file.Position = Math.Max(0, size - MaxBytes);
        using var reader = new BinaryReader(file);
        byte[] tail = reader.ReadBytes((int)(size - file.Position));
        using var text = new StringReader(Encoding.UTF8.GetString(tail).TrimStart('\uFEFF'));
        start -= start % TimeSpan.TicksPerSecond;
        string line;
        while ((line = text.ReadLine()) != null)
        {
            var match = Header.Match(line);
            if (!match.Success) continue;
            if (errorsOnly && match.Groups["level"].Value is not ("Error" or "Warning" or "Fatal")) continue;
            if (!DateTime.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) || zone.IsInvalidTime(local)) continue;
            bool Inside(TimeSpan offset)
            {
                long utc = local.Ticks - offset.Ticks;
                return utc >= start && utc <= end;
            }
            if (zone.IsAmbiguousTime(local))
            {
                if (zone.GetAmbiguousTimeOffsets(local).Any(Inside)) yield return "[Ambiguous local time] " + line;
            }
            else if (Inside(zone.GetUtcOffset(local))) yield return line;
        }
    }

    string IEventDetails.Explain(UpdateEvent item) => Explain(item);

    public static string Explain(UpdateEvent item) => Explain(item, query =>
        Environment.OSVersion.Platform == PlatformID.Win32NT ? SystemEvents(query) : "System event log unavailable.");

    internal static string Explain(UpdateEvent item, Func<string, string> readEvents)
    {
        var lines = new List<string>
        {
            item.Title, FormattableString.Invariant($"{item.Id} revision {item.Revision}"),
            $"{item.Operation}  {item.Result}  {item.Code}  {item.Client}"
        };
        bool success = item.Result == "Succeeded";
        if (!success) lines.Add(Description(item.Code));
        if (item.LaterSuccessUtc > 0)
            lines.Add("Later success for this update and operation: " +
                new DateTime(item.LaterSuccessUtc, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture));
        const long interval = 5 * TimeSpan.TicksPerMinute;
        if (item.Utc >= interval && item.Utc <= DateTime.MaxValue.Ticks - interval)
        {
            var time = new DateTime(item.Utc, DateTimeKind.Utc);
            lines.Add(time.ToString("u", CultureInfo.InvariantCulture));
            if (!success)
            {
                lines.Add("Nearby System events within five minutes. Timing alone cannot establish the cause.");
                string from = time.AddTicks(-interval).ToString("o", CultureInfo.InvariantCulture);
                string to = time.AddTicks(interval).ToString("o", CultureInfo.InvariantCulture);
                lines.Add(readEvents($"*[System[TimeCreated[@SystemTime >= '{from}' and @SystemTime <= '{to}'] and " +
                    "(Level <= 3 or Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] or " +
                    "(Provider[@Name='User32'] and EventID=1074))]]"));
            }
        }
        else lines.Add("Update timestamp unavailable.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Description(string code) => code?.ToUpperInvariant() switch
    {
        "0X80070005" => "Access denied. Check permissions and security policy.",
        "0X80070070" => "Insufficient disk space. Check available storage and quotas.",
        "0X80070643" => "Installation failed. Inspect the installer log for the underlying error.",
        "0X80070652" => "Another installation is in progress.",
        "0X80072EE2" => "Network request timed out. Check update source connectivity.",
        "0X80072EE7" => "Server name resolution failed. Check DNS and proxy settings.",
        "0X800F081F" => "Servicing source files are missing. Review CBS.log.",
        "0X80248014" => "The update service is absent from the local Windows Update data store.",
        "0X80240016" => "Another installation is running or a restart is required.",
        "0X80240017" => "The update does not apply to this system.",
        "0X8024001E" => "The update service or operating system was shutting down.",
        "0X80240022" => "All requested updates failed. Check individual update results.",
        _ => "No specific diagnosis for this HRESULT. Review the servicing log."
    };

    private static string SystemEvents(string query)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query)
                { ReverseDirection = true });
            var lines = new List<string>();
            while (lines.Count < 12)
            {
                using var entry = reader.ReadEvent();
                if (entry == null) break;
                var utc = entry.TimeCreated?.ToUniversalTime();
                lines.Add(FormattableString.Invariant($"{utc:u}  {entry.ProviderName}  ID {entry.Id}  Level {entry.Level}"));
            }
            return lines.Count == 0 ? "No matching System events." : string.Join(Environment.NewLine, lines);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return "System event log unavailable.";
        }
    }
}
