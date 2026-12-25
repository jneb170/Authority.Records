using System.Globalization;
using System.Reflection;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// Every record restriction is classified for outputs that leave the agency (roadmap 1.21, D37), so a value added later fails
/// closed until it is: dropped from the blotter, and refusing public statistics. This is the spec's
/// <c>PublicOutputRestrictionCoverageTests</c>; 3.3's nondisclosure mark needs a row here when it is added.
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
            "saying whether the media blotter leaves it out or drops it, whether public statistics count it (D37), and what a release copy does with it.");

    [Fact]
    public void Sealed_and_internal_records_never_reach_the_blotter_and_juvenile_and_sensitive_ones_are_left_out_and_counted()
    {
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Sealed));
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Internal));
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.HeldForCourtOrder));
        // 3.3 D15: dropped, not left out and counted, since the count would tell the preparer of a record they may not see.
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Nondisclosed));
        Assert.Equal(BlotterRestrictionRule.LeaveOut, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Juvenile));
        Assert.Equal(BlotterRestrictionRule.LeaveOut, PublicOutputRestrictions.ForBlotter((int)RecordRestrictions.Sensitive));
        // A record carrying both is dropped: dropping says nothing, leaving out is counted.
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter((int)(RecordRestrictions.Juvenile | RecordRestrictions.Sealed)));
        Assert.Null(PublicOutputRestrictions.ForBlotter(0));
    }

    [Fact]
    public void A_restriction_no_row_classifies_fails_closed()
    {
        const int later = 64; // the next flag somebody adds
        Assert.Equal(BlotterRestrictionRule.Drop, PublicOutputRestrictions.ForBlotter(later));
        Assert.NotEqual(0, later & PublicOutputRestrictions.Unknown);
        Assert.Equal(ReleaseRestrictionRule.Refuse, PublicOutputRestrictions.ForRelease(later | (int)RecordRestrictions.Nondisclosed));
        Assert.Equal(0, (int)(RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.Sensitive | RecordRestrictions.Internal
                              | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed)
                        & PublicOutputRestrictions.Unknown);
    }

    [Fact]
    public void A_release_copy_leaves_a_nondisclosed_person_out_and_is_refused_for_a_record_that_may_not_leave_at_all()
    {
        foreach (var clerk in new[] { RecordRestrictions.None, RecordRestrictions.Juvenile, RecordRestrictions.Sensitive, RecordRestrictions.Internal })
            Assert.Equal(ReleaseRestrictionRule.ClerkDecides, PublicOutputRestrictions.ForRelease((int)clerk));
        Assert.Equal(ReleaseRestrictionRule.WithholdPerson, PublicOutputRestrictions.ForRelease((int)(RecordRestrictions.Nondisclosed | RecordRestrictions.Sensitive)));
        Assert.Equal(ReleaseRestrictionRule.Refuse, PublicOutputRestrictions.ForRelease((int)(RecordRestrictions.Sealed | RecordRestrictions.Nondisclosed)));
        Assert.Equal(ReleaseRestrictionRule.Refuse, PublicOutputRestrictions.ForRelease((int)RecordRestrictions.HeldForCourtOrder));
    }

    [Fact]
    public void Public_statistics_count_every_restriction_but_the_held_ones_unless_the_agency_leaves_the_closed_ones_out()
    {
        // A record a court order removed, back from a restored backup (1.20, D29), is counted under no choice: it should not be there.
        Assert.Equal((int)RecordRestrictions.HeldForCourtOrder, PublicOutputRestrictions.NotCountedInStatistics(countRestricted: true));
        var leftOut = PublicOutputRestrictions.NotCountedInStatistics(countRestricted: false);
        Assert.Equal((int)(RecordRestrictions.Sealed | RecordRestrictions.Internal | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed), leftOut);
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
        // ...but [1, 1] with the total gives both back (only 1 and 1 make 2), so another figure is withheld. A reader who
        // knows the rules knows the two make 2 or 8 (the sums that need it), so each is 1 or 4.
        Assert.Equal([Small, Small, Complement, None], PublicSuppressionRules.Apply([1, 1, 100, 0], 5));
    }

    [Fact]
    public void The_check_finds_the_lines_that_print_the_same_even_where_some_splits_are_withheld_whole()
    {
        // Hispanic 1, not Hispanic 95, unknown 2, not recorded 2: the three small figures make 5, and the lines that print
        // the same way split it 1, 2, 2 in any order (1, 1, 3 is one of the lines always withheld whole). Each is 1 or 2.
        Assert.Equal([Small, None, Small, Small], PublicSuppressionRules.Apply([1, 95, 2, 2], 5));
    }

    [Fact]
    public void A_few_lines_of_each_total_are_withheld_whole_so_a_line_withheld_whole_never_stands_alone()
    {
        // A figure an earlier issue withheld, now 0, beside two of 5: withholding the first 5 leaves the reader one line
        // (the withheld figure 0 and the 5), so the line is withheld whole.
        var withheldBefore = new HashSet<int> { 0 };
        Assert.Equal([Complement, Complement, Complement], PublicSuppressionRules.Line([0, 5, 5], 5, withheldBefore, null).Cells);
        // Were it the only line of ten withheld whole, a reader with the total would know it. Lines whose figures are 1 but
        // for one of 1 to 3 and one that takes the rest are always withheld whole, so the reader cannot tell it from them.
        int[][] cover = [[1, 1, 8], [8, 1, 1], [2, 1, 7], [1, 7, 2], [3, 6, 1]];
        Assert.All(cover, line => Assert.Equal([Complement, Complement, Complement], PublicSuppressionRules.Line(line, 5, withheldBefore, null).Cells));
        Assert.Equal([Complement, Complement, Complement], PublicSuppressionRules.Line([1, 1, 100], 5, null, null).Cells);
        // So among the lines of ten that print the same, the figure an earlier issue withheld takes several values.
        var same = Lines(3, 10).Where(l => l.Sum() == 10 && PublicSuppressionRules.Line(l, 5, withheldBefore, null).WithholdTotal).ToList();
        Assert.Contains([0, 5, 5], same);
        Assert.True(same.Select(l => l[0]).Distinct().Count() >= 2);
    }

    /// <summary>
    /// The reader's check (spec 1.21, D43): a reader who knows the rules replays them, and learns what their choices say.
    /// </summary>
    [Fact]
    public void A_complement_a_reader_who_replays_the_rules_could_see_through_withholds_the_line()
    {
        // [2, 5, 99]: withholding the 5 is enough, since the "fewer than" figure and the 5 make 7 (1 and 6, or 2 and 5).
        Assert.Equal([Small, Complement, None], PublicSuppressionRules.Apply([2, 5, 99], 5));
        // [1, 5, 100]: withholding the 5 is not (only 1 and 5 make 6). Printing the 5 and withholding the 100 instead, as the
        // rules once did, told a reader who knows them that the 5 was not enough, which happens only when the "fewer than"
        // figure is 1. No complement is safe from that reader, so the line is withheld whole, none marked "fewer than".
        var (cells, withholdTotal) = PublicSuppressionRules.Line([1, 5, 100], 5, null, null);
        Assert.Equal([Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // The old choice, replayed: of every line that prints the 5 and adds up to 106, only [1, 5, 100] withholds the last.
        Assert.Equal([1], Enumerable.Range(1, 4).Where(x => OldNextSmallestEnough([x, 5, 106 - 5 - x], 5) == 2).ToList());
    }

    /// <summary>
    /// The larger complement (the owner's decision of 7 December 2026, D43): where the next-smallest complement fails the
    /// reader's check, the smallest figure that stays at or above the minimum whatever the "fewer than" figures add up to is
    /// withheld in its place, and the check runs again against a reader who knows that the first choice failed.
    /// </summary>
    [Fact]
    public void Where_the_next_smallest_complement_fails_whatever_the_fewer_than_figure_a_larger_one_is_withheld()
    {
        // Male 100, female 5, unknown 5, not recorded 4. Withholding the female 5 told a reader it was at most the unknown 5
        // printed after it (else that one would be the next-smallest), so 5, and the "fewer than" figure 4; the line was
        // withheld whole. A figure of at least 8 (5, and 3 for what one "fewer than 5" may add) is withheld instead: the 100.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([100, 5, 5, 4], 5, null, null);
        Assert.Equal([Complement, None, None, Small], cells);
        Assert.False(withholdTotal);
        // The first choice fails whatever the "fewer than" figure is, so every line that prints both 5s and adds up to 114
        // takes the larger complement: the reader knows the first choice failed, and the "fewer than" figure is still 1 to 4.
        Assert.All(Enumerable.Range(1, 4), x => Assert.Equal(cells, PublicSuppressionRules.Line([104 - x, 5, 5, x], 5, null, null).Cells));
        // So does a line of seven races: 8, 5, 5, 4, 0, 0, 0 withholds the 8.
        Assert.Equal([Complement, None, None, Small, None, None, None], PublicSuppressionRules.Line([8, 5, 5, 4, 0, 0, 0], 5, null, null).Cells);
        // A first choice that fails at both ends of the "fewer than" figures' range: 1, 1 and 4, 4 beside a withheld 5 each
        // make one sum only. Withholding the 17 or the 11 instead, each line prints like the other and like no other line
        // adding up to 24 with a 5: each "fewer than" figure is 1 or 4, the same as the other.
        cells = PublicSuppressionRules.Line([1, 1, 17, 5], 5, null, null).Cells;
        Assert.Equal([Small, Small, Complement, None], cells);
        var same = Lines(3, 19).Where(l => l.Sum() == 19).Select(l => new[] { l[0], l[1], l[2], 5 })
            .Where(l => PublicSuppressionRules.Line(l, 5, null, null).Cells.SequenceEqual(cells)).ToList();
        Assert.Equal([[1, 1, 17, 5], [4, 4, 11, 5]], same);
    }

    /// <summary>
    /// The example of #561's notes: [176, 254, 1, 5]. Both choices fail the reader's check, so the line is withheld whole: the
    /// next-smallest complement (the 5) fails only because the "fewer than" figure is 1, so a larger complement there would
    /// tell a reader who knows the rules that it is 1, as the rules before #561 told it for [1, 5, 100].
    /// </summary>
    [Fact]
    public void A_line_whose_larger_complement_would_say_why_the_next_smallest_failed_is_withheld_whole()
    {
        var (cells, withholdTotal) = PublicSuppressionRules.Line([176, 254, 1, 5], 5, null, null);
        Assert.Equal([Complement, Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // Every other line that prints the 254 and the 5 and adds up to 436 keeps its next-smallest complement, the 5: "fewer
        // than 5" and a withheld 5 to 7 make 7 to 9 more than one way. Withholding the 176 instead and printing the 5 would
        // be this line alone.
        Assert.All(Enumerable.Range(2, 3), x => Assert.Equal([None, None, Small, Complement], PublicSuppressionRules.Line([177 - x, 254, x, 5], 5, null, null).Cells));
        // The larger complement, checked and refused: every figure is withheld, none as "fewer than".
        (cells, withholdTotal) = PublicSuppressionRules.Line([1, 5, 100], 5, null, null);
        Assert.Equal([Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // No larger complement to try: the next-smallest, 50, is already at least 8, and withholding it tells a reader it is
        // at most the 50 printed after it, so 50, and the 4 is 4.
        (cells, withholdTotal) = PublicSuppressionRules.Line([4, 50, 50, 100], 5, null, null);
        Assert.Equal([Complement, Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
    }

    [Fact]
    public void A_line_under_the_minimum_in_all_shows_nothing()
    {
        var (cells, withholdTotal) = PublicSuppressionRules.Line([2, 1, 0], 5, null, null);
        Assert.Equal([Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
    }

    /// <summary>
    /// The queued follow-up of 6 December (spec 1.21, "Q2's questions, answered", item 4): a line whose total is under the
    /// minimum is checked as a reader would check it.
    /// </summary>
    [Fact]
    public void Four_victims_of_four_races_are_not_given_back_as_one_each()
    {
        // White, Black, American Indian, Asian, Pacific Islander, unknown, not recorded: one victim of each of four races.
        // Four "fewer than 5" figures and a "fewer than 5" total gave each back as 1 (four figures of at least 1 make at most
        // 4 only as 1, 1, 1 and 1). The line is withheld whole, none marked "fewer than".
        var (cells, withholdTotal) = PublicSuppressionRules.Line([1, 1, 1, 1, 0, 0, 0], 5, null, null);
        Assert.Equal(Enumerable.Repeat(Complement, 7), cells);
        Assert.True(withholdTotal);
        // Every line of seven figures from 1 to 4 in all prints the same, so the reader can tell no figure, nor the total.
        Assert.All(Lines(7, 4).Where(l => l.Sum() >= 1), l => Assert.Equal(cells, PublicSuppressionRules.Line(l, 5, null, null).Cells));
    }

    [Fact]
    public void A_line_under_the_minimum_whose_total_another_table_prints_gives_nothing_back()
    {
        // Three apprehensions in the year, which the arrests table prints: two of one race, one of another. Marked "fewer than"
        // beside a withheld figure, the withheld one could only be 0 against 3; marked or not, the line now shows nothing.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([2, 1, 0, 0], 5, null, null);
        Assert.Equal([Complement, Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // Every line of four figures adding up to 3 prints the same, so a reader who has the 3 can tell no figure: each is
        // anything from 0 to 3.
        var same = Lines(4, 3).Where(l => l.Sum() == 3).ToList();
        Assert.All(same, l => Assert.Equal(cells, PublicSuppressionRules.Line(l, 5, null, null).Cells));
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal([0, 1, 2, 3], same.Select(l => l[i]).Distinct().Order()));
    }

    /// <summary>
    /// Every line of a few figures, each way it can print, against a reader who knows the rules, every figure printed and the
    /// total (as another table may print it), and replays the rules on every line that prints the same way: no withheld figure
    /// takes one value only. Also against a reader without the total, who sees "fewer than" or "withheld" in its place, after
    /// an earlier issue that withheld the first figure, and after one that printed two figures (a reader who does not know
    /// whether they changed).
    /// </summary>
    [Theory]
    [InlineData(2, 5, 40)]
    [InlineData(3, 5, 30)]
    [InlineData(4, 5, 20)]
    [InlineData(5, 5, 14)]
    [InlineData(3, 7, 30)]
    [InlineData(3, 10, 36)]
    public void A_reader_who_replays_the_rules_works_out_no_withheld_figure(int figures, int minimum, int limit)
    {
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true, l => PublicSuppressionRules.Line(l, minimum, null, null)));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: false, l => PublicSuppressionRules.Line(l, minimum, null, null)));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true,
            l => PublicSuppressionRules.Line(l, minimum, new HashSet<int> { 0 }, null)));
        // After an earlier issue that printed the first figure as the minimum and the last as 0.
        var printedBefore = new PublicLineHistory(new HashSet<int>(), (i, value) => (i == 0 && value == minimum) || (i == figures - 1 && value == 0));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true, l => PublicSuppressionRules.Line(l, minimum, printedBefore), printedBefore));
    }

    /// <summary>
    /// The same reader, over lines with totals large enough for a larger complement (the owner's decision of 7 December
    /// 2026): the lines include some that print one, and no withheld figure takes one value only.
    /// </summary>
    [Theory]
    [InlineData(4, 5, 30)]
    [InlineData(4, 7, 32)]
    [InlineData(5, 5, 20)]
    public void A_reader_who_replays_the_rules_works_out_nothing_from_a_larger_complement(int figures, int minimum, int limit)
    {
        Assert.Contains(Lines(figures, limit), l => TookLarger(l, PublicSuppressionRules.Line(l, minimum, null, null).Cells));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true, l => PublicSuppressionRules.Line(l, minimum, null, null)));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: false, l => PublicSuppressionRules.Line(l, minimum, null, null)));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true,
            l => PublicSuppressionRules.Line(l, minimum, new HashSet<int> { 0 }, null)));
        var printedBefore = new PublicLineHistory(new HashSet<int>(), (i, value) => (i == 1 && value == minimum) || (i == figures - 1 && value == 0));
        Assert.Empty(WorkedOut(figures, minimum, limit, totalKnown: true, l => PublicSuppressionRules.Line(l, minimum, printedBefore), printedBefore));
    }

    /// <summary>
    /// Whether a line with no earlier issue printed with a larger complement: a figure above zero prints that is smaller
    /// than the one withheld, which the next-smallest complement never leaves.
    /// </summary>
    private static bool TookLarger(int[] line, IReadOnlyList<PublicSuppression> cells) =>
        Enumerable.Range(0, line.Length).Any(i => cells[i] == Complement
            && Enumerable.Range(0, line.Length).Any(j => cells[j] == None && line[j] > 0 && line[j] < line[i]));

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    public void A_correction_with_many_figures_an_earlier_issue_withheld_still_shows_its_fewer_than_figures(int minimum)
    {
        // Seven races, four of them withheld by an earlier issue: the reader's check must find the lines that print the
        // same within ReaderCheckLimit, not run out of it and withhold the line whole.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([300, 2, 250, 40, 0, 7, 1], minimum, new HashSet<int> { 0, 2, 3, 4 }, null);
        Assert.Equal(Small, cells[1]);
        Assert.Equal(Small, cells[6]);
        Assert.False(withholdTotal);
    }

    [Fact]
    public void A_figure_an_earlier_issue_printed_unchanged_protects_nothing_so_the_line_is_withheld_where_nothing_else_can_be()
    {
        // The first issue printed M 6, F 5, U 0; now U is 1. Both 6 and 5 are known, so withholding either gives nothing, and
        // the total less them gives U back: the line is withheld whole.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([6, 5, 1], 5, null, knownBefore: new HashSet<int> { 0, 1 });
        Assert.Equal([Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // Had M changed, it would be withheld beside U instead: U and M make 8 (U 1 to 3, M 7 to 5).
        (cells, withholdTotal) = PublicSuppressionRules.Line([7, 5, 1, 0], 5, null, knownBefore: new HashSet<int> { 1 });
        Assert.Equal([Complement, None, Small, None], cells);
        Assert.False(withholdTotal);
    }

    /// <summary>
    /// The known limit the owner accepted on 4 December (spec 1.21, "Owner's rulings (4 December 2026)", ruling 3): a
    /// correction that can be worked out because every other figure is unchanged. Withholding every figure and the total is
    /// the most the rules do, and it is not enough against a reader who assumes the rest unchanged and has the total from
    /// another table.
    /// </summary>
    [Fact]
    public void A_correction_worked_out_because_every_other_figure_is_unchanged_is_the_accepted_limit()
    {
        // Issued: M 10, F 5, U 0, total 15. Corrected: a sixteenth person, of unknown sex, so M 10, F 5, U 1, total 16.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([10, 5, 1], 5, null, knownBefore: new HashSet<int> { 0, 1 });

        // The most the rules do: every figure and the total withheld.
        Assert.Equal([Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
        // The limit: the first issue printed M and F, and with the 16 from another table a reader who assumes them unchanged
        // gives U as 16 − 10 − 5.
        var (first, _) = PublicSuppressionRules.Line([10, 5, 0], 5, null, null);
        Assert.Equal([None, None, None], first);
    }

    /// <summary>
    /// A correction to two "fewer than" figures beside figures the earlier issue printed unchanged: a reader who takes both
    /// as still under the minimum gets their sum from the total, and 2 can only be 1 and 1.
    /// </summary>
    [Fact]
    public void A_correction_to_two_small_figures_beside_unchanged_ones_is_withheld_whole()
    {
        // Issued: 1, 2, 100, 0 (two "fewer than 5", total 103). Corrected: 1, 1, 100, 0, total 102.
        var (cells, withholdTotal) = PublicSuppressionRules.Line(
            [1, 1, 100, 0], 5, suppressedBefore: new HashSet<int> { 0, 1 }, knownBefore: new HashSet<int> { 2, 3 });
        Assert.Equal([Complement, Complement, Complement, Complement], cells);
        Assert.True(withholdTotal);
    }

    /// <summary>
    /// The owner's ruling of 6 December (ruling 3): a total another table prints (the year's arrests table) is known, so the
    /// line protects its figures without withholding it; and where that leaves a figure with one possible value, no figure is
    /// marked "fewer than". The rules now take every line's total as known, so this holds for every table; and a line of two
    /// figures, such as juveniles and adults, with a figure under the minimum is withheld whole.
    /// </summary>
    [Fact]
    public void A_total_another_table_prints_protects_nothing_and_a_figure_it_would_give_back_is_not_marked_fewer_than()
    {
        // Six apprehensions, one a juvenile's: with the total known, a withheld five and "fewer than 5" can only be 5 and 1.
        var (cells, withholdTotal) = PublicSuppressionRules.Line([1, 5], 5, null, null);
        Assert.Equal([Complement, Complement], cells);
        Assert.True(withholdTotal);
        // Eight, four of them juveniles': "fewer than 5" twice can only be 4 and 4, and were it the only line of eight withheld
        // whole, withholding it would say the same. With the lines always withheld whole (1 and 7, 2 and 6, 3 and 5, and the
        // other way round), every line of two with a figure under 5 is.
        Assert.All(new[] { new[] { 4, 4 }, [1, 7], [3, 5], [7, 1] }, line =>
            Assert.Equal([Complement, Complement], PublicSuppressionRules.Line(line, 5, null, null).Cells));
        // At a higher minimum too: "fewer than 10" beside a withheld 200 would tell a reader the 4 is 4 to 9, since the lines
        // with 1 to 3 are withheld whole.
        Assert.Equal([Complement, Complement], PublicSuppressionRules.Line([4, 200], 10, null, null).Cells);
        // A line under the minimum with its total known: three juveniles and no adult would be three.
        (cells, _) = PublicSuppressionRules.Line([3, 0], 5, null, null);
        Assert.Equal([Complement, Complement], cells);
        // A line of more figures keeps "fewer than" where a complement is enough against the known total.
        (cells, withholdTotal) = PublicSuppressionRules.Line([1, 9, 0], 5, null, null);
        Assert.Equal([Small, Complement, None], cells);
        Assert.False(withholdTotal);
    }

    [Fact]
    public void A_total_withheld_with_another_table_withholds_a_figure_so_the_figures_do_not_add_up_to_it()
    {
        // Nothing withheld: the first figure is.
        Assert.Equal([Complement, None, None], PublicSuppressionRules.HideTotal([None, None, None], null));
        // A figure already withheld, and not known from an earlier issue, hides the total already.
        Assert.Equal([Small, Complement, None], PublicSuppressionRules.HideTotal([Small, Complement, None], null));
        // A withheld figure an earlier issue printed unchanged hides nothing: another is withheld.
        Assert.Equal([Complement, Complement, None], PublicSuppressionRules.HideTotal([Complement, None, None], new HashSet<int> { 0 }));
        // Only zeros: one is withheld (a withheld figure is 0 or at least the minimum to a reader).
        Assert.Equal([Complement, None], PublicSuppressionRules.HideTotal([None, None], null));
        // Every figure known: their sum is, and nothing here can hide it.
        Assert.Equal([None, None], PublicSuppressionRules.HideTotal([None, None], new HashSet<int> { 0, 1 }));
    }

    [Fact]
    public void The_figure_that_hides_a_total_is_chosen_by_its_place_so_a_replaying_reader_learns_nothing_from_the_choice()
    {
        // 0, 5, 5 with the total withheld for another table's sake. Withholding the smallest figure above zero (the first 5)
        // told a reader who knows the rules that it was above zero (else the other 5 would be withheld) and at most 5 (else
        // the 5 printed would be): 5, and the total 10. The first figure is withheld, whatever it is.
        var cells = PublicSuppressionRules.HideTotal([None, None, None], null);
        Assert.Equal([Complement, None, None], cells);
        // Any figure that is 0 or at least 5 there prints the same, so the total is 10, or 15 or more.
        Assert.All(new[] { 0, 5, 6, 40 }, first => Assert.Equal(cells, PublicSuppressionRules.HideTotal(
            PublicSuppressionRules.Line([first, 5, 5], 5, null, null).Cells, null)));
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
    public void A_lone_figure_above_zero_is_never_shown_as_the_lines_total()
    {
        // 3, 0, 0: the line is under the minimum, so it is withheld whole.
        Assert.Equal([Complement, Complement, Complement], PublicSuppressionRules.Apply([3, 0, 0], 5));
        // 3, 0, 0, 40: the 40 is withheld beside it.
        Assert.Equal([Small, None, None, Complement], PublicSuppressionRules.Apply([3, 0, 0, 40], 5));
    }

    [Fact]
    public void A_figure_an_earlier_issue_suppressed_stays_withheld_and_still_has_its_complement()
    {
        // The earlier issue suppressed the first figure (it was 3); the correction makes it 6. Shown, 6 less the earlier
        // issue's total change would give the earlier 3 back, so it stays withheld, and its line still withholds another.
        Assert.Equal([Complement, None, Complement], PublicSuppressionRules.Apply([6, 120, 40], 5, new HashSet<int> { 0 }));
        Assert.Equal([Complement, Small, None], PublicSuppressionRules.Apply([6, 2, 40], 5, new HashSet<int> { 0 }));
    }

    /// <summary>Every line of <paramref name="figures"/> figures adding up to at most <paramref name="limit"/>.</summary>
    private static IEnumerable<int[]> Lines(int figures, int limit)
    {
        if (figures == 0)
        {
            yield return [];
            yield break;
        }
        for (var first = 0; first <= limit; first++)
            foreach (var rest in Lines(figures - 1, limit - first))
                yield return [first, .. rest];
    }

    /// <summary>
    /// The withheld figures a reader who replays the rules works out: lines are grouped by what prints (each figure printed
    /// or how it is marked, and the total, or how it is marked when the reader does not have it), and a withheld figure, or
    /// a withheld total the reader does not have, that takes one value in every line of its group is worked out.
    /// </summary>
    private static List<string> WorkedOut(
        int figures, int minimum, int limit, bool totalKnown, Func<int[], (IReadOnlyList<PublicSuppression> Cells, bool WithholdTotal)> rules,
        PublicLineHistory? earlier = null)
    {
        var failures = new List<string>();
        var printed = Lines(figures, limit).Select(l => (Line: l, Shown: rules(l))).ToList();
        foreach (var group in printed.GroupBy(p =>
        {
            var marks = string.Join(",", p.Shown.Cells.Select((c, i) => c == None ? p.Line[i].ToString(CultureInfo.InvariantCulture) : c.ToString()));
            var sum = p.Line.Sum();
            var total = totalKnown || !p.Shown.WithholdTotal ? sum.ToString(CultureInfo.InvariantCulture)
                : sum >= 1 && sum < minimum ? "fewer than" : "withheld";
            return $"{marks} | {total}";
        }))
        {
            var cells = group.First().Shown.Cells;
            if (totalKnown && group.First().Line.Sum() == 0)
                continue; // a total of 0 gives every figure as 0, whatever prints
            if (earlier is null)
            {
                for (var i = 0; i < figures; i++)
                    if (cells[i] != None && group.Select(p => p.Line[i]).Distinct().Count() < 2)
                        failures.Add($"{group.Key}: figure {i} is {group.First().Line[i]}");
            }
            else
            {
                // The reader assumes the figures an earlier issue printed are unchanged, as they are in this line, and so
                // considers only the lines of the group that keep them. A lone figure left, or a sum of 0 left, is the
                // accepted limit of a correction (D40).
                var lines = group.Select(p => p.Line).ToList();
                foreach (var line in lines)
                {
                    var known = Enumerable.Range(0, figures).Where(i => earlier.Printed(i, line[i])).ToList();
                    var unknown = Enumerable.Range(0, figures).Where(i => cells[i] != None && !known.Contains(i)).ToList();
                    if (unknown.Count < 2 || unknown.Sum(i => line[i]) == 0)
                        continue;
                    var considered = lines.Where(l => known.All(j => l[j] == line[j])).ToList();
                    foreach (var i in unknown.Where(i => considered.Select(l => l[i]).Distinct().Count() < 2))
                        failures.Add($"{group.Key}: figure {i} is {line[i]} in [{string.Join(",", line)}]");
                }
            }
            if (!totalKnown && group.First().Shown.WithholdTotal && group.Select(p => p.Line.Sum()).Distinct().Count() < 2)
                failures.Add($"{group.Key}: the total is {group.First().Line.Sum()}");
        }
        return failures;
    }

    /// <summary>
    /// The figure the rules before the reader's check withheld beside a lone "fewer than" figure with the total known: the
    /// smallest above zero that is enough by itself (<c>Protected</c>, against a reader who does not replay the rules).
    /// </summary>
    private static int OldNextSmallestEnough(int[] line, int minimum)
    {
        var small = Array.FindIndex(line, v => v >= 1 && v < minimum);
        return Enumerable.Range(0, line.Length).Where(i => i != small && line[i] > 0).OrderBy(i => line[i]).ThenBy(i => i)
            .First(i => Enumerable.Range(1, minimum - 1).Count(x => (line[small] + line[i] - x) is var r && (r == 0 || r >= minimum)) >= 2);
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
        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings, PublicAreas.ByZip), n => n.Contains("an arrest's charge, are named as the FBI names them", StringComparison.Ordinal));
        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings, PublicAreas.ByZip), n => n.Contains("or where its offense is not settled", StringComparison.Ordinal));
        var described = settings with { BlotterChargeWording = ReportSettingValues.CatalogDescription };
        Assert.DoesNotContain(MediaBlotter.Notes(new DateOnly(2026, 12, 2), described, PublicAreas.ByZip), n => n.Contains("an arrest's charge", StringComparison.Ordinal));
        Assert.DoesNotContain(MediaBlotter.Notes(new DateOnly(2026, 12, 2), described, PublicAreas.ByZip), n => n.Contains("not settled", StringComparison.Ordinal));
    }

    [Fact]
    public void The_blotter_says_how_it_names_those_charges_in_the_agencys_words()
    {
        var settings = new ReportSettings(StateProfile.Texas, DayOfWeek.Sunday, 10, new DateOnly(2026, 1, 4), 5, ReportSettingValues.HundredBlock, [],
            ReportSettingValues.ToTheHour, ReportSettingValues.AnotherUser, "Marking") { BlotterNeutralChargeLabel = "Charge withheld" };

        Assert.Contains(MediaBlotter.Notes(new DateOnly(2026, 12, 2), settings, PublicAreas.ByZip),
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
    [InlineData(ReportSettingValues.HundredBlock, "1200 block of N Main St", "ZIP code 78701", "1200 block of N Main St")]
    [InlineData(ReportSettingValues.HundredBlock, null, "ZIP code 78701", "ZIP code 78701")]
    [InlineData(ReportSettingValues.Area, "1200 block of N Main St", "ZIP code 78701", "ZIP code 78701")]
    [InlineData(ReportSettingValues.HundredBlock, null, null, null)]
    public void A_location_is_masked_or_given_by_its_area(string precision, string? block, string? area, string? expected) =>
        Assert.Equal(expected, MediaBlotter.Masked(block, area, precision));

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
