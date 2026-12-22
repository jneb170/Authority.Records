namespace Modules.Records.Domain.Common;

/// <summary>
/// Resolves a stored <see cref="ConfigurationKeys.TimeZoneId"/> value into a
/// <see cref="TimeZoneInfo"/>, applying the <see cref="ConfigurationKeys.DefaultTimeZoneId"/>
/// (Central) when the value is missing or unrecognized, and falling back to UTC only if even the
/// default cannot be resolved on the host. Mirrors <see cref="LockTimeout.FromConfigValue"/> so the
/// timezone setting is interpreted identically wherever it is read.
/// </summary>
public static class AgencyTimeZone
{
    public static TimeZoneInfo FromConfigValue(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && TryResolve(value.Trim(), out var configured))
            return configured;

        if (TryResolve(ConfigurationKeys.DefaultTimeZoneId, out var fallback))
            return fallback;

        // A stripped host that can't even resolve the default still must not crash the print.
        return TimeZoneInfo.Utc;
    }

    /// <summary>
    /// The agency wall-clock time of a UTC instant. A <see cref="DateTimeKind.Unspecified"/> value
    /// (as EF materializes from SQLite) is read as UTC; a <see cref="DateTimeKind.Local"/> one is
    /// converted to UTC first.
    /// </summary>
    public static DateTime ToAgencyTime(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(
            utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc),
            zone);

    /// <summary>
    /// The IANA id ("America/Chicago") for a <see cref="ConfigurationKeys.TimeZoneId"/> value. An IANA id is
    /// returned as given (trimmed); a Windows id ("Central Standard Time") is converted to its IANA
    /// equivalent. False when the value names no zone this host knows, or a Windows zone with no IANA
    /// equivalent. The setting is stored as IANA only (decided in #196).
    /// </summary>
    public static bool TryGetIanaId(string? value, out string ianaId)
    {
        ianaId = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var id = value.Trim();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            return false;

        if (zone.HasIanaId)
        {
            ianaId = zone.Id;
            return true;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var converted) && converted is not null)
        {
            ianaId = converted;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The IANA id of a resolved zone, for storing on a record. A zone found by its Windows id is converted;
    /// one with no IANA equivalent keeps the id it has.
    /// </summary>
    public static string IanaId(TimeZoneInfo zone)
    {
        if (zone.HasIanaId)
            return zone.Id;

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var converted) && converted is not null
            ? converted
            : zone.Id;
    }

    /// <summary>
    /// The zone's abbreviation at a UTC instant: "CST" or "CDT" from the zone's standard or daylight name
    /// ("Central Daylight Time"), or the UTC offset ("UTC-05:00") when the name does not abbreviate cleanly.
    /// Taken from the instant, not a wall-clock time: in the repeated fall-back hour 01:30 is both CDT and CST.
    /// </summary>
    public static string Abbreviation(TimeZoneInfo zone, DateTime utc)
    {
        var instant = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return Abbreviation(zone.IsDaylightSavingTime(instant), zone.GetUtcOffset(instant), zone);
    }

    /// <summary>The abbreviation for a known daylight-saving state and offset in <paramref name="zone"/>.</summary>
    public static string Abbreviation(bool isDaylightSaving, TimeSpan offset, TimeZoneInfo zone)
    {
        if (zone == TimeZoneInfo.Utc || zone.Id is "UTC" or "Etc/UTC")
            return "UTC";

        var name = isDaylightSaving ? zone.DaylightName : zone.StandardName;
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is >= 2 and <= 4 && words.All(w => char.IsLetter(w[0])))
            return string.Concat(words.Select(w => char.ToUpperInvariant(w[0])));

        return $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
    }

    /// <summary>The zone a stored id names, if this host knows it (an IANA or a Windows id).</summary>
    public static bool TryFind(string? value, out TimeZoneInfo zone)
    {
        if (!string.IsNullOrWhiteSpace(value))
            return TryResolve(value.Trim(), out zone);

        zone = TimeZoneInfo.Utc;
        return false;
    }

    private static bool TryResolve(string id, out TimeZoneInfo zone)
    {
        try
        {
            // .NET resolves both IANA ("America/Chicago") and Windows ("Central Standard Time")
            // ids on Windows and Linux, so an agency may store whichever form it knows.
            zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        // On Linux an id naming a folder of the zone database ("America", "Etc") is refused as a SecurityException, and one
        // the system cannot open as another I/O error: each is a zone this server does not know, never an error of ours.
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException
                                       or UnauthorizedAccessException or IOException or ArgumentException)
        {
            zone = TimeZoneInfo.Utc;
            return false;
        }
    }

    /// <summary>The agency's day <paramref name="day"/> begins at this UTC instant; a midnight the clocks skip reads as the hour after.</summary>
    public static DateTime DayStartUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        for (var hour = 0; hour < 3; hour++)
        {
            var candidate = local.AddHours(hour);
            if (!zone.IsInvalidTime(candidate))
                return TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
        }
        return DateTime.SpecifyKind(local, DateTimeKind.Utc);
    }
}
