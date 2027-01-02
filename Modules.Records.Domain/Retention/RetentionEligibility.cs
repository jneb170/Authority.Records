using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Retention;

/// <summary>The record a date of a report's clock comes from.</summary>
public enum RetentionClockRecord
{
    Incident = 0,
    Arrest = 1,
    Citation = 2,
    Case = 3,
}

/// <summary>What happened to it that day.</summary>
public enum RetentionClockEvent
{
    Closed = 0,
    Voided = 1,

    /// <summary>The last change to a record that had ended, made on a later day.</summary>
    Changed = 2,

    /// <summary>The day the prosecution is recorded as concluded.</summary>
    ProsecutionConcluded = 3,
}

/// <summary>A day a retention period may count from, on the agency's calendar (roadmap 1.20R, D9).</summary>
public sealed record RetentionClock(DateOnly On, RetentionClockRecord Record, RetentionClockEvent Event)
{
    /// <summary>
    /// When a report ended: the later of its close or void and its last change, so that a close kept from before a report was reopened
    /// never counts. A deleted report ended with the change that deleted it. Null while it is open, or when no time was kept.
    /// </summary>
    public static RetentionClock? OfReport(RetentionClockRecord record, RecordStatus status, bool isDeleted,
        DateTime? closedAtUtc, DateTime? voidedAtUtc, DateTime? modifiedAtUtc, TimeZoneInfo zone) => status switch
    {
        RecordStatus.Closed or RecordStatus.Archived => Latest(record, RetentionClockEvent.Closed, closedAtUtc, modifiedAtUtc, zone),
        RecordStatus.Voided => Latest(record, RetentionClockEvent.Voided, voidedAtUtc, modifiedAtUtc, zone),
        _ => isDeleted ? Latest(record, RetentionClockEvent.Changed, null, modifiedAtUtc, zone) : null,
    };

    /// <summary>When a case ended, by the same rule: a suspended one can be taken up again.</summary>
    public static RetentionClock? OfCase(CaseStatus status, bool isDeleted, DateTime? closedAtUtc, DateTime? modifiedAtUtc, TimeZoneInfo zone) =>
        status == CaseStatus.Closed ? Latest(RetentionClockRecord.Case, RetentionClockEvent.Closed, closedAtUtc, modifiedAtUtc, zone)
        : isDeleted ? Latest(RetentionClockRecord.Case, RetentionClockEvent.Changed, null, modifiedAtUtc, zone)
        : null;

    /// <summary>
    /// The last change is asked for always: every save stamps one, so a record without one is a gap in the data, and is kept.
    /// </summary>
    private static RetentionClock? Latest(RetentionClockRecord record, RetentionClockEvent ended, DateTime? endedAtUtc, DateTime? modifiedAtUtc, TimeZoneInfo zone)
    {
        if (modifiedAtUtc is not { } modified)
            return null;
        var changedOn = DayOf(modified, zone);
        return endedAtUtc is { } at && DayOf(at, zone) is var endedOn && endedOn >= changedOn
            ? new RetentionClock(endedOn, record, ended)
            : new RetentionClock(changedOn, record, RetentionClockEvent.Changed);
    }

    /// <summary>The day it was in the agency's zone at <paramref name="utc"/>.</summary>
    private static DateOnly DayOf(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(utc, zone));
}

/// <summary>What the retention period of a unit is worked out from (roadmap 1.20R, D1, D4, D9 and D12).</summary>
/// <param name="Series">One of <see cref="RetentionSeries"/>.</param>
/// <param name="Band">The gravest offense's band; null for a series that is not a report's.</param>
/// <param name="Clocks">When each member, its case and each prosecution of it ended; null for one that has not, or whose day nobody knows.</param>
/// <param name="ProsecutionPending">An arrest, a citation or a filing of it has no prosecution recorded as concluded.</param>
/// <param name="HasUnclearedOffense">An offense of it is not cleared, as the schedule in force counts one (<see cref="RetentionRule.UnclearedKeeps"/>).</param>
/// <param name="HasEvidence">An evidence item is on it: kept until the owner decides how evidence custody ends with its report (D31).</param>
public sealed record RetentionUnit(
    string Series, RetentionBand? Band, IReadOnlyList<RetentionClock?> Clocks,
    bool ProsecutionPending = false, bool HasUnclearedOffense = false, bool HasEvidence = false);

public enum RetentionStanding
{
    /// <summary>No day is set on which the period ends.</summary>
    Kept = 0,

    /// <summary>The period ends on a day to come.</summary>
    NotYet = 1,

    /// <summary>The period has ended. Holds are asked separately: this alone never says a record may be destroyed.</summary>
    PeriodEnded = 2,
}

/// <summary>Where the agency's schedule leaves a unit. A kept one says nothing else, whatever keeps it.</summary>
public sealed record RetentionOutcome(
    RetentionStanding Standing, string? Series = null, RetentionBand? Band = null, RetentionClock? Clock = null, DateOnly? EligibleOn = null, string? ScheduleItem = null)
{
    public static RetentionOutcome Kept { get; } = new(RetentionStanding.Kept);

    /// <summary>
    /// What a reader is told: the outcome worked out from every record of the unit, where what they may see comes to the same by itself, and
    /// otherwise the plain "kept" of any other record. A date that rests on a sealed arrest would tell of it.
    /// </summary>
    /// <param name="ofWhatTheReaderSees">The outcome worked out as if the records hidden from the reader were not there.</param>
    public RetentionOutcome ToldAs(RetentionOutcome ofWhatTheReaderSees) =>
        // Two members may have ended the same day: the reader's own basis is told, never the hidden one's.
        this with { Clock = null } == ofWhatTheReaderSees with { Clock = null } && Clock?.On == ofWhatTheReaderSees.Clock?.On
            ? ofWhatTheReaderSees
            : Kept;
}

/// <summary>
/// When the retention period of a unit ends (roadmap 1.20R): worked out on read from the facts, the rule in force and the agency's day,
/// never stored, as a stored date would outlive a reopened report or a tightened rule.
/// </summary>
public static class RetentionEligibility
{
    public static RetentionOutcome Of(RetentionUnit unit, RetentionRule rule, DateOnly today)
    {
        if (rule.Years is not { } years
            || unit.HasEvidence
            || (rule.ConclusionRequired && unit.ProsecutionPending)
            || (rule.UnclearedKeeps && unit.HasUnclearedOffense)
            || unit.Clocks.Count == 0
            || unit.Clocks.Any(c => c is null))
            return RetentionOutcome.Kept;

        var clock = unit.Clocks.OfType<RetentionClock>().OrderByDescending(c => c.On).ThenBy(c => c.Record).ThenBy(c => c.Event).First();
        var eligibleOn = EligibleOn(clock.On, years);
        return new RetentionOutcome(today >= eligibleOn ? RetentionStanding.PeriodEnded : RetentionStanding.NotYet,
            unit.Series, unit.Band, clock, eligibleOn, rule.ScheduleItem);
    }

    /// <summary>The day after the anniversary, so that the years are whole at whatever hour of the day the clock started.</summary>
    public static DateOnly EligibleOn(DateOnly clock, int years) => clock.AddYears(years).AddDays(1);
}
