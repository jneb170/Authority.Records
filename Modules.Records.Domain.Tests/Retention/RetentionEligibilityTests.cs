using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Domain.Tests.Retention;

/// <summary>When a report's retention period ends, and what a reader is told of it (roadmap 1.20R, D1, D9 and D12).</summary>
public sealed class RetentionEligibilityTests
{
    private static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    private static readonly RetentionRule TenYears = RetentionRule.ForReports(10, "item 1", RetentionBand.D);

    private static DateTime Utc(int year, int month, int day, int hour = 18, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static RetentionClock Clock(DateOnly on, RetentionClockRecord record = RetentionClockRecord.Incident) => new(on, record, RetentionClockEvent.Closed);

    private static RetentionUnit Unit(params RetentionClock?[] clocks) => new(RetentionSeries.IncidentFamily, RetentionBand.D, clocks);

    // ---- When a record ended ----

    [Fact]
    public void A_report_ended_with_its_close_or_with_a_later_days_change()
    {
        RetentionClock? Of(RecordStatus status, DateTime? closed, DateTime? modified, bool deleted = false, DateTime? voided = null) =>
            RetentionClock.OfReport(RetentionClockRecord.Arrest, status, deleted, closed, voided, modified, Central);

        // The close and the change that made it are the same act.
        Assert.Equal(new RetentionClock(new(2020, 3, 5), RetentionClockRecord.Arrest, RetentionClockEvent.Closed),
            Of(RecordStatus.Closed, Utc(2020, 3, 5), Utc(2020, 3, 5, 18, 1)));
        // A close kept from before the report was reopened is older than the last change.
        Assert.Equal(new RetentionClock(new(2021, 7, 1), RetentionClockRecord.Arrest, RetentionClockEvent.Changed),
            Of(RecordStatus.Archived, Utc(2020, 3, 5), Utc(2021, 7, 1)));
        // One closed before the time was kept has its last change.
        Assert.Equal(new(2021, 7, 1), Of(RecordStatus.Closed, null, Utc(2021, 7, 1))!.On);
        Assert.Equal(new RetentionClock(new(2020, 3, 5), RetentionClockRecord.Arrest, RetentionClockEvent.Voided),
            Of(RecordStatus.Voided, Utc(2019, 1, 1), Utc(2020, 3, 5), voided: Utc(2020, 3, 5)));
        Assert.Equal(new RetentionClock(new(2021, 7, 1), RetentionClockRecord.Arrest, RetentionClockEvent.Changed),
            Of(RecordStatus.Open, null, Utc(2021, 7, 1), deleted: true));
        // Open, whatever an earlier close says, and one whose last change nobody kept.
        Assert.Null(Of(RecordStatus.Open, Utc(2020, 3, 5), Utc(2021, 7, 1)));
        Assert.Null(Of(RecordStatus.Draft, null, Utc(2021, 7, 1)));
        Assert.Null(Of(RecordStatus.Closed, Utc(2020, 3, 5), null));
    }

    [Theory]
    [InlineData(CaseStatus.Closed, false, "2020-03-05", RetentionClockEvent.Closed)]
    [InlineData(CaseStatus.Active, false, null, null)]
    [InlineData(CaseStatus.Unassigned, false, null, null)]
    [InlineData(CaseStatus.Active, true, "2020-03-05", RetentionClockEvent.Changed)]
    public void A_case_ended_when_it_was_closed(CaseStatus status, bool deleted, string? on, RetentionClockEvent? what)
    {
        var clock = RetentionClock.OfCase(status, deleted, Utc(2020, 3, 5), Utc(2020, 3, 5), Central);
        Assert.Equal(on is null ? null : DateOnly.Parse(on), clock?.On);
        Assert.Equal(what, clock?.Event);
    }

    [Fact]
    public void The_day_is_the_agencys_on_both_sides_of_midnight_UTC()
    {
        DateOnly Day(DateTime at, TimeZoneInfo zone) => RetentionClock.OfReport(RetentionClockRecord.Incident, RecordStatus.Closed, false, at, null, at, zone)!.On;

        Assert.Equal(new(2020, 3, 4), Day(Utc(2020, 3, 5, 5, 59), Central)); // 11:59 PM the day before
        Assert.Equal(new(2020, 3, 5), Day(Utc(2020, 3, 5, 6, 0), Central));
        Assert.Equal(new(2020, 3, 5), Day(Utc(2020, 3, 5, 23, 59), Central));
        Assert.Equal(new(2020, 3, 5), Day(Utc(2020, 3, 5, 0, 0), TimeZoneInfo.Utc));
    }

    // ---- When the period ends ----

    [Theory]
    [InlineData("2020-03-05", 10, "2030-03-06")]
    [InlineData("2020-02-29", 1, "2021-03-01")]
    [InlineData("2020-02-29", 4, "2024-03-01")]
    [InlineData("2020-03-05", 0, "2020-03-06")]
    public void The_period_ends_the_day_after_its_last_anniversary(string clock, int years, string endsOn) =>
        Assert.Equal(DateOnly.Parse(endsOn), RetentionEligibility.EligibleOn(DateOnly.Parse(clock), years));

    [Fact]
    public void The_last_member_to_end_counts_and_the_day_itself_is_the_first()
    {
        var unit = Unit(Clock(new(2019, 1, 1)), Clock(new(2020, 3, 5), RetentionClockRecord.Case), Clock(new(2018, 6, 1), RetentionClockRecord.Arrest));

        var before = RetentionEligibility.Of(unit, TenYears, new(2030, 3, 5));
        Assert.Equal(new RetentionOutcome(RetentionStanding.NotYet, RetentionSeries.IncidentFamily, RetentionBand.D,
            Clock(new(2020, 3, 5), RetentionClockRecord.Case), new(2030, 3, 6), "item 1"), before);
        Assert.Equal(before with { Standing = RetentionStanding.PeriodEnded }, RetentionEligibility.Of(unit, TenYears, new(2030, 3, 6)));
    }

    [Fact]
    public void What_keeps_a_report_leaves_nothing_but_kept()
    {
        var (today, ended) = (new DateOnly(2100, 1, 1), Clock(new(2020, 3, 5)));
        RetentionOutcome Of(RetentionUnit unit, RetentionRule rule) => RetentionEligibility.Of(unit, rule, today);

        Assert.Same(RetentionOutcome.Kept, Of(Unit(ended), RetentionRule.Keep));
        Assert.Same(RetentionOutcome.Kept, Of(Unit(ended, null), TenYears)); // one member hasn't ended
        Assert.Same(RetentionOutcome.Kept, Of(Unit(), TenYears));
        Assert.Same(RetentionOutcome.Kept, Of(Unit(ended) with { HasEvidence = true }, TenYears));
        Assert.Same(RetentionOutcome.Kept, Of(Unit(ended) with { ProsecutionPending = true }, TenYears));

        // Each only where the rule asks for it.
        var uncleared = Unit(ended) with { HasUnclearedOffense = true };
        Assert.Equal(RetentionStanding.PeriodEnded, Of(uncleared, TenYears).Standing);
        Assert.Same(RetentionOutcome.Kept, Of(uncleared, RetentionRule.ForReports(10, "1", RetentionBand.A)));
        Assert.Same(RetentionOutcome.Kept, Of(uncleared, RetentionRule.ForReports(10, "1", RetentionBand.D, unclearedKeeps: true)));
        Assert.Equal(RetentionStanding.PeriodEnded,
            Of(Unit(ended) with { ProsecutionPending = true }, RetentionRule.ForReports(10, "1", RetentionBand.D, conclusionRequired: false)).Standing);
    }

    // ---- What a reader is told ----

    [Fact]
    public void A_reader_is_told_the_outcome_only_where_what_they_see_comes_to_the_same()
    {
        var today = new DateOnly(2026, 6, 1);
        RetentionOutcome Of(RetentionBand band, params RetentionClock?[] clocks) => RetentionEligibility.Of(Unit(clocks) with { Band = band }, TenYears, today);
        var (incident, arrest) = (Clock(new(2020, 3, 5)), Clock(new(2021, 1, 1), RetentionClockRecord.Arrest));

        // A hidden arrest that ended earlier, in no graver band, moves nothing: the reader's own answer is right.
        var earlier = Clock(new(2019, 1, 1), RetentionClockRecord.Arrest);
        Assert.Equal(Of(RetentionBand.D, incident), Of(RetentionBand.D, incident, earlier).ToldAs(Of(RetentionBand.D, incident)));
        // One that gives the date, the band, or keeps it all says "kept", as a report kept for any other reason does.
        Assert.Same(RetentionOutcome.Kept, Of(RetentionBand.D, incident, arrest).ToldAs(Of(RetentionBand.D, incident)));
        Assert.Same(RetentionOutcome.Kept, Of(RetentionBand.C, incident).ToldAs(Of(RetentionBand.D, incident)));
        Assert.Equal(RetentionOutcome.Kept, Of(RetentionBand.D, incident, null).ToldAs(Of(RetentionBand.D, incident)));
        // And where what they see would keep it, the date rests on something they don't.
        Assert.Same(RetentionOutcome.Kept, Of(RetentionBand.D, incident).ToldAs(RetentionOutcome.Kept));
    }

    [Fact]
    public void Two_that_ended_the_same_day_are_told_by_the_one_the_reader_sees()
    {
        var day = new DateOnly(2020, 3, 5);
        var (hidden, seen) = (Clock(day, RetentionClockRecord.Incident), Clock(day, RetentionClockRecord.Case));
        var told = RetentionEligibility.Of(Unit(hidden, seen), TenYears, new(2026, 6, 1)).ToldAs(RetentionEligibility.Of(Unit(seen), TenYears, new(2026, 6, 1)));

        Assert.Equal(RetentionClockRecord.Case, told.Clock!.Record);
        Assert.Equal(new(2030, 3, 6), told.EligibleOn);
    }
}
