using System.Globalization;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Services;

/// <summary>
/// Converts stored UTC timestamps to the active agency's wall-clock time (issue #95).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DateTime.ToLocalTime"/> in Blazor Server converts to the <em>server's</em> zone, which is UTC in
/// the production container, so a Texas agency saw every time 5-6 hours ahead (and <see cref="DateTime.Today"/>
/// rolled over at 6-7 PM). The agency's <see cref="ConfigurationKeys.TimeZoneId"/> (default Central) is resolved
/// once per circuit, the same way the Texas citation PDF does it.
/// </para>
/// <para>
/// <see cref="Shared.MainLayout"/> awaits <see cref="EnsureLoadedAsync"/> before rendering the page body, so
/// pages and components can call the synchronous members. Pages rendered without MainLayout (print layouts)
/// must await it themselves. Until loaded, the default zone is used.
/// </para>
/// </remarks>
public interface IAgencyClock
{
    TimeZoneInfo TimeZone { get; }

    /// <summary>Loads the active agency's zone (no-op once loaded). Never throws: falls back to the default zone.</summary>
    Task EnsureLoadedAsync();

    /// <summary>Forgets the loaded zone, e.g. after the active agency changes.</summary>
    void Reset();

    /// <summary>Current wall-clock time in the agency's zone.</summary>
    DateTime Now { get; }

    /// <summary>Today's date in the agency's zone.</summary>
    DateTime Today { get; }

    /// <summary>Converts a stored UTC timestamp to agency wall-clock time.</summary>
    DateTime ToAgencyTime(DateTime utc);

    /// <summary>Converts an agency wall-clock time (e.g. from a datetime-local input) to UTC.</summary>
    DateTime ToUtc(DateTime agencyLocal);

    /// <summary>Formats a stored UTC timestamp in agency time, optionally followed by the zone abbreviation (CST/CDT).</summary>
    string Format(DateTime utc, string format, bool withZone = false);

    /// <summary>Formats a nullable UTC timestamp; returns <paramref name="empty"/> when null.</summary>
    string Format(DateTime? utc, string format, bool withZone = false, string empty = "");

    /// <summary>
    /// The zone abbreviation (CST/CDT) in force at an agency wall-clock time, for labelling a time that is
    /// already local, such as an arrest time or a datetime-local input (#134: every time shown carries its zone).
    /// </summary>
    string ZoneLabel(DateTime agencyLocal);

    /// <summary>The agency's policy for entered times that are ambiguous or do not exist (#134), loaded with the zone.</summary>
    LocalTimeEntryPolicy EntryPolicy { get; }

    /// <summary>
    /// The pattern for a time of day under the agency's <see cref="ConfigurationKeys.TimeDisplayFormat"/>: "HH:mm"
    /// (the default) or "h:mm tt". Pass it, or <see cref="DateTimePattern"/>, wherever a screen shows a time.
    /// </summary>
    string TimePattern { get; }

    /// <summary>The pattern for a date and time: "MM/dd/yyyy" followed by <see cref="TimePattern"/>.</summary>
    string DateTimePattern { get; }

    /// <summary>
    /// Reads a wall-clock time typed on a screen labelled with <see cref="TimeZone"/>, under <see cref="EntryPolicy"/>,
    /// as the save will read it on the server where the command takes the typed time (#134); where a command takes a
    /// UTC instant (incidents, case activity and tasks), the screen's reading is the only one. A screen prompts when the
    /// result is not resolved.
    /// </summary>
    LocalTimeEntryResult ReadEntry(DateTime agencyLocal, AmbiguousTimeChoice? choice);

    /// <summary>
    /// The occurrence to send with a save for <paramref name="agencyLocal"/>: the user's <paramref name="choice"/>, or
    /// the one this circuit's <see cref="EntryPolicy"/> assumed for a repeated hour. Sending it means the server stores
    /// the time the screen labelled, even if the agency's setting changed after this circuit loaded it. Null for a
    /// time that is not ambiguous.
    /// </summary>
    AmbiguousTimeChoice? EntryChoice(DateTime agencyLocal, AmbiguousTimeChoice? choice);

    /// <summary>
    /// Formats a record's stored time in the zone it was entered in, followed by that zone's label (#134 step 4): the
    /// UTC instant plus the stored offset. A record the startup backfill has not reached (no offset) is formatted in
    /// the agency's zone, as before.
    /// </summary>
    string FormatRecordTime(DateTime utc, short? offsetMinutes, string? timeZoneId, string format);

    /// <summary>
    /// Formats an arrest or citation wall-clock time with the label of the zone it was entered in
    /// (<paramref name="storedZoneLabel"/>, from the record), or with the agency's zone when the record has none yet.
    /// </summary>
    string FormatWallClock(DateTime wallClock, string? storedZoneLabel, string format);
}

public sealed class AgencyClock(IAgencyConfigurationService configService, ILogger<AgencyClock> logger, TimeProvider timeProvider) : IAgencyClock
{
    private Task? _loading;

    public TimeZoneInfo TimeZone { get; private set; } = AgencyTimeZone.FromConfigValue(null);

    public LocalTimeEntryPolicy EntryPolicy { get; private set; } = LocalTimeEntryPolicy.Default;

    public string TimePattern => EntryPolicy.TimePattern;

    public string DateTimePattern => TimeDisplayFormats.DateTimePattern(EntryPolicy.TimeDisplay);

    public Task EnsureLoadedAsync() => _loading ??= LoadAsync();

    public void Reset() => _loading = null;

    private async Task LoadAsync()
    {
        try
        {
            var setting = await configService.GetAsync(ConfigurationKeys.TimeZoneId);
            TimeZone = AgencyTimeZone.FromConfigValue(setting?.Value);
        }
        catch (Exception ex)
        {
            // Super users have no agency, and a failed lookup must never break rendering.
            logger.LogDebug(ex, "Could not load the agency time zone; using the default.");
            TimeZone = AgencyTimeZone.FromConfigValue(null);
        }

        try
        {
            // Separately, so a failed policy lookup keeps the zone that loaded (#134).
            var ambiguous = await configService.GetAsync(ConfigurationKeys.AmbiguousLocalTime);
            var nonexistent = await configService.GetAsync(ConfigurationKeys.NonexistentLocalTime);
            EntryPolicy = LocalTimeEntryPolicy.FromConfigValues(ambiguous?.Value, nonexistent?.Value);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load the agency's time entry settings; using the defaults.");
            EntryPolicy = LocalTimeEntryPolicy.Default;
        }

        try
        {
            // Separately again, so a failed display lookup only falls back to the 24-hour clock and keeps the entry
            // settings above, which must match what the server's validation applies.
            var timeDisplay = await configService.GetAsync(ConfigurationKeys.TimeDisplayFormat);
            EntryPolicy = EntryPolicy with { TimeDisplay = TimeDisplayFormats.Normalize(timeDisplay?.Value) };
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load the agency's time display setting; using the 24-hour clock.");
        }
    }

    public DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(timeProvider.GetUtcNow().UtcDateTime, TimeZone);

    public DateTime Today => Now.Date;

    public DateTime ToAgencyTime(DateTime utc) => ToAgencyTime(utc, TimeZone);

    // Read exactly as the records read a wall-clock time (#134): a time in the spring-forward gap is moved forward
    // by the length of the gap, which is not an hour in every zone, and a repeated time is read as standard time.
    public DateTime ToUtc(DateTime agencyLocal) => AgencyLocalTime.FromLocal(agencyLocal, TimeZone).Utc;

    public string Format(DateTime utc, string format, bool withZone = false) => Format(utc, format, TimeZone, withZone);

    public string Format(DateTime? utc, string format, bool withZone = false, string empty = "")
        => utc.HasValue ? Format(utc.Value, format, withZone) : empty;

    public string ZoneLabel(DateTime agencyLocal)
    {
        // Label the instant the time will be saved as (see ToUtc): a time skipped when daylight saving starts is
        // saved after the gap, in daylight time, and a repeated fall-back time as standard time.
        var instant = ToUtc(agencyLocal);
        return Abbreviation(TimeZone.IsDaylightSavingTime(instant), TimeZone.GetUtcOffset(instant), TimeZone);
    }

    public LocalTimeEntryResult ReadEntry(DateTime agencyLocal, AmbiguousTimeChoice? choice)
        => LocalTimeEntry.Resolve(agencyLocal, TimeZone, choice, EntryPolicy);

    public AmbiguousTimeChoice? EntryChoice(DateTime agencyLocal, AmbiguousTimeChoice? choice)
        => choice ?? (ReadEntry(agencyLocal, null) is { IsResolved: true } read ? read.Time!.Value.ChoiceIn(TimeZone) : null);

    public string FormatRecordTime(DateTime utc, short? offsetMinutes, string? timeZoneId, string format)
    {
        if (AgencyLocalTime.FromStored(utc, offsetMinutes, timeZoneId) is not { } stored)
            return Format(utc, format, withZone: true);

        return $"{stored.Local.ToString(format, CultureInfo.InvariantCulture)} {stored.ZoneLabel}";
    }

    public string FormatWallClock(DateTime wallClock, string? storedZoneLabel, string format)
        => $"{wallClock.ToString(format, CultureInfo.InvariantCulture)} {storedZoneLabel ?? ZoneLabel(wallClock)}";

    internal static DateTime ToAgencyTime(DateTime utc, TimeZoneInfo zone)
        // EF materializes SQLite DateTimes as Kind=Unspecified; they are stored as UTC. ConvertTimeFromUtc throws
        // on Kind=Local, so normalise first (a Local value is converted to UTC properly).
        => TimeZoneInfo.ConvertTimeFromUtc(
            utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc),
            zone);

    internal static string Format(DateTime utc, string format, TimeZoneInfo zone, bool withZone)
    {
        var local = ToAgencyTime(utc, zone);
        // Invariant, as the filing packet and the daylight-saving prompts are: the pattern fixes the layout, so
        // "AM"/"PM" and the "/" date separator don't change with the server's culture.
        var text = local.ToString(format, CultureInfo.InvariantCulture);
        if (!withZone)
            return text;

        // Take the zone from the UTC instant, not the converted wall-clock time: in the repeated hour when
        // daylight saving ends, 01:30 local is both CDT and CST, and .NET reads an ambiguous local time as
        // standard time, which would label 01:30 CDT as CST.
        var instant = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return $"{text} {Abbreviation(zone.IsDaylightSavingTime(instant), zone.GetUtcOffset(instant), zone)}";
    }

    /// <summary>
    /// "CST"/"CDT" style abbreviation from the zone's standard/daylight name ("Central Daylight Time"), or a UTC
    /// offset ("UTC-05:00") when the name doesn't abbreviate cleanly. See <see cref="AgencyTimeZone.Abbreviation(bool, TimeSpan, TimeZoneInfo)"/>.
    /// </summary>
    internal static string Abbreviation(bool isDaylightSaving, TimeSpan offset, TimeZoneInfo zone)
        => AgencyTimeZone.Abbreviation(isDaylightSaving, offset, zone);
}
