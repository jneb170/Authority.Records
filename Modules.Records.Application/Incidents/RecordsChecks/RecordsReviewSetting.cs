using System.Globalization;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.RecordsChecks;

/// <summary>
/// The agency's <see cref="ConfigurationKeys.RecordsReviewFrom"/> (post-MVP item 14, decision 1): "Off", or the day Records'
/// check of approved incident reports starts. One reading for the catalog, the set command and everything that lists or
/// marks a report.
/// </summary>
public static class RecordsReviewSetting
{
    /// <summary>What an administrator may type to switch it on from today: stored as today's date in the agency's time zone.</summary>
    public const string On = "On";

    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>The day a value names, or null: "Off", "On" and anything else name none.</summary>
    public static DateOnly? TryParseDay(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        && day.Year is >= 2000 and <= 2100
            ? day
            : null;

    public static bool IsOff(string? value) =>
        string.Equals(value?.Trim(), ConfigurationKeys.DefaultRecordsReviewFrom, StringComparison.OrdinalIgnoreCase);

    public static bool IsOn(string? value) => string.Equals(value?.Trim(), On, StringComparison.OrdinalIgnoreCase);

    /// <summary>The stored form: "Off", "On" (which the set command replaces with today before it stores it) or the day.</summary>
    public static string Canonical(string value) =>
        IsOff(value) ? ConfigurationKeys.DefaultRecordsReviewFrom
        : IsOn(value) ? On
        : TryParseDay(value) is { } day ? day.ToString(DateFormat, CultureInfo.InvariantCulture)
        : value.Trim();

    /// <summary>Null, or why the catalog refuses the value. That the day is not past is the set command's rule: the catalog has no agency clock.</summary>
    public static string? Check(string value) =>
        IsOff(value) || IsOn(value) || TryParseDay(value) is not null
            ? null
            : "RecordsReviewFrom must be Off, On (which starts it today) or the day it starts, written yyyy-MM-dd, for example 2027-01-04.";

    /// <summary>What the application uses for a stored value: the day, or "Off" for anything else.</summary>
    public static string Resolve(string? stored) =>
        TryParseDay(stored) is { } day ? day.ToString(DateFormat, CultureInfo.InvariantCulture) : ConfigurationKeys.DefaultRecordsReviewFrom;

    /// <summary>The day the check starts for the agency, or null while it is off.</summary>
    public static DateOnly? From(AgencySettings settings) => TryParseDay(settings.Effective(ConfigurationKeys.RecordsReviewFrom));

    /// <summary>The agency's time zone, as its other readers take it.</summary>
    public static TimeZoneInfo Zone(AgencySettings settings) => AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));

    /// <summary>
    /// The first instant of the day the check starts, in the agency's time zone: a report approved at or after it is
    /// covered. Null while the check is off.
    /// </summary>
    public static DateTime? FromUtc(AgencySettings settings) =>
        From(settings) is { } day ? AgencyTimeZone.DayStartUtc(day, Zone(settings)) : null;

    /// <summary>Today in the agency's time zone.</summary>
    public static DateOnly Today(AgencySettings settings, DateTime utcNow) =>
        DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(utcNow, Zone(settings)));

    /// <summary>
    /// The value the set command stores for <paramref name="given"/> (canonical), or why it is refused (decision 1): "On" is
    /// today; a day before today is refused, since reports approved before the check was switched on are never listed. The
    /// day already in use is kept as it is, so saving the page again changes nothing, and so is "On" typed where the check
    /// already runs: moving its day would take the reports still waiting off the list without a word.
    /// </summary>
    public static (string? Value, string? Refusal) ForStoring(string given, AgencySettings settings, DateTime utcNow)
    {
        var today = Today(settings, utcNow);
        if (IsOn(given))
            return ((From(settings) is { } inUse && inUse <= today ? inUse : today).ToString(DateFormat, CultureInfo.InvariantCulture), null);
        if (TryParseDay(given) is { } day && day < today && day != From(settings))
            return (null, $"Records' check can start today ({today.ToString(DateFormat, CultureInfo.InvariantCulture)}) or later. " +
                          "Reports approved before it was switched on are never listed.");
        return (given, null);
    }
}
