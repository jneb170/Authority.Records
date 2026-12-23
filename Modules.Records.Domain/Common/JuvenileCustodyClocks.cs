using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>The times an agency holds a juvenile's custody to (post-MVP item 6, D6 and D7 of <c>Documents/specs/juvenile-custody.md</c>).</summary>
/// <param name="ProcessingHours">Most hours in a juvenile processing office; null where none are set, and only the hours gone are shown.</param>
/// <param name="ProcessingWarningHours">How many hours before that limit it is shown as due.</param>
/// <param name="ParentNoticeHours">Hours after the arrest from which a parent not told yet is shown as past the agency's own time.</param>
/// <param name="ReferralDays">Days after the arrest's day by which the case is referred or handled; null where none are set: no such clock.</param>
/// <param name="ReferralWarningDays">How many days before that one it is shown as due.</param>
public sealed record JuvenileCustodyLimits(int? ProcessingHours, int ProcessingWarningHours, int ParentNoticeHours, int? ReferralDays, int ReferralWarningDays);

/// <summary>
/// The clocks of a juvenile taken into custody (post-MVP item 6), worked out when asked for and never stored, as an adult's are
/// (<see cref="ArrestCustodyClocks"/>). A magistrate's hours and a release for want of probable cause are an adult's and have none here.
/// </summary>
public static class JuvenileCustodyClocks
{
    /// <summary>Where the agency held them after the processing office: a release from there does not say when they left the office.</summary>
    private static readonly IReadOnlyList<string> HeldElsewhere = [ArrestCustodyAnswers.Hospital, ArrestCustodyAnswers.Jail];

    /// <param name="custody">What is recorded; null while nobody has answered where the juvenile went.</param>
    /// <param name="zone">The arrest's own zone: the days to a referral are its calendar days.</param>
    public static IReadOnlyList<ArrestClock> For(
        ArrestCustodyEntry? custody, DateTime arrestedAtUtc, TimeZoneInfo zone, JuvenileCustodyLimits limits, DateTime nowUtc)
    {
        // A citation in place of custody is no custody, unless they were at the processing office first.
        if (custody?.Answer == ArrestCustodyAnswers.CitedAndReleased && custody.Juvenile?.ProcessingInAtUtc is null)
            return [];

        var clocks = new List<ArrestClock>();
        if (InProcessing(custody, arrestedAtUtc) is { } office)
            clocks.Add(ArrestCustodyClocks.Clock(ArrestClockKind.Processing, false, office.From, limits.ProcessingHours, limits.ProcessingWarningHours, office.Until, nowUtc));
        // No warning before it: the law asks for it promptly, so it is due from the start and only a late one is pointed out.
        clocks.Add(ArrestCustodyClocks.Clock(ArrestClockKind.ParentTold, false, arrestedAtUtc, limits.ParentNoticeHours, 0, ToldParentAt(custody), nowUtc));
        if (limits.ReferralDays is { } days)
            clocks.Add(Referral(custody?.Juvenile?.CaseHandledAtUtc, arrestedAtUtc, zone, days, limits.ReferralWarningDays, nowUtc));
        return clocks;
    }

    /// <summary>Whether they were brought to the processing office and have left it, with no time recorded for leaving.</summary>
    public static bool LeftUnrecorded(ArrestCustodyEntry custody) =>
        custody.Answer is not (null or ArrestCustodyAnswers.ProcessingOffice)
        && custody.Juvenile is { ProcessingInAtUtc: not null } && LeftProcessingAt(custody) is null;

    /// <summary>
    /// From when they were in the processing office, and until when: null for one who was not there, or who has left at a time nobody
    /// recorded. One nobody has answered for, or who is there with no arrival recorded, counts from the arrest: the most it can have been.
    /// </summary>
    private static (DateTime From, DateTime? Until)? InProcessing(ArrestCustodyEntry? custody, DateTime arrestedAtUtc)
    {
        if (custody?.Answer is null or ArrestCustodyAnswers.ProcessingOffice)
            return (custody?.Juvenile?.ProcessingInAtUtc ?? arrestedAtUtc, null);
        return custody.Juvenile?.ProcessingInAtUtc is { } brought && LeftProcessingAt(custody) is { } left ? (brought, left) : null;
    }

    /// <summary>
    /// When they left it: the time recorded, or else their release or handing over, which was from there.
    /// </summary>
    private static DateTime? LeftProcessingAt(ArrestCustodyEntry custody) =>
        custody.Juvenile?.ProcessingOutAtUtc ?? (HeldElsewhere.Contains(custody.Answer!) ? null : custody.ReleasedAtUtc);

    /// <summary>When a parent, a guardian or the adult they live with was told, or took them home.</summary>
    private static DateTime? ToldParentAt(ArrestCustodyEntry? custody) => ArrestCustodyClocks.Earliest(
        custody?.Juvenile?.ParentToldAtUtc,
        custody?.Juvenile?.ReleasedToRelation is { } adult && JuvenileAdults.MustBeTold.Contains(adult) ? custody.ReleasedAtUtc : null);

    /// <summary>
    /// "On or before the 10th day after the date the child is taken into custody" is kept until that day ends, on the calendar of the
    /// arrest's zone. The last second of the day is its limit, so that a page says the day itself.
    /// </summary>
    private static ArrestClock Referral(DateTime? handled, DateTime arrestedAtUtc, TimeZoneInfo zone, int days, int warningDays, DateTime nowUtc)
    {
        var arrested = AgencyLocalTime.FromUtc(arrestedAtUtc, zone).Local.Date;
        var due = AgencyLocalTime.FromLocal(arrested.AddDays(days + 1), zone).Utc.AddSeconds(-1);
        var warn = AgencyLocalTime.FromLocal(arrested.AddDays(Math.Max(0, days - warningDays)), zone).Utc;
        return new ArrestClock(ArrestClockKind.Referral, false, ArrestCustodyClocks.StateOf(arrestedAtUtc, due, warn, handled, nowUtc),
            arrestedAtUtc, null, due, warn, handled, days);
    }
}
