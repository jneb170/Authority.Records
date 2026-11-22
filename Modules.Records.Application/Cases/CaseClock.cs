using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases;

/// <summary>
/// "Now" for the case queues: the current time, the agency's calendar (due dates are agency
/// dates) and the two intervals cases are measured against. Load it with
/// <see cref="CaseCommandSupport.GetClockAsync"/>.
/// </summary>
/// <param name="SupplementIntervalDays">Days an active case may go without a supplement; 0 when the agency doesn't require one.</param>
/// <param name="InCustodyFilingDays">The prosecutor's in-custody filing deadline in days from the arrest; 0 when not set.</param>
public sealed record CaseClock(DateTime NowUtc, TimeZoneInfo TimeZone, int StalledAfterDays, int SupplementIntervalDays, int InCustodyFilingDays = 0)
{
    /// <summary>
    /// An arrest's time in UTC. Arrest times are stored as the agency's wall-clock time, the way the
    /// arrest screen enters them.
    /// </summary>
    public DateTime ArrestTimeToUtc(DateTime agencyLocal) => AgencyLocalToUtc(agencyLocal, TimeZone);

    public static DateTime AgencyLocalToUtc(DateTime agencyLocal, TimeZoneInfo zone)
    {
        if (agencyLocal.Kind == DateTimeKind.Utc)
            return agencyLocal;
        var local = DateTime.SpecifyKind(agencyLocal, DateTimeKind.Unspecified);
        // A time in the spring-forward gap doesn't exist; read it with the standard offset.
        return zone.IsInvalidTime(local)
            ? DateTime.SpecifyKind(local - zone.BaseUtcOffset, DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>A draft whose in-custody defendant was arrested before this time is past the filing deadline; null when there is none.</summary>
    public DateTime? InCustodyFilingCutoffUtc => InCustodyFilingDays > 0 ? NowUtc.AddDays(-(InCustodyFilingDays + 1)) : null;

    /// <summary>Today in the agency's calendar. A task due today is not overdue until tomorrow.</summary>
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(NowUtc, TimeZone));

    /// <summary>Nothing logged, written or assigned since this time means "no recent activity".</summary>
    public DateTime StalledCutoffUtc => NowUtc.AddDays(-StalledAfterDays);

    public bool RequiresSupplements => SupplementIntervalDays > 0;

    /// <summary>
    /// An active case whose supplement clock started before this time (UTC) has an overdue
    /// progress supplement: the clock's start day plus the interval is before today. Null when
    /// the agency doesn't require progress supplements.
    /// </summary>
    public DateTime? SupplementCutoffUtc => RequiresSupplements
        ? ToUtc(Today.AddDays(-SupplementIntervalDays))
        : null;

    /// <summary>The agency date an instant falls on.</summary>
    public DateOnly AgencyDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(AsUtc(utc), TimeZone));

    /// <summary>
    /// When an active case's progress-supplement clock started: the latest of its last
    /// supplement, its assignment and the move into Active (pending statuses stop the clock, and a
    /// return to Active starts it again). Null for any other status.
    /// </summary>
    public static DateTime? SupplementClockStart(CaseReadModel r)
    {
        if (r.Status != nameof(CaseStatus.Active))
            return null;

        var start = r.StatusChangedAtUtc;
        if (r.AssignedAtUtc is { } assigned && assigned > start)
            start = assigned;
        if (r.LastSupplementAtUtc is { } written && written > start)
            start = written;
        return start;
    }

    /// <summary>The date the next progress supplement is due on an active case; null when none is required.</summary>
    public DateOnly? SupplementDueOn(CaseReadModel r) =>
        RequiresSupplements && SupplementClockStart(r) is { } start
            ? AgencyDate(start).AddDays(SupplementIntervalDays)
            : null;

    private DateTime ToUtc(DateOnly agencyDate)
    {
        var local = DateTime.SpecifyKind(agencyDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        // A day that starts inside a DST gap (none do at midnight in US zones) would throw; fall back to UTC midnight.
        return TimeZone.IsInvalidTime(local)
            ? DateTime.SpecifyKind(local, DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(local, TimeZone);
    }

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
        : value.ToUniversalTime();
}
