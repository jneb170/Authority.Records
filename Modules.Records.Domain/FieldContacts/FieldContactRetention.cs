using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.FieldContacts;

/// <summary>
/// An agency's retention of its field contacts as it stands today (roadmap 1.17, D19): the instants before which a contact is past
/// its period, and the day holds are judged by. Worked out for each request from the agency's settings and time zone and never
/// stored, so a shorter period acts at once. Nothing is removed by it.
/// </summary>
/// <param name="Today">Today on the agency's calendar: a hold stands until its review date is behind it.</param>
/// <param name="BeforeUtc">A contact made before this is past the period every contact has.</param>
/// <param name="JuvenileBeforeUtc">The same for a juvenile's contact: the shorter of the two periods, so never earlier than <paramref name="BeforeUtc"/>.</param>
public sealed record FieldContactCutoffs(DateOnly Today, DateTime BeforeUtc, DateTime JuvenileBeforeUtc)
{
    /// <summary>The agency's periods or its day are not known: every contact is past its period and no hold by date stands (fails closed).</summary>
    public static readonly FieldContactCutoffs Unknown = new(
        DateOnly.MaxValue, DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));

    /// <summary>Nobody in particular reads: no contact is past its period.</summary>
    public static readonly FieldContactCutoffs Never = new(
        DateOnly.MinValue, DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));

    /// <summary>The cut-offs of an agency's two periods, in months, at <paramref name="nowUtc"/>.</summary>
    public static FieldContactCutoffs At(DateTime nowUtc, TimeZoneInfo zone, int months, int juvenileMonths)
    {
        var today = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(nowUtc, zone));
        // By local date: a contact is past its period from the start of a day, never part of the way through one.
        DateTime Before(int period) => AgencyTimeZone.DayStartUtc(today.AddMonths(-period), zone);
        return new FieldContactCutoffs(today, Before(months), Before(Math.Min(months, juvenileMonths)));
    }

    /// <summary>Whether a contact made at <paramref name="contactedAtUtc"/> is past its period; a hold or a tie may still keep it.</summary>
    public bool IsPast(DateTime contactedAtUtc, bool juvenile) => contactedAtUtc < (juvenile ? JuvenileBeforeUtc : BeforeUtc);
}

/// <summary>An agency's two retention periods and its time zone, from which <see cref="FieldContactCutoffs"/> are worked out.</summary>
public sealed record FieldContactRetention(int Months, int JuvenileMonths, TimeZoneInfo Zone)
{
    public FieldContactCutoffs At(DateTime nowUtc) => FieldContactCutoffs.At(nowUtc, Zone, Months, JuvenileMonths);

    /// <summary>
    /// The last day, on the agency's calendar, on which a contact made at <paramref name="contactedAtUtc"/> is within its period. It
    /// expires with the next one unless something keeps it.
    /// </summary>
    public DateOnly LastDayKept(DateTime contactedAtUtc, bool juvenile)
    {
        var period = juvenile ? Math.Min(Months, JuvenileMonths) : Months;
        var made = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(contactedAtUtc, Zone));
        // Counted back from today, as the cut-off is: where the months differ in length, several days can lead back to one (29, 30 and
        // 31 August less six months are all 28 February), and a contact of that day is within its period on each of them.
        var last = made.AddMonths(period);
        while (last.AddDays(1).AddMonths(-period) <= made)
            last = last.AddDays(1);
        return last;
    }
}
