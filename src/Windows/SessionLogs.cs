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
        if (!cbs) return Tail(JobLines(job, errorsOnly), "Nessuna voce della sessione corrisponde ai filtri.");

        long end = job.EndedUtc == 0 ? clock.UtcNow : job.EndedUtc;
        if (job.StartedUtc <= 0 || end < job.StartedUtc) return "Intervallo della sessione non disponibile.";
        if (job.Baseline.Zone.Length > 0 && job.Baseline.Zone != zone.Id)
            return "Il fuso orario è cambiato dopo la sessione. Non è possibile associare con certezza gli orari del registro CBS.";
        try
        {
            return Tail(CbsLines(job.StartedUtc, end, errorsOnly), "Nessuna voce corrispondente negli ultimi 256 KiB di CBS.log.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return "CBS.log non disponibile. Verifica le autorizzazioni di accesso al registro di manutenzione.";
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
            string status = !item.Success ? "Operazione non riuscita" : item.RequiredReview ? "Da verificare" : "Operazione riuscita";
            string restart = item.Restart ? " Riavvio necessario." : "";
            yield return $"{status}  {item.Name} {item.Version} ({item.Id})  {item.Code} {item.Message}{restart}";
        }
        foreach (var warning in job.Warnings) yield return "Avviso  " + warning;
        if (!errorsOnly || job.Phase is Phase.Failed or Phase.ReviewRequired or Phase.Warnings)
            yield return $"{DisplayText.PhaseName(job.Phase)}  {job.Status}";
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
                if (zone.GetAmbiguousTimeOffsets(local).Any(Inside)) yield return "[Ora locale ambigua] " + line;
            }
            else if (Inside(zone.GetUtcOffset(local))) yield return line;
        }
    }

    string IEventDetails.Explain(UpdateEvent item) => Explain(item);

    public static string Explain(UpdateEvent item) => Explain(item, query =>
        Environment.OSVersion.Platform == PlatformID.Win32NT ? SystemEvents(query) : "Registro eventi di sistema non disponibile.");

    internal static string Explain(UpdateEvent item, Func<string, string> readEvents)
    {
        var lines = new List<string>
        {
            item.Title, FormattableString.Invariant($"{item.Id} revisione {item.Revision}"),
            $"{DisplayText.Operation(item.Operation)}  {DisplayText.Result(item.Result)}  {item.Code}  {item.Client}"
        };
        bool success = item.Result == "Succeeded";
        if (!success) lines.Add(Description(item.Code));
        if (item.LaterSuccessUtc > 0)
            lines.Add("La stessa operazione su questo aggiornamento è poi riuscita il " +
                new DateTime(item.LaterSuccessUtc, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture));
        const long interval = 5 * TimeSpan.TicksPerMinute;
        if (item.Utc >= interval && item.Utc <= DateTime.MaxValue.Ticks - interval)
        {
            var time = new DateTime(item.Utc, DateTimeKind.Utc);
            lines.Add(time.ToString("u", CultureInfo.InvariantCulture));
            if (!success)
            {
                lines.Add("Eventi di sistema nei cinque minuti precedenti e successivi. La vicinanza temporale non dimostra un nesso causale.");
                string from = time.AddTicks(-interval).ToString("o", CultureInfo.InvariantCulture);
                string to = time.AddTicks(interval).ToString("o", CultureInfo.InvariantCulture);
                lines.Add(readEvents($"*[System[TimeCreated[@SystemTime >= '{from}' and @SystemTime <= '{to}'] and " +
                    "(Level <= 3 or Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] or " +
                    "(Provider[@Name='User32'] and EventID=1074))]]"));
            }
        }
        else lines.Add("Data e ora dell'aggiornamento non disponibili.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string Description(string code) => code?.ToUpperInvariant() switch
    {
        "0X80070005" => "Accesso negato. Verifica le autorizzazioni e i criteri di sicurezza.",
        "0X80070070" => "Spazio su disco insufficiente. Verifica lo spazio libero e le quote.",
        "0X80070643" => "Installazione non riuscita. Consulta il registro del programma di installazione per individuarne la causa.",
        "0X80070652" => "È in corso un'altra installazione.",
        "0X80072EE2" => "Tempo di attesa scaduto. Verifica la connessione all'origine degli aggiornamenti.",
        "0X80072EE7" => "Impossibile risolvere il nome del server. Verifica le impostazioni DNS e del proxy.",
        "0X800F081F" => "Mancano i file di origine per la manutenzione. Consulta CBS.log.",
        "0X80248014" => "Il servizio di aggiornamento non è presente nell'archivio locale di Windows Update.",
        "0X80240016" => "È in corso un'altra installazione oppure è necessario un riavvio.",
        "0X80240017" => "L'aggiornamento non è applicabile a questo sistema.",
        "0X8024001E" => "Il servizio di aggiornamento o il sistema operativo era in fase di arresto.",
        "0X80240022" => "Nessuno degli aggiornamenti richiesti è riuscito. Controlla i singoli risultati.",
        _ => "Nessuna diagnosi specifica per questo codice HRESULT. Consulta il registro di manutenzione."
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
                lines.Add(FormattableString.Invariant($"{utc:u}  {entry.ProviderName}  ID {entry.Id}  Livello {entry.Level}"));
            }
            return lines.Count == 0 ? "Nessun evento di sistema corrispondente." : string.Join(Environment.NewLine, lines);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return "Registro eventi di sistema non disponibile.";
        }
    }
}
