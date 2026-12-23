using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// The clocks that run from an arrest (post-MVP item 5, D13 and D14), each at its edge. The Texas hours are the law's: a magistrate within
/// 48 hours (Code of Criminal Procedure 14.06(a) and 15.17(a)); release without a finding of probable cause by the 24th hour for a
/// misdemeanor and the 48th for a felony (17.033), counted from a hospital's release where the person was taken to one.
/// </summary>
public sealed class ArrestCustodyClocksTests
{
    private static readonly DateTime Arrested = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);
    private static readonly ArrestCustodyLimits Texas = new(48, 24, 48, 24, 6, ReleaseCountsFromMedicalRelease: true);
    private static readonly ArrestCustodyLimits None = new(null, null, null, 24, 6, ReleaseCountsFromMedicalRelease: false);
    private static readonly ArrestCustodyEntry Jailed = new(ArrestCustodyAnswers.Jail);

    private static ArrestClock? Clock(
        ArrestClockKind kind, double hoursGone, ArrestCustodyEntry? custody = null, bool felony = false, bool onWarrant = false, ArrestCustodyLimits? limits = null,
        DateTime? arrested = null) =>
        ArrestCustodyClocks.For(custody ?? Jailed, arrested ?? Arrested, felony, onWarrant, limits ?? Texas, (arrested ?? Arrested).AddHours(hoursGone))
            .SingleOrDefault(c => c.Kind == kind);

    [Theory]
    [InlineData(0, ArrestClockState.Running)]
    [InlineData(23.99, ArrestClockState.Running)]
    [InlineData(24, ArrestClockState.Due)]
    [InlineData(48, ArrestClockState.Due)]      // "not later than 48 hours": the 48th hour itself is in time
    [InlineData(48.01, ArrestClockState.Past)]
    public void The_magistrate_clock_warns_a_day_before_and_is_past_after_the_48th_hour(double hours, ArrestClockState state)
    {
        var clock = Clock(ArrestClockKind.Magistrate, hours, onWarrant: true)!;
        Assert.Equal((state, Arrested, 48, Arrested.AddHours(48), Arrested.AddHours(24)),
            (clock.State, clock.StartedAtUtc, clock.LimitHours, clock.DueAtUtc, clock.WarnAtUtc));
    }

    [Theory]
    [InlineData(false, 17.99, ArrestClockState.Running)]
    [InlineData(false, 18, ArrestClockState.Due)]
    [InlineData(false, 24, ArrestClockState.Due)]
    [InlineData(false, 24.01, ArrestClockState.Past)]
    [InlineData(true, 24.01, ArrestClockState.Running)]
    [InlineData(true, 42, ArrestClockState.Due)]
    [InlineData(true, 48, ArrestClockState.Due)]
    [InlineData(true, 48.01, ArrestClockState.Past)]
    public void The_release_clock_is_24_hours_for_a_misdemeanor_and_48_for_a_felony(bool felony, double hours, ArrestClockState state)
    {
        var clock = Clock(ArrestClockKind.Release, hours, felony: felony)!;
        Assert.Equal((state, felony, felony ? 48 : 24), (clock.State, clock.Felony, clock.LimitHours));
    }

    [Fact]
    public void An_arrest_on_a_warrant_has_no_release_clock() => Assert.Null(Clock(ArrestClockKind.Release, 90, onWarrant: true));

    [Theory]
    [InlineData(ArrestCustodyAnswers.CitedAndReleased)]
    [InlineData(ArrestCustodyAnswers.ReleasedWithoutCharges)]
    [InlineData(ArrestCustodyAnswers.OtherAgency)]
    public void A_person_the_agency_does_not_hold_has_no_clock(string answer) =>
        Assert.Empty(ArrestCustodyClocks.For(new(answer), Arrested, false, false, Texas, Arrested.AddHours(90)));

    [Fact]
    public void While_nobody_has_answered_both_clocks_run() =>
        Assert.Equal([ArrestClockState.Past, ArrestClockState.Past],
            ArrestCustodyClocks.For(null, Arrested, false, false, Texas, Arrested.AddHours(90)).Select(c => c.State));

    [Fact]
    public void The_magistrate_or_the_release_stops_the_clocks_and_says_whether_it_was_in_time()
    {
        var seen = Clock(ArrestClockKind.Magistrate, 90, Jailed with { MagistrateAtUtc = Arrested.AddHours(48) })!;
        Assert.Equal((ArrestClockState.Met, Arrested.AddHours(48)), (seen.State, seen.EndedAtUtc));
        Assert.Equal(ArrestClockState.MetLate, Clock(ArrestClockKind.Magistrate, 90, Jailed with { MagistrateAtUtc = Arrested.AddHours(48).AddMinutes(1) })!.State);
        // Released first: nobody waits for a magistrate any more, and a later appearance does not start it again.
        var released = Jailed with { ReleasedAtUtc = Arrested.AddHours(10), MagistrateAtUtc = Arrested.AddHours(70) };
        Assert.Equal((ArrestClockState.Met, Arrested.AddHours(10)), (Clock(ArrestClockKind.Magistrate, 90, released)!.State, Clock(ArrestClockKind.Magistrate, 90, released)!.EndedAtUtc));
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Release, 90, released)!.State);
        Assert.Equal(ArrestClockState.MetLate, Clock(ArrestClockKind.Release, 90, Jailed with { ReleasedAtUtc = Arrested.AddHours(25) })!.State);
    }

    [Fact]
    public void A_finding_of_probable_cause_stops_the_release_clock_and_not_the_magistrates()
    {
        var found = Jailed with { ProbableCauseAtUtc = Arrested.AddHours(5) };
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Release, 50, found)!.State);
        Assert.Equal(ArrestClockState.Past, Clock(ArrestClockKind.Magistrate, 50, found)!.State);
    }

    // CCP 17.033(a) and (b) ask whether a magistrate has determined probable cause, not whether one has seen the person.
    [Fact]
    public void A_magistrate_who_saw_the_person_stops_the_release_clock_only_with_a_finding()
    {
        var seen = Jailed with { MagistrateAtUtc = Arrested.AddHours(10) };
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Magistrate, 30, seen)!.State);
        Assert.Equal((ArrestClockState.Past, null), (Clock(ArrestClockKind.Release, 30, seen)!.State, Clock(ArrestClockKind.Release, 30, seen)!.EndedAtUtc));
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Release, 30, seen with { ProbableCauseAtUtc = Arrested.AddHours(10) })!.State);
        Assert.Equal(ArrestClockState.MetLate, Clock(ArrestClockKind.Release, 30, seen with { ProbableCauseAtUtc = Arrested.AddHours(26) })!.State);
    }

    [Fact]
    public void In_Texas_a_hospital_stay_holds_the_release_clock_and_not_the_magistrates()
    {
        var inHospital = new ArrestCustodyEntry(ArrestCustodyAnswers.Hospital);
        var waiting = Clock(ArrestClockKind.Release, 60, inHospital)!;
        Assert.Equal((ArrestClockState.Waiting, null, null), (waiting.State, waiting.StartedAtUtc, waiting.DueAtUtc));
        Assert.Equal(ArrestClockState.Past, Clock(ArrestClockKind.Magistrate, 60, inHospital)!.State);

        // Let go by the hospital 40 hours after the arrest, whether still there or in jail by now.
        foreach (var answer in ArrestCustodyAnswers.Holding)
        {
            var clock = Clock(ArrestClockKind.Release, 60, new ArrestCustodyEntry(answer, MedicalReleaseAtUtc: Arrested.AddHours(40)))!;
            Assert.Equal((ArrestClockState.Due, Arrested.AddHours(40), Arrested.AddHours(64)), (clock.State, clock.StartedAtUtc, clock.DueAtUtc));
        }

        // Another state's limit counts from the arrest.
        var elsewhere = Texas with { ReleaseCountsFromMedicalRelease = false };
        Assert.Equal(ArrestClockState.Past, Clock(ArrestClockKind.Release, 60, inHospital, limits: elsewhere)!.State);
    }

    // 17.033(d) moves the start only for a person taken to a hospital before a magistrate saw them.
    [Theory]
    [InlineData(ArrestCustodyAnswers.Hospital, null)]
    [InlineData(ArrestCustodyAnswers.Hospital, 30.0)]
    [InlineData(ArrestCustodyAnswers.Jail, 30.0)]
    public void A_hospital_stay_after_a_magistrate_saw_the_person_does_not_hold_the_release_clock(string answer, double? letGo)
    {
        var custody = new ArrestCustodyEntry(answer, MagistrateAtUtc: Arrested.AddHours(5),
            MedicalReleaseAtUtc: letGo is { } hours ? Arrested.AddHours(hours) : null);
        var clock = Clock(ArrestClockKind.Release, 31, custody)!;
        Assert.Equal((ArrestClockState.Past, Arrested, Arrested.AddHours(24)), (clock.State, clock.StartedAtUtc, clock.DueAtUtc));

        // Let go by the hospital first, or at the same time: it counts from there.
        foreach (var seen in new[] { 30, 40 })
            Assert.Equal(Arrested.AddHours(30), Clock(ArrestClockKind.Release, 50,
                new ArrestCustodyEntry(answer, MedicalReleaseAtUtc: Arrested.AddHours(30), MagistrateAtUtc: Arrested.AddHours(seen)))!.StartedAtUtc);
    }

    [Fact]
    public void Probable_cause_found_before_the_arrest_leaves_no_release_limit_running() =>
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Release, 90, Jailed with { ProbableCauseAtUtc = Arrested.AddDays(-20) })!.State);

    [Fact]
    public void Without_a_limit_only_the_hours_gone_are_told()
    {
        var clock = Assert.Single(ArrestCustodyClocks.For(Jailed, Arrested, true, false, None, Arrested.AddHours(500)));
        Assert.Equal((ArrestClockKind.Magistrate, ArrestClockState.Running, null, null, null),
            (clock.Kind, clock.State, clock.LimitHours, clock.DueAtUtc, clock.WarnAtUtc));
        Assert.Equal(ArrestClockState.Met, Clock(ArrestClockKind.Magistrate, 500, Jailed with { MagistrateAtUtc = Arrested.AddHours(400) }, limits: None)!.State);
    }

    [Fact]
    public void A_warning_longer_than_the_limit_warns_from_the_start() =>
        Assert.Equal((ArrestClockState.Due, Arrested), (Clock(ArrestClockKind.Release, 0, limits: Texas with { ReleaseWarningHours = 96 })!.State,
            Clock(ArrestClockKind.Release, 0, limits: Texas with { ReleaseWarningHours = 96 })!.WarnAtUtc));

    // The clocks went forward on 8 March 2026 at 2:00 AM and back on 1 November 2026 at 2:00 AM, US Central.
    [Theory]
    [InlineData("2026-03-07T22:00", "2026-03-09T23:00")]
    [InlineData("2026-10-31T22:00", "2026-11-02T21:00")]
    public void Forty_eight_hours_are_elapsed_hours_when_the_clocks_change(string arrestedLocal, string dueLocal)
    {
        var central = AgencyTimeZone.FromConfigValue("America/Chicago");
        var arrested = AgencyLocalTime.FromLocal(DateTime.Parse(arrestedLocal, System.Globalization.CultureInfo.InvariantCulture), central).Utc;

        var clock = Clock(ArrestClockKind.Magistrate, 48, arrested: arrested)!;

        Assert.Equal(DateTime.Parse(dueLocal, System.Globalization.CultureInfo.InvariantCulture), AgencyLocalTime.FromUtc(clock.DueAtUtc!.Value, central).Local);
        Assert.Equal(ArrestClockState.Due, clock.State);
        Assert.Equal(ArrestClockState.Past, Clock(ArrestClockKind.Magistrate, 48.01, arrested: arrested)!.State);
    }

    /// <summary>The list's two filters ask by instants what the clock says of one arrest.</summary>
    [Theory]
    [InlineData(47.99)]
    [InlineData(48)]
    [InlineData(48.01)]
    [InlineData(23.99)]
    [InlineData(24)]
    [InlineData(24.01)]
    public void The_filters_cutoffs_and_the_clock_agree(double hours)
    {
        var now = Arrested.AddHours(hours);
        var state = Clock(ArrestClockKind.Magistrate, hours)!.State;
        Assert.Equal(state == ArrestClockState.Past, Arrested < ArrestCustodyLimits.PastBefore(now, 48));
        Assert.Equal(state is ArrestClockState.Past or ArrestClockState.Due, Arrested <= ArrestCustodyLimits.DueFrom(now, 48, 24));
    }

    // ---- The states, and the setting of warrant types ----

    [Fact]
    public void Only_Texas_has_limits_and_a_law_to_cite()
    {
        var texas = StateProfile.FromConfigValue("TX");
        Assert.Equal((48, 24, 48, true), (texas.ArrestMagistrateHours, texas.ArrestMisdemeanorReleaseHours, texas.ArrestFelonyReleaseHours, texas.ReleaseCountsFromMedicalRelease));
        foreach (var state in UsStates.All.Where(s => s.Code != "TX").Select(s => StateProfile.FromConfigValue(s.Code)).Append(StateProfile.Unknown))
            Assert.Equal((null, null, null, null, null, null, false),
                (state.ArrestMagistrateHours, state.ArrestMagistrateAuthority, state.ArrestMisdemeanorReleaseHours, state.ArrestMisdemeanorReleaseAuthority,
                    state.ArrestFelonyReleaseHours, state.ArrestFelonyReleaseAuthority, state.ReleaseCountsFromMedicalRelease));
    }

    [Theory]
    [InlineData(null, "Warrant; WarrantOtherAgency")]
    [InlineData(" Warrant ;Capias; Warrant", "Warrant; Capias")]
    // None: the agency's release limits are then for every arrest.
    [InlineData("  ", "")]
    public void Which_types_are_made_on_a_warrant_is_the_agencys_to_say(string? setting, string stored)
    {
        Assert.Equal(stored, string.Join("; ", ArrestWarrantTypes.FromSetting(setting)));
        Assert.Equal(stored, ArrestWarrantTypes.Canonical(setting ?? ArrestWarrantTypes.Default));
    }

    [Fact]
    public void A_list_of_warrant_types_too_long_to_be_one_is_refused()
    {
        Assert.NotNull(ArrestWarrantTypes.Problem(new string('x', ArrestWarrantTypes.MaxValueLength + 1)));
        Assert.NotNull(ArrestWarrantTypes.Problem(string.Join(";", Enumerable.Range(0, ArrestWarrantTypes.MaxTypes + 1))));
        Assert.Null(ArrestWarrantTypes.Problem(ArrestWarrantTypes.Default));
    }

    [Theory]
    [InlineData("OnView")]
    [InlineData("Warrant; onview")]
    public void An_arrest_on_view_cannot_be_called_one_on_a_warrant(string setting)
    {
        Assert.NotNull(ArrestWarrantTypes.Problem(setting));
        Assert.Equal(ArrestWarrantTypes.DefaultTypes, ArrestWarrantTypes.FromSetting(setting));
    }
}
