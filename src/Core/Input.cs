using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ServerPatch.Core;

public static class Versions
{
    public static bool Valid(string value) => value != null && value.Length <= 43 &&
        Regex.IsMatch(value, @"\A[0-9]{1,10}(?:\.[0-9]{1,10}){1,3}\z", RegexOptions.CultureInvariant) &&
        Version.TryParse(value, out _);

    public static Version Parse(string value)
    {
        if (!Valid(value)) throw new ArgumentException("Inserisci il numero di una versione stabile.");
        var v = Version.Parse(value);
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    public static int Compare(string left, string right) => Parse(left).CompareTo(Parse(right));
    public static bool Same(string left, string right) => Valid(left) && Valid(right) && Compare(left, right) == 0;
}

public static class Input
{
    public static bool PackageId(string id) => id != null && id.Length <= 100 &&
        !string.Equals(id, "all", StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(id, @"\A[a-zA-Z0-9]+(?:[_.-][a-zA-Z0-9]+)*\z", RegexOptions.CultureInvariant);

    public static bool Source(string source) => !string.IsNullOrWhiteSpace(source) && source.Length <= 2048 &&
        !source.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || ";,\"'\\?#".Contains(c)) &&
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    public static void Validate(Settings value)
    {
        if (value == null || value.StartHour is < 0 or > 23 || value.StartMinute is < 0 or > 59 ||
            value.GraceMinutes is < 1 or > 15 || value.ReserveGb is < 10 or > 9999 ||
            value.WindowMinutes is < 30 or > 720 || value.RestartAfterMinutes < 20 ||
            value.RestartAfterMinutes > value.WindowMinutes - 10)
            throw new ArgumentException("Pianificazione o spazio di riserva non validi. Controlla la finestra di manutenzione, l’orario di riavvio e lo spazio libero.");
        if (value.Policies == null || value.Mappings == null || value.Exclusions == null || value.Associations == null ||
            value.CachePath == null || value.OnlineSource != "" && !Source(value.OnlineSource) ||
            value.Exclusions.Any(id => !PackageId(id)) ||
            value.Associations.Any(p => string.IsNullOrWhiteSpace(p.Key) || !PackageId(p.Value)) ||
            value.Policies.Any(p => !PackageId(p.Key) || p.Value?.Bad == null ||
                p.Value.Good != "" && !Versions.Valid(p.Value.Good) || p.Value.Bad.Any(v => !Versions.Valid(v))))
            throw new ArgumentException("Controlla l’origine dei pacchetti, le esclusioni, le associazioni e i criteri per le versioni.");
        Products.Catalog(value.Mappings);
    }
}

public sealed class SystemClock : IClock
{
    public long UtcNow => DateTime.UtcNow.Ticks;
}

public static class Timing
{
    public const long Minute = TimeSpan.TicksPerMinute;

    public static DateTime NextStart(Settings settings, DateTime localNow)
    {
        var next = localNow.Date.AddHours(settings.StartHour).AddMinutes(settings.StartMinute);
        return next < localNow.AddMinutes(10) ? next.AddDays(1) : next;
    }

    public static long UtcTicks(DateTime local)
    {
        var wall = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsAmbiguousTime(wall) || TimeZoneInfo.Local.IsInvalidTime(wall))
            throw new InvalidOperationException("Il cambio dell’ora rende questo orario ambiguo o inesistente. Scegli un altro orario.");
        return TimeZoneInfo.ConvertTimeToUtc(wall).Ticks;
    }

    public static void Validate(Job job, long now)
    {
        if (!job.Deferred && (job.RestartUtc != 0 || job.EarlyRestart))
            throw new InvalidOperationException("La manutenzione immediata non può richiedere un riavvio.");
        if (job.Deferred && (job.StartUtc < now + Minute || job.StartUtc > now + 14 * TimeSpan.TicksPerDay ||
            job.StartUtc % TimeSpan.TicksPerSecond != 0))
            throw new InvalidOperationException("Pianifica l’intervento con un anticipo compreso tra un minuto e 14 giorni.");
        var window = job.EndUtc - job.StartUtc;
        if (window < 30 * Minute || window > 720 * Minute)
            throw new InvalidOperationException("Scegli una finestra di manutenzione da 30 minuti a 12 ore.");
        if (job.RestartUtc != 0 && (job.RestartUtc < job.StartUtc + 20 * Minute ||
            job.RestartUtc > job.EndUtc - 10 * Minute || job.RestartUtc % Minute != 0) ||
            job.EarlyRestart && job.RestartUtc == 0)
            throw new InvalidOperationException("Riserva almeno 20 minuti prima del riavvio e 10 dopo. Scegli un orario con i secondi a zero.");
    }

    public static void CheckMargin(Job job, long now)
    {
        long limit = job.RestartUtc == 0 ? job.EndUtc : job.RestartUtc;
        if (limit - now < (job.Updates.Count == 0 ? 10 : 15) * Minute)
            throw new InvalidOperationException("Il tempo rimasto non basta per avviare un’altra installazione.");
    }

    public static long RestartSlot(Job job, long now)
    {
        var slot = job.EarlyRestart ? (1 + (now + Minute - 1) / Minute) * Minute : job.RestartUtc;
        if (slot <= now || slot > job.RestartUtc)
            throw new InvalidOperationException("L’orario di riavvio autorizzato è trascorso o il preavviso è troppo breve.");
        return slot;
    }
}
