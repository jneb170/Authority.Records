using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Domain.Tests.Retention;

/// <summary>The written rules of a records schedule, what loosens one, and what a state's schedule allows (roadmap 1.20R, D4 to D8).</summary>
public sealed class RetentionRuleTests
{
    private static readonly RetentionRuleSet Incidents = RetentionRuleSet.Incidents;

    private static IReadOnlyDictionary<string, RetentionRule> Rules(string value, RetentionRuleSet? set = null)
    {
        Assert.True((set ?? Incidents).TryParse(value, out var rules, out var error), error);
        return rules;
    }

    private static string AllBands(string rule) => string.Join(",", RetentionBands.All.Select(b => $"{b}={rule}"));

    // ---- The written form ----

    [Fact]
    public void Everything_is_kept_until_the_agency_says_otherwise()
    {
        Assert.Equal("A=Keep,B=Keep,C=Keep,D=Keep,E=Keep,N=Keep", Incidents.DefaultValue);
        Assert.Equal("IndexEntry=Keep", RetentionRuleSet.Others.DefaultValue);
        foreach (var unread in new[] { null, "", "D=soon", "D=10y" })
            Assert.All(RetentionRuleSet.All, set => Assert.True(RetentionRuleSet.KeepsEverything(set.FromSetting(unread))));
    }

    [Theory]
    [InlineData("d=10Y| PS4125-05b ", "D=10y|PS4125-05b")]
    [InlineData("N=0y|1,E=5y|2|unclearedtoo", "E=5y|2,N=0y|1")] // the default of the band is not written
    [InlineData("B=25y|1|UnclearedToo,C=20y|1|KeepUncleared", "B=25y|1|UnclearedToo,C=20y|1|KeepUncleared")]
    [InlineData("D=10y|1|withoutconclusion|notonstateschedule", "D=10y|1|NotOnStateSchedule|WithoutConclusion")]
    [InlineData("A=100y|1", "A=100y|1")]
    public void A_schedule_is_stored_with_every_rule_in_order(string typed, string stored)
    {
        var written = stored.Split(',').ToDictionary(p => p[..p.IndexOf('=')], p => p);
        var expected = string.Join(",", RetentionBands.All.Select(b => written.GetValueOrDefault(b.ToString(), $"{b}=Keep")));

        Assert.Equal(expected, Incidents.Write(Rules(typed)));
        Assert.Equal(expected, Incidents.Write(Rules(expected)));
    }

    [Theory]
    [InlineData("", "Name=Rule")]
    [InlineData("F=Keep", "one of A, B, C, D, E, N")]
    [InlineData("0=Keep", "one of A, B, C, D, E, N")] // a band by its number
    [InlineData("D", "one of A, B, C, D, E, N")]
    [InlineData("D=Forever", "write Keep")]
    [InlineData("D=y|1", "write Keep")]
    [InlineData("D=-1y|1", "write Keep")]
    [InlineData("D=1.5y|1", "write Keep")]
    [InlineData("D=101y|1", "0y to 100y")]
    [InlineData("D=10y", "schedule it rests on")]
    [InlineData("D=10y| ", "schedule it rests on")]
    [InlineData("D=10y|WithoutConclusion", "comes before")]
    [InlineData("D=10y|1234567890123456789012345678901234567890x", "at most 40")]
    [InlineData("D=10y|1=2", "equals sign")]
    [InlineData("D=10y|1|Sooner", "is not one of")]
    [InlineData("D=10y|1|WithoutConclusion|WithoutConclusion", "written twice")]
    [InlineData("D=10y|1|KeepUncleared|UnclearedToo", "not both")]
    [InlineData("D=10y|1,d=Keep", "two rules")]
    public void What_is_no_schedule_is_refused_with_why(string typed, string why)
    {
        Assert.False(Incidents.TryParse(typed, out var rules, out var error));
        Assert.Contains(why, error, StringComparison.Ordinal);
        Assert.True(RetentionRuleSet.KeepsEverything(rules));
    }

    [Fact]
    public void What_is_no_report_has_no_prosecution_and_no_offense_to_wait_for()
    {
        Assert.Equal("IndexEntry=3y|1|NotOnStateSchedule", RetentionRuleSet.Others.Write(Rules("indexentry=3y|1|NotOnStateSchedule", RetentionRuleSet.Others)));
        Assert.False(RetentionRuleSet.Others.TryParse("IndexEntry=3y|1|WithoutConclusion", out _, out var error));
        Assert.Contains("for reports only", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_series_is_in_one_setting()
    {
        Assert.Equal(RetentionSeries.All.Order(), RetentionRuleSet.All.SelectMany(s => s.Slots.Select(r => r.Series).Distinct()).Order());
        Assert.All(RetentionSeries.Reports, s => Assert.Equal(RetentionBands.All, RetentionRuleSet.Of(s).Slots.Select(r => r.Band!.Value)));
    }

    // ---- Stricter and looser ----

    [Theory]
    [InlineData("Keep", "100y|1", true)]
    [InlineData("100y|1", "Keep", false)]
    [InlineData("10y|1", "10y|2", true)] // the item is a reference
    [InlineData("9y|1", "10y|1", false)]
    [InlineData("10y|1", "10y|1|WithoutConclusion", true)]
    [InlineData("50y|1|WithoutConclusion", "10y|1", false)]
    [InlineData("50y|1", "10y|1|KeepUncleared", false)]
    [InlineData("10y|1|NotOnStateSchedule", "10y|1", true)] // it asks for a notice
    [InlineData("10y|1", "10y|1|NotOnStateSchedule", false)]
    public void Which_rule_is_at_least_as_strict(string rule, string than, bool expected) =>
        Assert.Equal(expected, Rules($"D={rule}")["D"].IsAtLeastAsStrictAs(Rules($"D={than}")["D"]));

    [Theory]
    [InlineData("D=Keep", "D=10y|1", "D=Keep")]
    [InlineData("D=10y|1", "D=Keep", "D=Keep")]
    [InlineData("D=10y|1", "D=20y|2", "D=20y|2")]
    [InlineData("D=20y|1", "D=10y|2", "D=20y|1")]
    [InlineData("D=10y|1", "D=10y|2", "D=10y|2")] // another item loosens nothing
    [InlineData("D=10y|1|KeepUncleared", "D=20y|2", "D=20y|2|KeepUncleared")] // longer, but one thing less is waited for
    [InlineData("D=20y|1|WithoutConclusion", "D=10y|2", "D=20y|1")]
    [InlineData("D=10y|1", "D=20y|2|WithoutConclusion,E=5y|3", "D=20y|2")] // E was kept
    public void While_a_change_waits_each_rule_is_as_strict_as_both(string from, string to, string meanwhile)
    {
        var kept = Incidents.WhileLooseningWaits(Rules(from), Rules(to));

        Assert.Equal(Incidents.Write(Rules(meanwhile)), Incidents.Write(kept));
        Assert.All(Incidents.Slots, s => Assert.True(kept[s.Name].IsAtLeastAsStrictAs(Rules(from)[s.Name]) && kept[s.Name].IsAtLeastAsStrictAs(Rules(to)[s.Name])));
    }

    [Theory]
    [InlineData("C=10y|1,D=10y|1,E=5y|1", null)]
    [InlineData("D=10y|1", "D is graver than E")] // E is kept
    [InlineData("C=5y|1,D=10y|1,E=5y|1", "C is graver than D")]
    [InlineData("C=10y|1|WithoutConclusion,D=10y|1,E=5y|1", "C is graver than D")]
    [InlineData("C=10y|1,D=10y|1|KeepUncleared,E=5y|1", "C is graver than D")]
    [InlineData("C=10y|1,D=10y|1|NotOnStateSchedule,E=5y|1", null)] // a notice, not a length
    [InlineData("N=1y|1", null)] // no offense is on no scale
    public void A_graver_band_is_never_kept_less_than_a_lesser_one(string typed, string? why)
    {
        var problem = Incidents.OrderProblem(Rules(typed));
        if (why is null)
            Assert.Null(problem);
        else
            Assert.Contains(why, problem, StringComparison.Ordinal);
    }

    // ---- The state's schedule ----

    private static StateRecordsSchedule Schedule(params (RetentionBand Band, RetentionFloor Floor)[] floors) => new(isIssued: true,
        new Dictionary<string, IReadOnlyDictionary<string, RetentionFloor>>
        {
            [RetentionSeries.IncidentFamily] = floors.ToDictionary(f => f.Band.ToString(), f => f.Floor),
        });

    [Fact]
    public void A_state_that_issues_a_schedule_allows_only_Keep_where_its_period_is_not_on_file()
    {
        Assert.True(StateProfile.Texas.RecordsSchedule.IsIssued);
        var unread = new StateRecordsSchedule(isIssued: true);
        foreach (var set in RetentionRuleSet.All)
        {
            var let = set.Slots.ToDictionary(s => s.Name, s => s.Band is { } b ? RetentionRule.ForReports(100, "1", b) : RetentionRule.ForOthers(100, "1"));
            Assert.All(set.Slots, s => Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", unread.Problem(let[s.Name], s), StringComparison.Ordinal));
            Assert.Null(unread.Problem(set, set.FromSetting(null)));
            Assert.True(RetentionRuleSet.KeepsEverything(set.AtLeast(let, [unread])));
        }
    }

    [Fact]
    public void Elsewhere_the_agencys_own_schedule_is_the_authority()
    {
        foreach (var state in UsStates.All.Where(s => s.Code != UsStates.Texas).Select(s => new StateProfile(s.Code)).Append(StateProfile.Unknown))
        {
            Assert.False(state.RecordsSchedule.IsIssued);
            var rules = Rules(AllBands("0y|1"));
            Assert.Null(state.RecordsSchedule.Problem(Incidents, rules));
            Assert.Equal(Incidents.Write(rules), Incidents.Write(Incidents.AtLeast(rules, [state.RecordsSchedule])));
        }
    }

    [Fact]
    public void A_rule_shorter_than_the_states_is_refused_with_its_item_and_counts_the_states_years()
    {
        var schedule = Schedule((RetentionBand.D, RetentionFloor.AtLeast(10, "item X, edition Y")), (RetentionBand.E, RetentionFloor.AgencyDecides("item Z")),
            (RetentionBand.C, RetentionFloor.Permanent("item P")));
        var slots = Incidents.Slots.ToDictionary(s => s.Name);

        Assert.Null(schedule.Problem(Rules("D=10y|1")["D"], slots["D"]));
        Assert.Contains("10y, the least", schedule.Problem(Rules("D=9y|1")["D"], slots["D"]), StringComparison.Ordinal);
        Assert.Contains("(item X, edition Y)", schedule.Problem(Rules("D=9y|1")["D"], slots["D"]), StringComparison.Ordinal);
        Assert.DoesNotContain("item X", schedule.Problem(Rules("D=9y|1")["D"], slots["D"], cite: false), StringComparison.Ordinal);
        Assert.Null(schedule.Problem(Rules("E=0y|1")["E"], slots["E"]));
        Assert.Contains("kept permanently (item P)", schedule.Problem(Rules("C=100y|1")["C"], slots["C"]), StringComparison.Ordinal);
        Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", schedule.Problem(Rules("N=100y|1")["N"], slots["N"]), StringComparison.Ordinal);
        Assert.Contains("lists", schedule.Problem(Rules("E=5y|1|NotOnStateSchedule")["E"], slots["E"]), StringComparison.Ordinal);

        // As used, whatever is stored: the item and what is waited for stay the agency's.
        var used = Incidents.AtLeast(Rules("C=1y|1,D=9y|2|WithoutConclusion,E=0y|3|WithoutConclusion"), [schedule]);
        Assert.Equal("A=Keep,B=Keep,C=Keep,D=10y|2|WithoutConclusion,E=0y|3|WithoutConclusion,N=Keep", Incidents.Write(used));
    }

    [Fact]
    public void A_floor_on_a_lesser_band_raises_the_graver_ones_with_it()
    {
        var schedule = Schedule(RetentionBands.All.Select(b => (b, b == RetentionBand.E ? RetentionFloor.AtLeast(30, "1") : RetentionFloor.AgencyDecides("2"))).ToArray());

        var used = Incidents.AtLeast(Rules("A=40y|1,B=20y|2,C=10y|3,D=10y|4,E=5y|5,N=1y|6"), [schedule]);

        Assert.Equal(["40", "30", "30", "30", "30", "1"], Incidents.Slots.Select(s => used[s.Name].Years.ToString()));
        Assert.Null(Incidents.OrderProblem(used));
    }

    [Fact]
    public void Two_schedules_bind_together_while_a_state_was_left_lately()
    {
        var left = Schedule(RetentionBands.All.Select(b => (b, RetentionFloor.AtLeast(10, "1"))).ToArray());
        var used = Incidents.AtLeast(Rules(AllBands("5y|1")), [StateRecordsSchedule.None, left]);
        Assert.All(used.Values, r => Assert.Equal(10, r.Years));
    }

    // ---- Bands ----

    [Theory]
    [InlineData(OffenseLevel.CapitalFelony, RetentionBand.A)]
    [InlineData(OffenseLevel.FirstDegreeFelony, RetentionBand.A)]
    [InlineData(OffenseLevel.FelonyUnspecified, RetentionBand.A)]
    [InlineData(OffenseLevel.SecondDegreeFelony, RetentionBand.B)]
    [InlineData(OffenseLevel.ThirdDegreeFelony, RetentionBand.C)]
    [InlineData(OffenseLevel.StateJailFelony, RetentionBand.C)]
    [InlineData(OffenseLevel.ClassAMisdemeanor, RetentionBand.D)]
    [InlineData(OffenseLevel.ClassBMisdemeanor, RetentionBand.D)]
    [InlineData(OffenseLevel.MisdemeanorUnspecified, RetentionBand.D)]
    [InlineData(OffenseLevel.ClassCMisdemeanor, RetentionBand.E)]
    [InlineData(null, RetentionBand.A)]
    public void A_charges_level_gives_its_band_in_Texas(OffenseLevel? level, RetentionBand band) =>
        Assert.Equal(band, StateProfile.Texas.RetentionBand(level));

    [Fact]
    public void Elsewhere_only_the_levels_that_state_has_are_told_apart()
    {
        var oklahoma = new StateProfile("OK");
        foreach (var level in Enum.GetValues<OffenseLevel>())
            Assert.Equal(level == OffenseLevel.MisdemeanorUnspecified ? RetentionBand.D : RetentionBand.A, oklahoma.RetentionBand(level));
        Assert.Equal(RetentionBand.A, oklahoma.RetentionBand(null));
        // A level added later is the gravest until somebody maps it.
        Assert.Equal(RetentionBand.A, StateProfile.Texas.RetentionBand((OffenseLevel)99));
    }

    [Theory]
    [InlineData("none", "None")]
    [InlineData("e=23c,D=13C  13b", "D=13B 13C,E=23C")]
    [InlineData("C=90d,D=90J", "C=90D,D=90J")] // Group B codes as well
    public void The_offense_bands_are_stored_in_order(string typed, string stored)
    {
        Assert.True(RetentionOffenseBands.TryParse(typed, out var bands, out _));
        Assert.Equal(stored, RetentionOffenseBands.Write(bands));
    }

    [Theory]
    [InlineData("", "Band=codes")]
    [InlineData("N=13B", "does not name a band")]
    [InlineData("13B=D", "does not name a band")]
    [InlineData("D=", "no offense code")]
    [InlineData("D=13B,E=13B", "in two bands")]
    [InlineData("E=90E", "'90E' is not a NIBRS offense code")] // retired
    public void What_is_no_table_of_bands_puts_every_offense_in_the_gravest(string typed, string why)
    {
        Assert.False(RetentionOffenseBands.TryParse(typed, out _, out var error));
        Assert.Contains(why, error, StringComparison.Ordinal);
        Assert.Equal(RetentionBand.A, RetentionOffenseBands.Of(RetentionOffenseBands.FromSetting(typed), "13B"));
    }

    [Theory]
    [InlineData("None", "D=13B", "None")] // it was in the gravest
    [InlineData("D=13B", "None", "None")]
    [InlineData("D=13B", "C=13B,E=23F", "C=13B")]
    [InlineData("C=13B,E=23F", "D=13B,E=23F", "C=13B,E=23F")]
    [InlineData("None", "A=09A", "A=09A")]
    public void An_offense_moved_to_a_lesser_band_stays_in_the_graver_one_while_it_waits(string from, string to, string meanwhile) =>
        Assert.Equal(meanwhile, RetentionOffenseBands.Write(
            RetentionOffenseBands.WhileLooseningWaits(RetentionOffenseBands.FromSetting(from), RetentionOffenseBands.FromSetting(to))));

    [Fact]
    public void An_agency_may_fill_or_raise_the_states_table_and_never_lower_it()
    {
        var state = RetentionOffenseBands.FromSetting("C=13A,D=13B 13C");
        var agency = RetentionOffenseBands.FromSetting("B=13A,E=13B 23F");

        Assert.Equal(["13B"], RetentionOffenseBands.Under(agency, state));
        Assert.Equal("B=13A,D=13B 13C,E=23F", RetentionOffenseBands.Write(RetentionOffenseBands.AtLeast(agency, state)));
    }
}
