using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// The zone a screen showed, and labelled, a time the user typed in (#134): the zone an incident time was converted
/// to UTC with, or the zone a citation's wall-clock issue and court times were read in. A Blazor circuit holds the
/// agency's zone from when it loaded, so after an admin changes <see cref="ConfigurationKeys.TimeZoneId"/> an open
/// page still shows the old zone. Tagging the record with the agency's new zone would then pair the time with a
/// zone it was not entered in, so the command carries the zone the screen used and the record is tagged with that.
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

    /// <summary>
    /// Empty, or a zone this host knows that has an IANA id fitting the record column. Records store IANA ids only
    /// (#196), so a Windows zone with no IANA equivalent is refused, as the agency setting refuses it.
    /// </summary>
    public static bool IsValid(string? timeZoneId)
        => string.IsNullOrWhiteSpace(timeZoneId)
           || (AgencyTimeZone.TryGetIanaId(timeZoneId, out var ianaId)
               && ianaId.Length <= RecordTimeZone.MaxIdLength);
}
