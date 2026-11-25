using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// Reads a record's time from the #134 columns (step 4): the UTC instant, the offset in force when it was entered and
/// the zone the record keeps. Every reader goes through here, so a later change to the agency's
/// <see cref="ConfigurationKeys.TimeZoneId"/> never moves an old record's time, date or deadline.
/// </summary>
/// <remarks>
/// A row the startup backfill (<c>RecordTimeBackfill</c>) has not reached yet has empty columns. Only then is the old
/// column read, in the agency's zone, as the backfill itself would read it; this fallback goes when step 5 drops the
/// old columns.
/// </remarks>
public static class RecordTimes
{
    /// <summary>
    /// An arrest's or citation's time: the stored instant, offset and zone, or the wall-clock column read in
    /// <paramref name="fallbackZone"/> when the row has not been backfilled.
    /// </summary>
    public static AgencyLocalTime Read(DateTime? utc, short? offsetMinutes, string? timeZoneId, DateTime wallClock, TimeZoneInfo fallbackZone)
        => AgencyLocalTime.FromStored(utc, offsetMinutes, timeZoneId) ?? AgencyLocalTime.FromLocal(wallClock, fallbackZone);

    /// <summary>The instant of an arrest or citation time (see <see cref="Read"/>).</summary>
    public static DateTime Instant(DateTime? utc, DateTime wallClock, TimeZoneInfo fallbackZone)
        => utc is { } stored
            ? AsUtc(stored)
            : AgencyLocalTime.FromLocal(wallClock, fallbackZone).Utc;

    /// <summary>
    /// The date an arrest or citation happened on in its own zone: the stored instant plus its offset, or the
    /// wall-clock column's date when the row has not been backfilled (both name the same wall-clock time).
    /// </summary>
    public static DateTime LocalDate(DateTime? utc, short? offsetMinutes, DateTime wallClock)
        => AgencyLocalTime.FromStored(utc, offsetMinutes, null)?.Local.Date ?? wallClock.Date;

    /// <summary>
    /// An incident's Occurred On (a UTC instant) in the zone it was entered in: with the stored offset, or in
    /// <paramref name="fallbackZone"/> when the offset is empty.
    /// </summary>
    public static AgencyLocalTime Incident(DateTime occurredOnUtc, short? offsetMinutes, string? timeZoneId, TimeZoneInfo fallbackZone)
        => AgencyLocalTime.FromStored(occurredOnUtc, offsetMinutes, timeZoneId) ?? AgencyLocalTime.FromUtc(occurredOnUtc, fallbackZone);

    /// <summary>
    /// The label to show beside a stored time ("CDT"), or null when the row has not been backfilled and the screen
    /// should label it in the agency's zone as before.
    /// </summary>
    public static string? ZoneLabel(DateTime? utc, short? offsetMinutes, string? timeZoneId)
        => AgencyLocalTime.FromStored(utc, offsetMinutes, timeZoneId)?.ZoneLabel;

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
