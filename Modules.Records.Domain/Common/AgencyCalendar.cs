namespace Modules.Records.Domain.Common;

/// <summary>
/// Now, and the zone of the acting agency, for an aggregate that dates something itself. The day it is, or was, is the
/// agency's: in a Central evening the UTC date is already tomorrow.
/// </summary>
public sealed record AgencyCalendar(DateTime UtcNow, TimeZoneInfo Zone)
{
    public DateTime Today => DateOf(UtcNow);

    /// <summary>The agency's calendar date of a UTC instant.</summary>
    public DateTime DateOf(DateTime utc) => AgencyTimeZone.ToAgencyTime(utc, Zone).Date;
}
