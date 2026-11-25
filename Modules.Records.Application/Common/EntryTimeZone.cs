using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// The zone a screen used to turn a wall-clock time the user typed into UTC (#134). A Blazor circuit holds the
/// agency's zone from when it loaded, so after an admin changes <see cref="ConfigurationKeys.TimeZoneId"/> an open
/// page still converts with the old zone. Tagging the record with the agency's new zone would then pair the
/// instant with an offset it was not entered in, so the command carries the zone the screen used and the record
/// is tagged with that.
/// </summary>
public static class EntryTimeZone
{
    public const string InvalidMessage = "The time zone the time was entered in is not a known time zone.";

    /// <summary>
    /// The zone named by <paramref name="timeZoneId"/>, or <paramref name="fallback"/> (the agency's current
    /// zone) when the command names none.
    /// </summary>
    public static TimeZoneInfo? Resolve(string? timeZoneId, Func<TimeZoneInfo?> fallback)
        => AgencyTimeZone.TryFind(timeZoneId, out var zone) ? zone : fallback();

    /// <summary>Empty, or a zone this host knows whose id fits the record column.</summary>
    public static bool IsValid(string? timeZoneId)
        => string.IsNullOrWhiteSpace(timeZoneId)
           || (AgencyTimeZone.TryFind(timeZoneId, out var zone)
               && AgencyTimeZone.IanaId(zone).Length <= RecordTimeZone.MaxIdLength);
}
