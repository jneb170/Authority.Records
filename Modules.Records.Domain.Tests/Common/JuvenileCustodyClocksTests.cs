using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// A juvenile's clocks (post-MVP item 6, D6 and D7), each at its edge. The Texas times are the law's: six hours in a juvenile processing
/// office (Family Code 52.025(d)) and a referral on or before the tenth day after the custody (58.001(c)); the parent's hours are the
/// agency's, because the law says "promptly" (52.02(b)).
/// </summary>
public sealed class JuvenileCustodyClocksTests
{
    private static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    // 11:30 PM on 14 June 2026, US Central: already the next day in UTC.
    private static readonly DateTime Arrested = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);
    private static readonly JuvenileCustodyLimits Texas = new(6, 2, 2, 10, 3);
    private static readonly JuvenileCustodyLimits Elsewhere = new(null, 2, 2, null, 3);

    private static ArrestCustodyEntry Went(string answer, JuvenileCustodyEntry? juvenile = null, double? releasedAfter = null) =>
        new(answer, ReleasedAtUtc: releasedAfter is { } hours ? Arrested.AddHours(hours) : null, Juvenile: juvenile);

    private static JuvenileCustodyEntry Office(double? inAfter, double? outAfter = null) =>
        new(ProcessingInAtUtc: inAfter is { } i ? Arrested.AddHours(i) : null, ProcessingOutAtUtc: outAfter is { } o ? Arrested.AddHours(o) : null);

    private static ArrestClock? Clock(ArrestClockKind kind, ArrestCustodyEntry? custody, double hoursGone, JuvenileCustodyLimits? limits = null, DateTime? arrested = null) =>
        JuvenileCustodyClocks.For(custody, arrested ?? Arrested, Central, limits ?? Texas, (arrested ?? Arrested).AddHours(hoursGone)).SingleOrDefault(c => c.Kind == kind);

    // ---- The processing office ----

    [Theory]
    [InlineData(4.99, ArrestClockState.Running)]
    [InlineData(5, ArrestClockState.Due)]
    [InlineData(7, ArrestClockState.Due)]       // "not longer than six hours": the sixth hour itself is in time
    [InlineData(7.01, ArrestClockState.Past)]
    public void The_processing_office_clock_runs_six_hours_from_the_arrival(double hours, ArrestClockState state)
    {
        var clock = Clock(ArrestClockKind.Processing, Went(ArrestCustodyAnswers.ProcessingOffice, Office(1)), hours)!;
        Assert.Equal((state, Arrested.AddHours(1), 6, Arrested.AddHours(7)), (clock.State, clock.StartedAtUtc, clock.LimitHours, clock.DueAtUtc));
    }

    [Fact]
    public void With_no_arrival_recorded_or_nobody_having_answered_it_runs_from_the_arrest()
    {
        foreach (var custody in new[] { null, Went(ArrestCustodyAnswers.ProcessingOffice) })
            Assert.Equal((Arrested, ArrestClockState.Past), (Clock(ArrestClockKind.Processing, custody, 6.01)!.StartedAtUtc, Clock(ArrestClockKind.Processing, custody, 6.01)!.State));
    }

    [Theory]
    [InlineData(7, ArrestClockState.Met)]
    [InlineData(7.02, ArrestClockState.MetLate)]
    public void Leaving_the_office_stops_it_and_so_does_a_release_from_there(double left, ArrestClockState state)
    {
        Assert.Equal(state, Clock(ArrestClockKind.Processing, Went(ArrestCustodyAnswers.JuvenileFacility, Office(1, left)), 40)!.State);
        foreach (var answer in new[] { ArrestCustodyAnswers.ReleasedToAdult, ArrestCustodyAnswers.School, ArrestCustodyAnswers.OtherAgency, ArrestCustodyAnswers.JuvenileFacility })
            Assert.Equal(state, Clock(ArrestClockKind.Processing, Went(answer, Office(1), releasedAfter: left), 40)!.State);
    }

    [Theory]
    [InlineData(ArrestCustodyAnswers.Hospital)]
    [InlineData(ArrestCustodyAnswers.Jail)]
    public void A_release_from_where_they_were_held_next_does_not_say_when_they_left_the_office(string answer)
    {
        var custody = Went(answer, Office(1), releasedAfter: 30);
        Assert.Null(Clock(ArrestClockKind.Processing, custody, 40));
        Assert.True(JuvenileCustodyClocks.LeftUnrecorded(custody));
        Assert.False(JuvenileCustodyClocks.LeftUnrecorded(Went(answer, Office(1, 3))));
    }

    [Fact]
    public void One_who_was_never_there_has_no_such_clock_and_one_who_left_at_no_known_time_has_none_either()
    {
        Assert.Null(Clock(ArrestClockKind.Processing, Went(ArrestCustodyAnswers.ReleasedToAdult), 90));
        Assert.False(JuvenileCustodyClocks.LeftUnrecorded(Went(ArrestCustodyAnswers.ReleasedToAdult)));
        Assert.Null(Clock(ArrestClockKind.Processing, Went(ArrestCustodyAnswers.JuvenileFacility, Office(1)), 90));
        Assert.True(JuvenileCustodyClocks.LeftUnrecorded(Went(ArrestCustodyAnswers.JuvenileFacility, Office(1))));
        Assert.False(JuvenileCustodyClocks.LeftUnrecorded(Went(ArrestCustodyAnswers.ProcessingOffice, Office(1))));
    }

    // ---- The parent ----

    [Theory]
    [InlineData(1.99, ArrestClockState.Running)]
    [InlineData(2.01, ArrestClockState.Past)]
    public void A_parent_not_told_is_pointed_out_after_the_agencys_hours(double hours, ArrestClockState state) =>
        Assert.Equal(state, Clock(ArrestClockKind.ParentTold, Went(ArrestCustodyAnswers.ProcessingOffice), hours)!.State);

    [Fact]
    public void Telling_a_parent_or_giving_the_juvenile_to_one_stops_it_and_giving_them_to_another_adult_does_not()
    {
        ArrestClockState With(JuvenileCustodyEntry juvenile, double? released = null) =>
            Clock(ArrestClockKind.ParentTold, Went(ArrestCustodyAnswers.ReleasedToAdult, juvenile, released), 50)!.State;

        Assert.Equal(ArrestClockState.Met, With(new(ParentToldAtUtc: Arrested.AddHours(2))));
        Assert.Equal(ArrestClockState.MetLate, With(new(ParentToldAtUtc: Arrested.AddHours(3))));
        foreach (var relation in JuvenileAdults.MustBeTold)
            Assert.Equal(ArrestClockState.Met, With(new(ReleasedToRelation: relation), 1));
        Assert.Equal(ArrestClockState.Past, With(new(ReleasedToRelation: JuvenileAdults.OtherAdult), 1));
        Assert.Equal(ArrestClockState.Past, With(new(ReleasedToName: "Pat Doe"), 1));
        // Told before the release: the earlier of the two.
        Assert.Equal(ArrestClockState.Met, With(new(ParentToldAtUtc: Arrested.AddHours(1), ReleasedToRelation: JuvenileAdults.Parent), 5));
    }

    // ---- The referral ----

    [Fact]
    public void The_referral_is_due_until_the_tenth_day_after_the_arrests_own_day_ends()
    {
        // The arrest's day is 14 June in Central time, so the tenth day after it is 24 June, which ends at 05:00 UTC on the 25th.
        var custody = Went(ArrestCustodyAnswers.JuvenileFacility);
        ArrestClock At(DateTime now) => JuvenileCustodyClocks.For(custody, Arrested, Central, Texas, now).Single(c => c.Kind == ArrestClockKind.Referral);
        DateTime Utc(int day, int hour, int minute = 0) => new(2026, 6, day, hour, minute, 0, DateTimeKind.Utc);

        Assert.Equal(ArrestClockState.Running, At(Utc(21, 4, 59)).State);
        Assert.Equal(ArrestClockState.Due, At(Utc(21, 5)).State);
        Assert.Equal(ArrestClockState.Due, At(Utc(25, 4, 59)).State);
        Assert.Equal(ArrestClockState.Past, At(Utc(25, 5)).State);
        var clock = At(Utc(20, 5));
        Assert.Equal((10, null, new DateTime(2026, 6, 24)), (clock.LimitDays, clock.LimitHours, AgencyLocalTime.FromUtc(clock.DueAtUtc!.Value, Central).Local.Date));
        Assert.Equal(ArrestClockState.Met, Handled(Utc(25, 4, 59)));
        Assert.Equal(ArrestClockState.MetLate, Handled(Utc(25, 5)));

        ArrestClockState Handled(DateTime at) => JuvenileCustodyClocks.For(
            custody with { Juvenile = new(CaseHandling: JuvenileCaseHandlings.Referred, CaseHandledAtUtc: at) }, Arrested, Central, Texas, Utc(28, 0))
            .Single(c => c.Kind == ArrestClockKind.Referral).State;
    }

    [Fact]
    public void The_days_are_calendar_days_when_the_clocks_change()
    {
        // 27 October 2026, 10 AM Central (daylight time); daylight saving ends on 1 November, so 6 November ends at 06:00 UTC.
        var arrested = new DateTime(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 11, 7, 5, 59, 59, DateTimeKind.Utc),
            Clock(ArrestClockKind.Referral, Went(ArrestCustodyAnswers.School), 1, arrested: arrested)!.DueAtUtc);
    }

    // ---- Whom they are for ----

    [Fact]
    public void A_citation_in_place_of_custody_has_no_clock_unless_they_were_at_the_office_first()
    {
        Assert.Empty(JuvenileCustodyClocks.For(Went(ArrestCustodyAnswers.CitedAndReleased), Arrested, Central, Texas, Arrested.AddDays(20)));
        Assert.Empty(JuvenileCustodyClocks.For(Went(ArrestCustodyAnswers.CitedAndReleased, new(ParentName: "Pat Doe")), Arrested, Central, Texas, Arrested.AddDays(20)));
        Assert.Equal([ArrestClockKind.Processing, ArrestClockKind.ParentTold, ArrestClockKind.Referral],
            JuvenileCustodyClocks.For(Went(ArrestCustodyAnswers.CitedAndReleased, Office(1), releasedAfter: 2), Arrested, Central, Texas, Arrested.AddDays(20)).Select(c => c.Kind));
    }

    [Fact]
    public void Where_no_law_is_on_file_the_office_shows_only_the_hours_gone_and_no_referral_is_asked()
    {
        var clocks = JuvenileCustodyClocks.For(Went(ArrestCustodyAnswers.ProcessingOffice, Office(1)), Arrested, Central, Elsewhere, Arrested.AddDays(20));
        Assert.Equal([(ArrestClockKind.Processing, ArrestClockState.Running), (ArrestClockKind.ParentTold, ArrestClockState.Past)], clocks.Select(c => (c.Kind, c.State)));
        Assert.Null(clocks[0].DueAtUtc);
    }

    [Theory]
    [InlineData("2010-06-14", null, 17, true)]            // sixteen at the arrest
    [InlineData("2009-06-14", null, 17, false)]           // seventeen on that day, for what they did that day
    [InlineData("2009-06-14", "2026-06-13", 17, true)]    // seventeen, for what they did at sixteen
    [InlineData("2008-06-14", "2024-06-13", 17, false)]   // eighteen on that day, for what they did at sixteen
    [InlineData("2008-06-15", "2024-06-13", 17, true)]    // the day before they turn eighteen
    [InlineData("2008-06-15", null, 18, true)]            // another state's age
    [InlineData("2007-06-15", null, 19, true)]            // eighteen, where the state's own age is later
    [InlineData("2026-06-15", null, 17, true)]            // born after the arrest: bad data about a known person
    public void A_person_is_in_custody_as_a_juvenile_by_the_conducts_date_and_only_until_they_are_grown(string born, string? conduct, int adultAge, bool juvenile)
    {
        var arrested = new DateTime(2026, 6, 14, 23, 30, 0);
        Assert.Equal(juvenile, JuvenileRule.IsInCustodyAsOne([DateTime.Parse(born)], [conduct is null ? null : DateTime.Parse(conduct)], arrested, adultAge));
    }

    [Fact]
    public void The_youngest_date_of_birth_on_file_decides_and_with_none_nobody_is_taken_for_a_juvenile()
    {
        var arrested = new DateTime(2026, 6, 14);
        Assert.True(JuvenileRule.IsInCustodyAsOne([new DateTime(1990, 1, 1), null, new DateTime(2012, 1, 1)], [], arrested, 17));
        Assert.False(JuvenileRule.IsInCustodyAsOne([null], [], arrested, 17));
    }
}
