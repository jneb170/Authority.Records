using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Domain.Tests.Retention;

/// <summary>
/// The periods of Local Schedule PS as the product applies them (roadmap 1.20R, PR 3), against the numbers in
/// <c>Documents/retention/texas/1.20R-pr3-source.md</c>, and what they do to a rule.
/// </summary>
public sealed class TexasRetentionScheduleTests
{
    private static readonly StateRecordsSchedule Texas = StateProfile.Texas.RecordsSchedule;

    private static IReadOnlyDictionary<string, RetentionRule> Rules(string value, RetentionRuleSet? set = null)
    {
        Assert.True((set ?? RetentionRuleSet.Incidents).TryParse(value, out var rules, out var error), error);
        return rules;
    }

    private static string? Problem(string value, RetentionRuleSet? set = null) => Texas.Problem(set ?? RetentionRuleSet.Incidents, Rules(value, set));

    private static RetentionRuleSlot Arrest(RetentionBand band) => new(RetentionSeries.ArrestAlone, band);

    [Theory]
    [InlineData(RetentionSeries.IncidentFamily, "A=50 PS4125-05b(4),B=10 PS4125-05b(3),C=10 PS4125-05b(3),D=2 PS4125-05b(2),E=1 PS4125-05b(1)")]
    [InlineData(RetentionSeries.CitationAlone, "A=50 PS4125-05b(4),B=10 PS4125-05b(3),C=10 PS4125-05b(3),D=2 PS4125-05b(2),E=1 PS4125-05b(1)")]
    [InlineData(RetentionSeries.ArrestAlone, "A=75 PS4125-02(2),B=75 PS4125-02(2),C=75 PS4125-02(2),D=75 PS4125-02(2),E=1 PS4125-02(1)")]
    public void Each_band_has_the_schedules_period_with_its_item_and_edition(string series, string periods)
    {
        foreach (var (band, years, item) in periods.Split(',').Select(p => (p[..1], p[2..p.IndexOf(' ')], p[(p.IndexOf(' ') + 1)..])))
        {
            var floor = Texas.Floor(series, RetentionBands.Find(band));
            Assert.Equal((RetentionFloorKind.Years, years), (floor.Kind, floor.Years.ToString()));
            Assert.Equal($"{item}, Local Schedule PS, Revised Fourth Edition, 25 March 2019", floor.Citation);
            Assert.Equal(item[..item.IndexOf('(')], floor.Item);
            Assert.Null(RetentionRule.ItemProblem(floor.Item));
        }
    }

    /// <summary>On purpose (the owner's rulings of 1 January 2027): a report of no offense may be a missing person's, and no series names an unused index entry.</summary>
    [Fact]
    public void What_is_not_on_file_is_what_Texas_keeps()
    {
        var notOnFile = RetentionRuleSet.All.SelectMany(s => s.Slots).Where(s => Texas.Floor(s).Kind == RetentionFloorKind.NotOnFile).Select(s => $"{s.Series} {s.Band}").ToList();
        Assert.Equal(["IncidentFamily N", "ArrestAlone N", "CitationAlone N", "IndexEntry "], notOnFile);

        foreach (var set in new[] { RetentionRuleSet.Incidents, RetentionRuleSet.Arrests, RetentionRuleSet.Citations })
            Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", Problem("N=100y|1", set), StringComparison.Ordinal);
        Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", Problem("IndexEntry=100y|1", RetentionRuleSet.Others), StringComparison.Ordinal);
        Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", Problem("IndexEntry=100y|1|NotOnStateSchedule", RetentionRuleSet.Others), StringComparison.Ordinal);
    }

    [Fact]
    public void A_graver_band_is_kept_no_less_than_a_lesser_one()
    {
        foreach (var series in RetentionSeries.Reports)
        {
            var years = RetentionBands.OfOffenses.Select(b => Texas.Floor(series, b).Years).ToList();
            Assert.Equal(years.OrderDescending(), years);
        }
    }

    [Fact]
    public void No_other_state_has_a_period_an_offense_table_or_an_item_of_it()
    {
        foreach (var state in UsStates.All.Where(s => s.Code != UsStates.Texas).Select(s => new StateProfile(s.Code)).Append(StateProfile.Unknown))
        {
            var schedule = state.RecordsSchedule;
            Assert.All(RetentionRuleSet.All.SelectMany(s => s.Slots), s => Assert.Equal(RetentionFloor.NotOnFile, schedule.Floor(s)));
            Assert.All(RetentionRuleSet.All.SelectMany(s => s.Slots), s => Assert.True(schedule.Least(s).IsKeep));
            Assert.Empty(schedule.OffenseBands);
            Assert.Null(schedule.KeepsUncleared);
            Assert.Null(schedule.AsksForConclusion);
        }
    }

    [Theory]
    [InlineData("D=1y|1|KeepUncleared", "D can't be less than 2y, the least the state's records schedule has incident reports with their arrests, citations and cases, band D kept (PS4125-05b(2), ")]
    [InlineData("D=2y|1|KeepUncleared", null)]
    [InlineData("D=3y|1|KeepUncleared", null)]
    [InlineData("A=49y|1", "A can't be less than 50y")]
    [InlineData("A=50y|1", null)]
    [InlineData("E=0y|1|KeepUncleared", "E can't be less than 1y")]
    [InlineData("A=50y|1|WithoutConclusion", "A can't say WithoutConclusion: the state's records schedule counts only once the end of each prosecution is known (PS4125-05b, ")]
    [InlineData("A=50y|1|UnclearedToo", "A can't say UnclearedToo: the state's records schedule has a report kept while an offense on it is not cleared (PS4125-05a, ")]
    [InlineData("B=10y|1|UnclearedToo", "B can't say UnclearedToo")]
    [InlineData("C=10y|1", "C must say KeepUncleared")]
    [InlineData("D=2y|1|UnclearedToo", "D must say KeepUncleared")]
    [InlineData("E=1y|1", "E must say KeepUncleared")]
    [InlineData("E=5y|1|KeepUncleared|NotOnStateSchedule", "E can't say NotOnStateSchedule")]
    public void A_rule_the_schedule_does_not_allow_is_refused_with_its_item(string rule, string? why)
    {
        if (why is null)
            Assert.Null(Problem(rule));
        else
            Assert.StartsWith(why, Problem(rule), StringComparison.Ordinal);
    }

    /// <summary>An arrest or a citation on no incident has no offense anybody else could clear; its prosecution is waited for all the same.</summary>
    [Fact]
    public void An_arrest_or_a_citation_alone_waits_for_its_prosecution_only()
    {
        Assert.Null(Problem("A=75y|1,B=75y|1,C=75y|1,D=75y|1,E=1y|1", RetentionRuleSet.Arrests));
        Assert.Null(Problem("E=1y|1", RetentionRuleSet.Citations));
        Assert.Contains("D can't be less than 75y", Problem("D=74y|1", RetentionRuleSet.Arrests), StringComparison.Ordinal);
        foreach (var set in new[] { RetentionRuleSet.Arrests, RetentionRuleSet.Citations })
            Assert.Contains("can't say WithoutConclusion", Problem("E=1y|1|WithoutConclusion", set), StringComparison.Ordinal);
    }

    /// <summary>A rule stored in another state counts as the schedule has it, and what the settings page then shows can be saved.</summary>
    [Fact]
    public void A_rule_stored_elsewhere_is_raised_to_what_the_schedule_asks()
    {
        var stored = Rules("A=60y|1|UnclearedToo,B=8y|2|UnclearedToo,C=5y|3|WithoutConclusion,D=5y|4,E=0y|5,N=0y|6");
        var used = RetentionRuleSet.Incidents.InState(stored, Texas);

        Assert.Equal("A=60y|1,B=10y|2,C=10y|3|KeepUncleared,D=5y|4|KeepUncleared,E=1y|5|KeepUncleared,N=Keep", RetentionRuleSet.Incidents.Write(used));
        Assert.Null(Texas.Problem(RetentionRuleSet.Incidents, used));
        Assert.Null(RetentionRuleSet.Incidents.OrderProblem(used));
        Assert.True(RetentionRuleSet.KeepsEverything(RetentionRuleSet.Others.AtLeast(Rules("IndexEntry=5y|1", RetentionRuleSet.Others), [Texas])));
        // Nothing is raised to a period: an agency that keeps everything keeps everything.
        Assert.True(RetentionRuleSet.KeepsEverything(RetentionRuleSet.Incidents.AtLeast(Rules("A=Keep"), [Texas])));
    }

    /// <summary>
    /// "Not on the state's schedule" is said of the agency's own state, so a rule written where it was true no longer says so in Texas, which lists
    /// these records. A state the agency has left takes the word out of nothing, and one with no schedule on file has nothing to list.
    /// </summary>
    [Fact]
    public void A_rule_stored_elsewhere_no_longer_says_that_the_schedule_does_not_list_what_Texas_lists()
    {
        foreach (var (set, stored, inTexas) in new[]
                 {
                     (RetentionRuleSet.Incidents, "A=60y|1|NotOnStateSchedule,B=60y|1|NotOnStateSchedule,C=60y|1,D=5y|1|NotOnStateSchedule,E=5y|1,N=2y|1|NotOnStateSchedule",
                         "A=60y|1,B=60y|1,C=60y|1|KeepUncleared,D=5y|1|KeepUncleared,E=5y|1|KeepUncleared,N=Keep"),
                     (RetentionRuleSet.Incidents, "D=5y|1|NotOnStateSchedule,E=5y|1|NotOnStateSchedule",
                         "A=Keep,B=Keep,C=Keep,D=5y|1|KeepUncleared,E=5y|1|KeepUncleared,N=Keep"),
                     (RetentionRuleSet.Arrests, "D=5y|1|NotOnStateSchedule,E=5y|1", "A=Keep,B=Keep,C=Keep,D=75y|1,E=5y|1,N=Keep"),
                 })
        {
            var used = set.InState(Rules(stored, set), Texas);
            Assert.Equal(inTexas, set.Write(used));
            Assert.Null(Texas.Problem(set, used));
            Assert.Null(set.OrderProblem(used));

            Assert.Equal(set.Write(Rules(stored, set)), set.Write(set.InState(Rules(stored, set), StateRecordsSchedule.None)));
            Assert.True(set.AtLeast(Rules(stored, set), [StateRecordsSchedule.None, Texas])["D"] is { IsKeep: true } or { NotOnStateSchedule: true });
        }
    }

    [Fact]
    public void The_least_the_schedule_allows_is_a_value_the_settings_take()
    {
        string Least(RetentionRuleSet set)
        {
            var least = set.Slots.ToDictionary(s => s.Name, Texas.Least);
            Assert.Null(Texas.Problem(set, least));
            Assert.Null(set.OrderProblem(least));
            Assert.Equal(set.Write(least), set.Write(Rules(set.Write(least), set)));
            return set.Write(least);
        }

        Assert.Equal("A=50y|PS4125-05b,B=10y|PS4125-05b,C=10y|PS4125-05b|KeepUncleared,D=2y|PS4125-05b|KeepUncleared,E=1y|PS4125-05b|KeepUncleared,N=Keep", Least(RetentionRuleSet.Incidents));
        Assert.Equal("A=75y|PS4125-02,B=75y|PS4125-02,C=75y|PS4125-02,D=75y|PS4125-02,E=1y|PS4125-02,N=Keep", Least(RetentionRuleSet.Arrests));
        Assert.Equal("A=50y|PS4125-05b,B=10y|PS4125-05b,C=10y|PS4125-05b,D=2y|PS4125-05b,E=1y|PS4125-05b,N=Keep", Least(RetentionRuleSet.Citations));
        Assert.Equal("IndexEntry=Keep", Least(RetentionRuleSet.Others));
    }

    // ---- A family of reports ----

    [Fact]
    public void A_report_with_an_arrest_above_Class_C_is_kept_as_long_as_the_arrest()
    {
        var rule = Rules("D=2y|PS4125-05b|KeepUncleared")["D"];
        foreach (var band in new[] { RetentionBand.A, RetentionBand.B, RetentionBand.C, RetentionBand.D })
        {
            var raised = Texas.AtLeastWith(rule, Arrest(band), cite: true);
            Assert.Equal((75, "PS4125-02", true, true), (raised.Years, raised.ScheduleItem, raised.ConclusionRequired, raised.UnclearedKeeps));
            // Another state's schedule is never cited to an agency that has left it.
            Assert.Equal((75, "PS4125-05b"), (Texas.AtLeastWith(rule, Arrest(band), cite: false).Years, Texas.AtLeastWith(rule, Arrest(band), cite: false).ScheduleItem));
        }

        Assert.Equal(rule, Texas.AtLeastWith(rule, Arrest(RetentionBand.E), cite: true));
        // Kept longer by the agency's own rule, it rests on that.
        var longer = Rules("D=80y|Item 7|KeepUncleared")["D"];
        Assert.Equal(longer, Texas.AtLeastWith(longer, Arrest(RetentionBand.D), cite: true));
        Assert.True(Texas.AtLeastWith(RetentionRule.Keep, Arrest(RetentionBand.D), cite: true).IsKeep);
    }

    [Fact]
    public void A_report_of_no_offense_keeps_what_is_linked_to_it() =>
        Assert.True(Texas.AtLeastWith(Rules("E=1y|1|KeepUncleared")["E"], new RetentionRuleSlot(RetentionSeries.IncidentFamily, RetentionBand.N), cite: true).IsKeep);

    [Fact]
    public void Where_no_schedule_is_on_file_an_arrest_raises_nothing()
    {
        var rule = Rules("D=2y|1|WithoutConclusion")["D"];
        foreach (var band in RetentionBands.All)
            Assert.Equal(rule, StateRecordsSchedule.None.AtLeastWith(rule, Arrest(band), cite: true));
    }

    // ---- The offense table; that it follows DPS's own is asked in the integration tests, which can read the workbook ----

    [Fact]
    public void The_offense_table_names_NIBRS_codes_and_is_a_value_the_setting_takes()
    {
        Assert.All(Texas.OffenseBands.Keys, c => Assert.True(NibrsOffenses.IsKnown(c), c));
        var written = RetentionOffenseBands.Write(Texas.OffenseBands);
        Assert.Equal(written, RetentionOffenseBands.Write(RetentionOffenseBands.FromSetting(written)));

        // Every code there is, placed by the agency or the state, still fits a stored value, with the time a change waits before it.
        var all = NibrsOffenses.All.ToDictionary(o => o.Code, o => RetentionOffenseBands.Of(Texas.OffenseBands, o.Code));
        Assert.InRange(RetentionOffenseBands.Write(all).Length, 1, ConfigurationKeys.MaxValueLength - 21);
    }

    [Theory]
    [InlineData("13B", RetentionBand.A)]
    [InlineData("36A", RetentionBand.B)]
    [InlineData("90D", RetentionBand.C)] // driving while intoxicated, a third degree felony at the gravest
    [InlineData("39C", RetentionBand.D)]
    [InlineData("720", RetentionBand.A)] // not settled: the agency may place it
    [InlineData("90G", RetentionBand.A)]
    public void An_offense_is_as_grave_as_the_gravest_its_code_takes(string code, RetentionBand band)
    {
        Assert.Equal(band, RetentionOffenseBands.Of(Texas.OffenseBands, code));
        var agency = new Dictionary<string, RetentionBand> { [code] = RetentionBand.E };
        Assert.Equal(code is "720" or "90G" ? [] : [code], RetentionOffenseBands.Under(agency, Texas.OffenseBands));
    }

    /// <summary>
    /// Texas has a report carry 11A to 11D in the place of 36B (statutory rape), so the table has no row for it. It is as grave as they are, and is no
    /// way to have one of them in a lesser band.
    /// </summary>
    [Fact]
    public void Statutory_rape_is_as_grave_as_the_codes_Texas_reports_in_its_place()
    {
        var gravest = new[] { "11A", "11B", "11C", "11D" }.Min(c => Texas.OffenseBands[c]);
        Assert.DoesNotContain("36B", Texas.OffenseBands.Keys);
        Assert.Equal(gravest, Texas.LeastPlacedBands["36B"]);
        foreach (var band in RetentionBands.OfOffenses)
        {
            var agency = new Dictionary<string, RetentionBand> { ["36B"] = band };
            Assert.Equal(band == gravest ? [] : ["36B"], Texas.PlacedUnder(agency));
            Assert.Equal(gravest, Texas.Graded(agency)["36B"]);
        }
    }
}
