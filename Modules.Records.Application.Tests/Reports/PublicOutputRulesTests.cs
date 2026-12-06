using System.Reflection;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// Every record restriction is classified for outputs that leave the agency (roadmap 1.21, D37), so a value added later fails
/// closed until it is: dropped from the blotter, and refusing public statistics. This is the spec's
/// <c>PublicOutputRestrictionCoverageTests</c>; 3.3's nondisclosure and held marks need a row here when they are added.
/// </summary>
public sealed class PublicOutputRestrictionCoverageTests
{
    public static TheoryData<RecordRestrictions> Values()
    {
        var data = new TheoryData<RecordRestrictions>();
        foreach (var value in Enum.GetValues<RecordRestrictions>().Where(v => v != RecordRestrictions.None))
            data.Add(value);
        return data;
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void Every_restriction_is_classified_for_public_outputs(RecordRestrictions value) =>
        Assert.True(PublicOutputRestrictions.Classified.ContainsKey(value),
            $"RecordRestrictions.{value} is not classified for public outputs. Add its row to PublicOutputRestrictions.Classified, " +
            "saying whether the media blotter leaves it out or drops it, and whether public statistics count it (D37).");

    [Fact]
    public void Sealed_and_internal_records_never_reach_the_blotter_and_juvenile_and_sensitive_ones_are_left_out_and_counted()
    {
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Sealed));
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Internal));
        Assert.Equal(BlotterRestrictionRule.LeaveOut, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Juvenile));
        Assert.Equal(BlotterRestrictionRule.LeaveOut, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Sensitive));
        // A record carrying both is dropped: dropping says nothing, leaving out is counted.
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)(RecordRestrictions.Juvenile | RecordRestrictions.Sealed)));
        Assert.Null(PublicOutputRestrictions.ForBlotter(0));
    }

    [Fact]
    public void A_restriction_no_row_classifies_fails_closed()
    {
        const int later = 16; // a flag 3.3 might add
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter(later));
        Assert.NotEqual(0, later & PublicOutputRestrictions.Unknown);
        Assert.Equal(0, (int)(RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.Sensitive | RecordRestrictions.Internal)
                        & PublicOutputRestrictions.Unknown);
    }

    [Fact]
    public void Public_statistics_count_every_classified_restriction_unless_the_agency_leaves_sealed_and_internal_out()
    {
        Assert.Equal(0, PublicOutputRestrictions.NotCountedInStatistics(countRestricted: true));
        var leftOut = PublicOutputRestrictions.NotCountedInStatistics(countRestricted: false);
        Assert.Equal((int)(RecordRestrictions.Sealed | RecordRestrictions.Internal), leftOut);
    }
}

/// <summary>The small-number rules (D43), the blotter's allow-list (D38), and the fingerprint of what prints (D40).</summary>
public sealed class PublicOutputRulesTests
{
    private const PublicSuppression None = PublicSuppression.None;
    private const PublicSuppression Small = PublicSuppression.Small;
    private const PublicSuppression Complement = PublicSuppression.Complementary;

    [Fact]
    public void A_count_from_one_to_under_the_minimum_is_suppressed_and_zeros_are_shown()
    {
        Assert.Equal([None, Small, Complement, None], PublicSuppressionRules.Apply([0, 3, 7, 120], 5));
        Assert.Equal([None, None, None], PublicSuppressionRules.Apply([5, 0, 12], 5));
        // A higher minimum is the agency's choice.
        Assert.Equal([Small, Small, None], PublicSuppressionRules.Apply([9, 6, 30], 10));
    }

    [Fact]
    public void A_line_with_one_suppressed_figure_withholds_the_next_smallest_above_zero()
    {
        // Female 3, Male 120, Unknown 0, not recorded 40: Female is suppressed, so the next-smallest figure above zero (40) is
        // withheld; withholding the zero would give Female back as the total less Male.
        Assert.Equal([Small, None, None, Complement], PublicSuppressionRules.Apply([3, 120, 0, 40], 5));
        // Two small figures need no complement while their sum leaves more than one possibility (2 and 4, 3 and 3, 4 and 2)...
        Assert.Equal([Small, Small, None], PublicSuppressionRules.Apply([2, 4, 80], 5));
        // ...but [1, 1] with the total gives both back (only 1 and 1 make 2), so another figure is withheld.
        Assert.Equal([Small, Small, Complement], PublicSuppressionRules.Apply([1, 1, 100], 5));
    }

    [Fact]
    public void A_complement_that_leaves_one_possibility_is_not_enough() =>
        // Withholding the 5 leaves 1 and 5 as the only way to make 6 (a withheld figure is 0 or at least 5): the 100 is
        // withheld instead.
        Assert.Equal([Small, None, Complement], PublicSuppressionRules.Apply([1, 5, 100], 5));

    [Fact]
    public void A_line_under_the_minimum_in_all_shows_nothing()
    {
        var (cells, withholdTotal) = PublicSuppressionRules.Line([2, 1, 0], 5, null, null, totalKnownBefore: false);
        Assert.Equal([Small, Small, Complement], cells);
        Assert.True(withholdTotal);
    }

    [Fact]
    public void A_figure_an_earlier_issue_printed_unchanged_protects_nothing_so_the_total_or_every_figure_is_withheld()
    {
        // The first issue printed M 6, F 5, U 0; now U is 1. Both 6 and 5 are known, so withholding either gives nothing:
        // the total is withheld.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([6, 5, 1], 5, null, knownBefore: new HashSet<int> { 0, 1 }, totalKnownBefore: false);
        Assert.Equal([None, None, Small], cells);
        Assert.True(withholdTotal);
        // Had M changed, it would be withheld instead.
        (cells, withholdTotal) = PublicSuppressionRules.Line([7, 5, 1], 5, null, knownBefore: new HashSet<int> { 1 }, totalKnownBefore: false);
        Assert.Equal([Complement, None, Small], cells);
        Assert.False(withholdTotal);
        // With the total known too (unchanged from the earlier issue), every figure is withheld.
        (cells, withholdTotal) = PublicSuppressionRules.Line([5, 5, 1], 5, null, knownBefore: new HashSet<int> { 1 }, totalKnownBefore: true);
        Assert.Equal([Complement, Complement, Small], cells);
        Assert.True(withholdTotal);
    }

    /// <summary>
    /// The known limit the owner accepted on 4 December (spec 1.21, "Owner's rulings (4 December 2026)", ruling 3): a
    /// correction that can be worked out because every other figure is unchanged. Withholding every figure and the total is
    /// the most the rules do, and it is not enough against a reader who assumes the rest unchanged.
    /// </summary>
    [Fact]
    public void A_correction_worked_out_because_every_other_figure_is_unchanged_is_the_accepted_limit()
    {
        // Issued: M 6, F 5, U 0, total 11. Corrected: one male victim's sex was in fact not known, so M 5, F 5, U 1, total 11.
        // F and the total are what the first issue printed, so they protect nothing.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([5, 5, 1], 5, null, knownBefore: new HashSet<int> { 1 }, totalKnownBefore: true);

        // The most the rules do: every figure and the total withheld.
        Assert.Equal([Complement, Complement, Small], cells);
        Assert.True(withholdTotal);
        // The limit: assuming F (5) and the total (11) unchanged, M and U make 6, U is "fewer than 5" and a withheld M is 0 or at
        // least 5, so U can only be 1. The spec records this as accepted rather than withholding issues of the table altogether.
        // The reader's inference, from what the code printed: U is marked Small (so 1 to 4) and every figure is withheld, so the
        // reader assumes F and the total are as first issued and M is whatever makes them add up, and a withheld M is 0 or 5+.
        Assert.Equal(Small, cells[2]);
        var possible = Enumerable.Range(1, 4).Where(u => (11 - 5 - u) is 0 or >= 5).ToList();
        Assert.Equal([1], possible);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): a total another table prints (the year's arrests table) is known, so the
    /// line protects its figures without withholding it; and where even every figure withheld leaves a "fewer than" figure
    /// with one possible value against it, no figure is marked "fewer than".
    /// </summary>
    [Fact]
    public void A_total_another_table_prints_protects_nothing_and_a_figure_it_would_give_back_is_not_marked_fewer_than()
    {
        // Six apprehensions, one a juvenile's: with the total known, a withheld five and "fewer than 5" can only be 5 and 1.
        var (cells, _) = PublicSuppressionRules.Line([1, 5], 5, null, null, totalKnownBefore: false, totalPrintedElsewhere: true);
        Assert.Equal([Complement, Complement], cells);
        // Without the other table, withholding the total protects the one, as before.
        (cells, var withholdTotal) = PublicSuppressionRules.Line([1, 5], 5, null, null, totalKnownBefore: false);
        Assert.Equal([Small, Complement], cells);
        Assert.True(withholdTotal);
        // Where a complement is enough against the known total, "fewer than" stays.
        (cells, _) = PublicSuppressionRules.Line([1, 9], 5, null, null, totalKnownBefore: false, totalPrintedElsewhere: true);
        Assert.Equal([Small, Complement], cells);
        // A line under the minimum with its total known: three juveniles and no adult would be three.
        (cells, _) = PublicSuppressionRules.Line([3, 0], 5, null, null, totalKnownBefore: false, totalPrintedElsewhere: true);
        Assert.Equal([Complement, Complement], cells);
    }

    [Fact]
    public void A_total_withheld_with_another_table_withholds_a_figure_so_the_figures_do_not_add_up_to_it()
    {
        // Nothing withheld: the smallest figure above zero is.
        Assert.Equal([Complement, None, None], PublicSuppressionRules.HideTotal([6, 0, 9], [None, None, None], null));
        // A figure already withheld, and not known from an earlier issue, hides the total already.
        Assert.Equal([Small, Complement, None], PublicSuppressionRules.HideTotal([3, 120, 0], [Small, Complement, None], null));
        // A withheld figure an earlier issue printed unchanged hides nothing: another is withheld.
        Assert.Equal([Complement, Complement, None], PublicSuppressionRules.HideTotal([6, 7, 0], [Complement, None, None], new HashSet<int> { 0 }));
        // Only zeros: one is withheld (a withheld figure is 0 or at least the minimum to a reader).
        Assert.Equal([Complement, None], PublicSuppressionRules.HideTotal([0, 0], [None, None], null));
        // Every figure known: their sum is, and nothing here can hide it.
        Assert.Equal([None, None], PublicSuppressionRules.HideTotal([6, 5], [None, None], new HashSet<int> { 0, 1 }));
    }

    [Fact]
    public void The_tables_of_a_year_that_share_a_total_are_the_victim_tables_and_the_arrest_tables()
    {
        Assert.All(PublicTables.VictimTables, t => Assert.Equal(PublicTables.VictimTables, PublicTables.SharedTotalGroup(t)));
        Assert.All(PublicTables.ArrestDemographicTables, t => Assert.Equal(PublicTables.ArrestDemographicTables, PublicTables.SharedTotalGroup(t)));
        Assert.Equal([PublicTables.OffensesByMonth], PublicTables.SharedTotalGroup(PublicTables.OffensesByMonth));
        // Every demographic table is in one of the two groups; the arrests' total is the arrests table's, always printed.
        Assert.Equal(PublicTables.All.Where(t => t.Demographic).Select(t => t.Key).Order(),
            PublicTables.VictimTables.Concat(PublicTables.ArrestDemographicTables).Order());
        Assert.All(PublicTables.ArrestDemographicTables, t => Assert.True(PublicTables.TotalPrintedByAnotherTable(t)));
        Assert.All(PublicTables.VictimTables, t => Assert.False(PublicTables.TotalPrintedByAnotherTable(t)));
    }

    [Fact]
    public void A_lone_figure_above_zero_withholds_the_zeros_so_it_is_never_the_lines_total()
    {
        Assert.Equal([Small, Complement, Complement], PublicSuppressionRules.Apply([3, 0, 0], 5));
    }

    [Fact]
    public void A_figure_an_earlier_issue_suppressed_stays_withheld_and_still_has_its_complement()
    {
        // The earlier issue suppressed the first figure (it was 3); the correction makes it 6. Shown, 6 less the earlier
        // issue's total change would give the earlier 3 back, so it stays withheld, and its line still withholds another.
        Assert.Equal([Complement, None, Complement], PublicSuppressionRules.Apply([6, 120, 40], 5, new HashSet<int> { 0 }));
        Assert.Equal([Complement, Small, None], PublicSuppressionRules.Apply([6, 2, 40], 5, new HashSet<int> { 0 }));
    }

    [Fact]
    public void A_blotter_row_prints_only_the_elements_of_the_allow_list()
    {
        var printed = typeof(BlotterPrintedRow).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name != "EqualityContract")
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(BlotterElements.All.Order(StringComparer.Ordinal), printed);
    }

    [Fact]
    public void The_fingerprint_is_of_what_prints_never_of_a_suppressed_value()
    {
        PublicTableContent Table(int hidden) => new("victims-by-sex", "Victims by sex, 2025", PublicOutputs.Year, new DateOnly(2025, 1, 1),
            new DateOnly(2025, 12, 31), "Victims", "Sex", [new PublicHeading("count", "Victims")],
            [
                new PublicTableRow("F", "Female", [new PublicTableCell("count", hidden, Small)]),
                new PublicTableRow("M", "Male", [new PublicTableCell("count", 120, Complement)]),
            ],
            new PublicTableRow("total", "All victims", [new PublicTableCell("count", 120 + hidden, None)]), "Marking", ["Preliminary"], "Counted", 5, 10);

        // The total differs, so these differ; but two tables differing only in a suppressed value fingerprint the same.
        Assert.NotEqual(PublicOutputContent.Fingerprint(Table(2)), PublicOutputContent.Fingerprint(Table(3)));
        var a = Table(2);
        var b = a with { Rows = [a.Rows[0] with { Cells = [new PublicTableCell("count", 4, Small)] }, a.Rows[1]] };
        Assert.Equal(PublicOutputContent.Fingerprint(a), PublicOutputContent.Fingerprint(b));
        Assert.Equal("fewer than 5", b.Rows[0].Cells[0].Printed(5));
        Assert.Equal("withheld", b.Rows[1].Cells[0].Printed(5));
    }

    [Fact]
    public void A_held_row_that_does_not_print_is_outside_the_blotters_fingerprint()
    {
        var printed = new BlotterPrintedRow("Incident", "26-001", "12/02/2026", "Burglary", "1200 block of Main St", "Open", null);
        var full = new BlotterRowContent("incident.1", "Incident", Guid.NewGuid(), "26-001", BlotterTreatment.Full, [], false, printed);
        var held = new BlotterRowContent("incident.2", "Incident", Guid.NewGuid(), "26-002", BlotterTreatment.Held,
            [new BlotterHeldPerson("name.x.child", "A victim", false)], false, printed with { Number = "26-002" });
        var without = new BlotterContent(new DateOnly(2026, 12, 2), [full], "Marking", ["Note"]);
        var with = without with { Rows = [full, held] };

        Assert.Equal(PublicOutputContent.Fingerprint(without), PublicOutputContent.Fingerprint(with));
        Assert.NotEqual(PublicOutputContent.Fingerprint(without), PublicOutputContent.Fingerprint(with with { Rows = [full, held with { Treatment = BlotterTreatment.Full }] }));
        Assert.NotEqual(PublicOutputContent.Fingerprint(without), PublicOutputContent.Fingerprint(without with { Marking = "Other" }));
    }

    /// <summary>
    /// The owner's ruling of 4 December on charge names: the categories that can reveal family violence or a child print the
    /// agency's neutral label, by category, never by the description's wording; a charge of no known category fails closed.
    /// </summary>
    [Theory]
    [InlineData("13B", null, null, true)]                 // ASSAULT CAUSES BODILY INJURY FAMILY MEMBER: a crime against a person
    [InlineData("13A, 13B", null, null, true)]            // a DPS row mapped to several codes, as D39(b) reads it
    [InlineData("09A", null, null, true)]
    [InlineData("100", null, null, true)]                 // INTERFERENCE WITH CHILD CUSTODY maps to 100 and 90F
    [InlineData("11A", null, null, true)]                 // the fixed sensitive codes are crimes against a person (and reduce anyway)
    [InlineData("120", null, null, true)]                 // robbery, which family violence is decided for (D5)
    [InlineData("90F, 90Z", null, null, true)]            // ABANDON/ENDANGER CHILD; VIOL BOND/PROTECTIVE ORDER
    [InlineData("370", null, null, true)]                 // POSS OF CHILD PORNOGRAPHY
    [InlineData("", null, null, true)]                    // no NIBRS code: its category is not known
    [InlineData("999", null, null, true)]                 // the Texas table's "not reportable": not a NIBRS offense
    [InlineData("90Z", "Person", null, true)]             // the catalog itself says a crime against a person
    [InlineData("220", null, null, false)]                // burglary
    [InlineData("23F", null, null, false)]
    [InlineData("90D", null, null, false)]                // DRIVING WHILE INTOXICATED
    [InlineData("35A", null, null, false)]
    [InlineData("90Z", null, null, false)]                // all other offenses: its code says nothing about a family or a child
    [InlineData("90Z", "Person, Property, Society", null, false)]
    [InlineData("90Z", null, "13B", true)]          // the arrest's NIBRS arrest offense (DE 45) adds a labelled category
    [InlineData("", null, "90Z", true)]             // but never supplies one to a charge with no code: it stays unknown
    [InlineData("90Z", null, "90D", false)]
    public void A_charge_whose_category_can_reveal_family_violence_or_a_child_prints_the_neutral_label(
        string codes, string? crimeAgainst, string? arrestOffense, bool neutral) =>
        Assert.Equal(neutral, BlotterChargeNames.UsesNeutralLabel(codes.Split(',', StringSplitOptions.TrimEntries), crimeAgainst, arrestOffense));

    /// <summary>The owner's ruling of 6 December (ruling 2): a charge is named as the FBI names its NIBRS offense.</summary>
    [Theory]
    [InlineData("23F", "", null, "Theft From Motor Vehicle")]            // its own code
    [InlineData("90D", "", "35A", "Driving Under the Influence")]        // its own code, whatever the arrest's offense
    [InlineData("", "23C, 23H", "23C", "Shoplifting")]                   // several: the arrest's NIBRS arrest offense (DE 45) among them
    [InlineData("", "23C, 23H", "35A", null)]                            // DE 45 not among them: not settled
    [InlineData("", "23C, 23H", null, null)]                             // several, no DE 45: not settled
    [InlineData("", "35A", null, "Drug/Narcotic Violations")]            // one listed code
    [InlineData("", "", null, null)]                                      // none
    [InlineData("999", "", null, null)]                                   // not a NIBRS offense
    public void A_charge_is_named_by_its_nibrs_offense_where_one_is_settled(string own, string listed, string? arrestOffense, string? expected) =>
        Assert.Equal(expected, BlotterChargeNames.NibrsName(own, listed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), arrestOffense));

    [Fact]
    public void The_blotter_says_whether_it_names_charges_as_the_fbi_does()
    {
        var settings = new ReportSettings(StateProfile.Texas, DayOfWeek.Sunday, 10, new DateOnly(2026, 1, 4), 5, ReportSettingValues.HundredBlock, [],
            ReportSettingValues.ToTheHour, ReportSettingValues.AnotherUser, "Marking");
        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings), n => n.Contains("an arrest's charge, are named as the FBI names them", StringComparison.Ordinal));
        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings), n => n.Contains("or where its offense is not settled", StringComparison.Ordinal));
        var described = settings with { BlotterChargeWording = ReportSettingValues.CatalogDescription };
        Assert.DoesNotContain(MediaBlotter.Notes(new DateOnly(2026, 12, 2), described), n => n.Contains("an arrest's charge", StringComparison.Ordinal));
        Assert.DoesNotContain(MediaBlotter.Notes(new DateOnly(2026, 12, 2), described), n => n.Contains("not settled", StringComparison.Ordinal));
    }

    [Fact]
    public void The_blotter_says_how_it_names_those_charges_in_the_agencys_words()
    {
        var settings = new ReportSettings(StateProfile.Texas, DayOfWeek.Sunday, 10, new DateOnly(2026, 1, 4), 5, ReportSettingValues.HundredBlock, [],
            ReportSettingValues.ToTheHour, ReportSettingValues.AnotherUser, "Marking") { BlotterNeutralChargeLabel = "Charge withheld" };

        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings),
            n => n.Contains("\"Charge withheld\", with its level", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ReportSettingValues.ToTheHour, 14, "12/02/2026, between 14:00 and 15:00")]
    [InlineData(ReportSettingValues.ToTheHour, 23, "12/02/2026, between 23:00 and 00:00")]
    [InlineData(ReportSettingValues.ToFourHours, 14, "12/02/2026, between 12:00 and 16:00")]
    [InlineData(ReportSettingValues.DateWithoutTime, 14, "12/02/2026")]
    [InlineData(ReportSettingValues.ToTheHour, null, "12/02/2026")]
    public void The_blotter_gives_the_time_at_the_agencys_precision(string precision, int? hour, string expected) =>
        Assert.Equal(expected, MediaBlotter.WhenText(new DateOnly(2026, 12, 2), hour, estimated: false, precision));

    [Theory]
    [InlineData(ReportSettingValues.HundredBlock, "1200 block of N Main St", "78701", "1200 block of N Main St")]
    [InlineData(ReportSettingValues.HundredBlock, null, "78701", "ZIP code 78701")]
    [InlineData(ReportSettingValues.Area, "1200 block of N Main St", "78701", "ZIP code 78701")]
    [InlineData(ReportSettingValues.HundredBlock, null, null, null)]
    public void A_location_is_masked_or_given_by_its_area(string precision, string? block, string? zip, string? expected) =>
        Assert.Equal(expected, MediaBlotter.Masked(block, zip, precision));

    [Theory]
    [InlineData(true, true, null, true)]     // derived yes
    [InlineData(true, null, true, true)]     // the officer said yes
    [InlineData(true, null, null, true)]     // waiting for the officer's choice: reduced, failing closed
    [InlineData(true, null, false, false)]   // the officer said no
    [InlineData(true, false, null, false)]   // derived no
    [InlineData(false, null, null, false)]   // no crime against a person or robbery
    public void An_undecided_texas_family_violence_flag_reduces_the_row(bool applies, bool? derived, bool? set, bool reduces) =>
        Assert.Equal(reduces, MediaBlotter.ReducesAsFamilyViolence(new TexasFamilyViolenceIndicator(applies, derived, set, "")));

    [Fact]
    public void The_catalogue_is_fixed_tables_with_demographics_for_a_year_only()
    {
        Assert.Equal(PublicTables.All.Count, PublicTables.All.Select(t => t.Key).Distinct().Count());
        Assert.All(PublicTables.All.Where(t => t.Demographic), t => Assert.Equal([PublicOutputs.Year], t.Periods));
        Assert.All(PublicTables.All, t => Assert.NotEmpty(t.Reads));
        Assert.Null(PublicTables.Find("offenses-by-officer"));
    }
}
