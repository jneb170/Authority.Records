using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>
/// The mapping's fixed changes and crosswalk (roadmap 1G.0 PR 4, D9, D37): each change at its edges, times read in the
/// agency's zone across daylight saving whatever the server's zone, a code with no answer held and listed, skip skipping,
/// and nothing ever falling back to "other".
/// </summary>
public sealed class InterfaceMappingRunnerTests
{
    private static readonly InterfaceMessageType Type = InterfaceMessageTypes.TestItemIn;
    private static readonly TimeZoneInfo Chicago = AgencyTimeZone.FromConfigValue("America/Chicago");
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();

    private static InterfaceReadItem Item(params (string Name, string? Value)[] fields) =>
        new(fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal));

    private static InterfaceMappingLine Line(string to, InterfaceMappingChange change) => new(to, change);

    private static InterfaceMappedItem Run(InterfaceReadItem item, InterfaceCrosswalkBook? book = null, params InterfaceMappingLine[] lines) =>
        InterfaceMappingRunner.Run(Type, lines, item, book ?? InterfaceCrosswalkBook.None, Chicago);

    private static InterfaceCrosswalkEntry Answer(string theirs, InterfaceCrosswalkDisposition disposition, string? ours = null) =>
        InterfaceCrosswalkEntry.Answered(Guid.NewGuid(), Agency, InterfaceCrosswalkOwnerKind.Connection, Connection,
            InterfaceMessageTypes.TestItemKinds.Key, theirs, disposition, ours, Guid.NewGuid(), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

    // ---- copy, combine, split, case and spacing, constant ----

    [Fact]
    public void Copy_trims_and_an_empty_or_missing_source_field_comes_out_empty()
    {
        var made = Run(Item(("ref", "  A-17  "), ("blank", "   ")), null,
            Line("reference", new InterfaceCopyChange("ref")), Line("title", new InterfaceCopyChange("blank")), Line("note", new InterfaceCopyChange("absent")));

        Assert.Equal(new InterfaceMappedValue("A-17", InterfaceValueState.Given), made.Values["reference"]);
        Assert.Equal(InterfaceMappedValue.Empty, made.Values["title"]);
        Assert.Equal(InterfaceMappedValue.Empty, made.Values["note"]);
        Assert.Empty(made.Problems);
    }

    [Fact]
    public void Text_longer_than_its_field_is_not_read_and_is_never_cut()
    {
        var made = Run(Item(("ref", new string('x', 41))), null, Line("reference", new InterfaceCopyChange("ref")));

        var problem = Assert.Single(made.Problems);
        Assert.Equal((InterfaceMappingProblemKind.ValueNotRead, "reference"), (problem.Kind, problem.Field));
        Assert.Equal("Reference: longer than 40 characters.", problem.Reason);
        Assert.Equal(InterfaceMappedValue.Empty, made.Values["reference"]);
    }

    [Fact]
    public void Combine_joins_the_fields_that_have_a_value_with_the_separator()
    {
        var made = Run(Item(("ref", "1"), ("first", "Main"), ("middle", ""), ("last", "St")), null,
            Line("reference", new InterfaceCopyChange("ref")),
            Line("title", new InterfaceCombineChange(["first", "middle", "last"], " / ")));

        Assert.Equal("Main / St", made.Values["title"].Value);
    }

    [Theory]
    [InlineData("A|B|C", "|", 2, null, null, "B")]
    [InlineData("A|B|C", "|", 4, null, null, "")]
    [InlineData("A| B |C", "|", 2, null, null, "B")]
    [InlineData("ABCDEF", null, null, 3, 2, "CD")]
    [InlineData("ABCDEF", null, null, 5, 10, "EF")]
    [InlineData("ABC", null, null, 4, 1, "")]
    [InlineData("", "|", 1, null, null, "")]
    public void Split_takes_a_part_or_characters_and_an_absent_part_is_empty(
        string value, string? separator, int? part, int? start, int? length, string expected) =>
        Assert.Equal(expected, InterfaceMappingRunner.Split(value, new InterfaceSplitChange("f", separator, part, start, length)));

    [Theory]
    [InlineData("  o'brien,   pat ", InterfaceLetterCase.Upper, true, true, "OBRIEN PAT")]
    [InlineData("MAIN   ST", InterfaceLetterCase.Title, true, false, "Main St")]
    [InlineData("Main St.", InterfaceLetterCase.Lower, false, true, "main st")]
    [InlineData(" As  Given ", InterfaceLetterCase.AsGiven, false, false, "As  Given")]
    public void Case_and_spacing_removes_punctuation_then_collapses_spaces_then_sets_the_case(
        string value, InterfaceLetterCase letterCase, bool collapse, bool punctuation, string expected) =>
        Assert.Equal(expected, InterfaceMappingRunner.Tidy(value, new InterfaceCaseAndSpacingChange("f", letterCase, collapse, punctuation)));

    [Fact]
    public void A_constant_fills_a_field_and_one_with_a_source_field_is_used_only_when_that_field_is_empty()
    {
        var lines = new[]
        {
            Line("reference", new InterfaceConstantChange("ref", "NONE")),
            Line("kind", new InterfaceConstantChange(null, "routine")),
        };

        Assert.Equal("A-1", Run(Item(("ref", "A-1")), null, lines).Values["reference"].Value);
        var filled = Run(Item(("ref", " ")), null, lines);
        Assert.Equal("NONE", filled.Values["reference"].Value);
        Assert.Equal("routine", filled.Values["kind"].Value);
    }

    // ---- numbers and units ----

    [Theory]
    [InlineData("510", 70)]
    [InlineData("600", 72)]
    [InlineData("5'10\"", 70)]
    [InlineData("5 ft 10 in", 70)]
    [InlineData("5-10", 70)]
    [InlineData("6'", 72)]
    [InlineData("6", 72)]
    [InlineData("5' 11''", 71)]
    public void Feet_and_inches_become_inches(string text, int inches) =>
        Assert.Equal(inches, InterfaceMappingRunner.Convert(text, InterfaceUnitConversion.FeetAndInchesToInches));

    [Theory]
    [InlineData("70")] // Two digits alone: feet and inches, or inches? Not read.
    [InlineData("512")] // Twelve inches is a foot.
    [InlineData("5'12\"")]
    [InlineData("tall")]
    [InlineData("-5'10\"")]
    [InlineData("")]
    [InlineData("\u0665'\u0661\u0660\"")] // Arabic-Indic digits: only 0 to 9 are digits here, so it is not read (and never thrown on).
    [InlineData("\uff15 ft \uff11\uff10 in")] // Full-width digits.
    public void A_height_that_could_be_read_two_ways_or_not_at_all_is_not_read(string text) =>
        Assert.Null(InterfaceMappingRunner.Convert(text, InterfaceUnitConversion.FeetAndInchesToInches));

    [Theory]
    [InlineData("178", InterfaceUnitConversion.CentimetersToInches, 70)] // 70.08
    [InlineData("177.8 cm", InterfaceUnitConversion.CentimetersToInches, 70)]
    [InlineData("1.27", InterfaceUnitConversion.CentimetersToInches, 1)] // exactly 0.5: half away from zero
    [InlineData("0", InterfaceUnitConversion.CentimetersToInches, 0)]
    [InlineData("80", InterfaceUnitConversion.KilogramsToPounds, 176)] // 176.37
    [InlineData("80.5kg", InterfaceUnitConversion.KilogramsToPounds, 177)] // 177.47
    public void Metric_measures_become_ours_rounded_half_away_from_zero(string text, InterfaceUnitConversion conversion, int expected) =>
        Assert.Equal(expected, InterfaceMappingRunner.Convert(text, conversion));

    [Theory]
    [InlineData("-3", InterfaceUnitConversion.CentimetersToInches)]
    [InlineData("1,78", InterfaceUnitConversion.CentimetersToInches)]
    [InlineData("1e3", InterfaceUnitConversion.KilogramsToPounds)]
    [InlineData("100001", InterfaceUnitConversion.KilogramsToPounds)]
    [InlineData("80 lb", InterfaceUnitConversion.KilogramsToPounds)]
    [InlineData("80", InterfaceUnitConversion.Unspecified)]
    public void A_measure_that_is_negative_or_not_plain_or_in_other_units_is_not_read(string text, InterfaceUnitConversion conversion) =>
        Assert.Null(InterfaceMappingRunner.Convert(text, conversion));

    [Fact]
    public void A_number_outside_its_fields_range_or_not_whole_is_not_read()
    {
        static string Of(InterfaceMappedItem made) => Assert.Single(made.Problems, p => p.Field == "length").Reason;
        var copy = Line("length", new InterfaceCopyChange("n"));
        Assert.Equal("1200", Run(Item(("n", "1200")), null, copy).Values["length"].Value);
        Assert.Equal("7", Run(Item(("n", "007")), null, copy).Values["length"].Value);

        Assert.Equal("Length (inches): a number outside 0 to 1200.", Of(Run(Item(("n", "1201")), null, copy)));
        Assert.Equal("Length (inches): a number outside 0 to 1200.", Of(Run(Item(("n", "-1")), null, copy)));
        Assert.Equal("Length (inches): not a whole number.", Of(Run(Item(("n", "12.5")), null, copy)));
        var units = Line("length", new InterfaceUnitsChange("n", InterfaceUnitConversion.CentimetersToInches));
        Assert.Equal("Length (inches): not a measure in the units chosen.", Of(Run(Item(("n", "tall")), null, units)));
        Assert.Equal("Length (inches): a number outside 0 to 1200.", Of(Run(Item(("n", "5000")), null, units)));
    }

    // ---- dates and times ----

    [Theory]
    [InlineData(InterfaceDatePattern.Iso8601, "2026-07-04T13:05", "2026-07-04T18:05:00Z")] // CDT, UTC-5
    [InlineData(InterfaceDatePattern.Iso8601, "2026-01-04 13:05:30", "2026-01-04T19:05:30Z")] // CST, UTC-6
    [InlineData(InterfaceDatePattern.Iso8601, "2026-07-04T13:05:00-07:00", "2026-07-04T20:05:00Z")] // its own offset kept
    [InlineData(InterfaceDatePattern.Iso8601, "2026-07-04T13:05:00Z", "2026-07-04T13:05:00Z")]
    [InlineData(InterfaceDatePattern.MonthDayYear24Hour, "7/4/2026 13:05", "2026-07-04T18:05:00Z")]
    [InlineData(InterfaceDatePattern.MonthDayYear12Hour, "7/4/2026 1:05 PM", "2026-07-04T18:05:00Z")]
    [InlineData(InterfaceDatePattern.MonthDayYear12Hour, "12/31/2026 11:59:59 PM", "2027-01-01T05:59:59Z")]
    [InlineData(InterfaceDatePattern.Compact, "202607041305", "2026-07-04T18:05:00Z")]
    [InlineData(InterfaceDatePattern.Compact, "20260704130530", "2026-07-04T18:05:30Z")]
    [InlineData(InterfaceDatePattern.UnixSeconds, "1783170300", "2026-07-04T13:05:00Z")]
    public void A_time_is_read_by_its_pattern_in_the_agencys_zone_unless_it_carries_its_own(InterfaceDatePattern pattern, string text, string utc)
    {
        var read = InterfaceMappingRunner.ReadInstant(text, pattern, Chicago);

        Assert.NotNull(read);
        Assert.Equal(DateTimeKind.Utc, read.Value.Kind);
        Assert.Equal(utc, read.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(InterfaceDatePattern.Iso8601, "07/04/2026 13:05")]
    [InlineData(InterfaceDatePattern.MonthDayYear24Hour, "2026-07-04T13:05")]
    [InlineData(InterfaceDatePattern.MonthDayYear24Hour, "13/4/2026 10:00")]
    [InlineData(InterfaceDatePattern.MonthDayYear12Hour, "7/4/2026 13:05 PM")]
    [InlineData(InterfaceDatePattern.Compact, "2026070413")]
    [InlineData(InterfaceDatePattern.Iso8601, "1899-12-30T12:00")]
    [InlineData(InterfaceDatePattern.Iso8601, "2201-01-01T00:00Z")]
    [InlineData(InterfaceDatePattern.UnixSeconds, "-1")]
    [InlineData(InterfaceDatePattern.UnixSeconds, "1783170300000")] // milliseconds: too long
    [InlineData(InterfaceDatePattern.UnixSeconds, "1430")] // a clock time, not 23 minutes after 1970 began
    [InlineData(InterfaceDatePattern.UnixSeconds, "20261221")] // a date
    [InlineData(InterfaceDatePattern.UnixSeconds, "12212026")]
    [InlineData(InterfaceDatePattern.Unspecified, "2026-07-04T13:05")]
    [InlineData(InterfaceDatePattern.Iso8601, "")]
    public void A_time_that_does_not_fit_its_pattern_or_its_years_is_not_read(InterfaceDatePattern pattern, string text) =>
        Assert.Null(InterfaceMappingRunner.ReadInstant(text, pattern, Chicago));

    [Fact]
    public void The_hour_repeated_when_daylight_saving_ends_is_read_as_the_first()
    {
        // 1 November 2026, 1:30 a.m. happens twice in Chicago: first in CDT (UTC-5), then in CST (UTC-6).
        var read = InterfaceMappingRunner.ToUtc(new DateTime(2026, 11, 1, 1, 30, 0), Chicago);
        Assert.Equal(new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc), read);
        Assert.Equal(DateTimeKind.Utc, read.Kind);
    }

    [Fact]
    public void A_time_in_the_hour_skipped_when_daylight_saving_starts_is_read_as_the_clock_after_it_moved()
    {
        // 8 March 2026, 2:30 a.m. never happens in Chicago: the clock went from 1:59:59 CST to 3:00 CDT. Read with the offset
        // before the change, it is 8:30 UTC, which is 3:30 a.m. CDT.
        var read = InterfaceMappingRunner.ToUtc(new DateTime(2026, 3, 8, 2, 30, 0), Chicago);
        Assert.Equal(new DateTime(2026, 3, 8, 8, 30, 0, DateTimeKind.Utc), read);
        Assert.Equal(new DateTime(2026, 3, 8, 3, 30, 0), TimeZoneInfo.ConvertTimeFromUtc(read, Chicago));
    }

    [Fact]
    public void Either_side_of_each_change_is_read_with_its_own_offset()
    {
        Assert.Equal(new DateTime(2026, 3, 8, 7, 59, 0, DateTimeKind.Utc), InterfaceMappingRunner.ToUtc(new DateTime(2026, 3, 8, 1, 59, 0), Chicago));
        Assert.Equal(new DateTime(2026, 3, 8, 8, 0, 0, DateTimeKind.Utc), InterfaceMappingRunner.ToUtc(new DateTime(2026, 3, 8, 3, 0, 0), Chicago));
        Assert.Equal(new DateTime(2026, 11, 1, 5, 59, 0, DateTimeKind.Utc), InterfaceMappingRunner.ToUtc(new DateTime(2026, 11, 1, 0, 59, 0), Chicago));
        Assert.Equal(new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc), InterfaceMappingRunner.ToUtc(new DateTime(2026, 11, 1, 2, 0, 0), Chicago));
    }

    [Fact]
    public void A_time_is_read_in_the_zone_the_change_names_and_otherwise_the_agencys_whatever_the_servers()
    {
        // The test host's own zone plays no part: the agency's (Chicago) is passed in, and a change may name another.
        var item = Item(("ref", "1"), ("when", "2026-07-04T13:05"));
        var agencys = Run(item, null, Line("reference", new InterfaceCopyChange("ref")),
            Line("occurred", new InterfaceDateTimeChange("when", InterfaceDatePattern.Iso8601, null)));
        var named = Run(item, null, Line("reference", new InterfaceCopyChange("ref")),
            Line("occurred", new InterfaceDateTimeChange("when", InterfaceDatePattern.Iso8601, "America/Los_Angeles")));

        Assert.Equal("2026-07-04T18:05:00Z", agencys.Values["occurred"].Value);
        Assert.Equal("2026-07-04T20:05:00Z", named.Values["occurred"].Value);
        Assert.Equal("Occurred: not a date and time in the pattern chosen, or out of range.",
            Assert.Single(Run(Item(("ref", "1"), ("when", "soon")), null, Line("reference", new InterfaceCopyChange("ref")),
                Line("occurred", new InterfaceDateTimeChange("when", InterfaceDatePattern.Iso8601, null))).Problems).Reason);
    }

    // ---- crosswalk ----

    [Fact]
    public void A_code_with_no_answer_or_none_yet_is_held_and_listed_and_never_becomes_other()
    {
        var lines = new[] { Line("reference", new InterfaceCopyChange("ref")), Line("kind", new InterfaceCrosswalkChange("type")) };
        var book = new InterfaceCrosswalkBook([
            InterfaceCrosswalkEntry.Unmatched(Guid.NewGuid(), Agency, InterfaceCrosswalkOwnerKind.Connection, Connection,
                InterfaceMessageTypes.TestItemKinds.Key, "PRI-2", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
        ]);

        foreach (var theirs in new[] { "PRI-9", "pri-2" })
        {
            var made = Run(Item(("ref", "1"), ("type", theirs)), book, lines);
            Assert.Equal(InterfaceMappedValue.Empty, made.Values["kind"]);
            Assert.Equal(InterfaceMappingProblemKind.UnmatchedCode, Assert.Single(made.Problems).Kind);
            Assert.Equal(new InterfaceUnmatchedValue("test-item-kind", theirs), Assert.Single(made.Unmatched));

            var verdict = InterfaceMappingRunner.Decide(Type, [made]);
            Assert.Equal(InterfaceHeldCause.UnmatchedCode, verdict.HeldCause);
            Assert.False(verdict.Skipped);
            Assert.DoesNotContain(theirs, verdict.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(theirs, verdict.Summary, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Each_answer_makes_its_own_value()
    {
        var lines = new[] { Line("reference", new InterfaceCopyChange("ref")), Line("kind", new InterfaceCrosswalkChange("type")) };
        var book = new InterfaceCrosswalkBook([
            Answer("P1", InterfaceCrosswalkDisposition.MapTo, "urgent"),
            Answer("UNK", InterfaceCrosswalkDisposition.Unknown),
            Answer("NR", InterfaceCrosswalkDisposition.NotRecorded),
            Answer("TEST", InterfaceCrosswalkDisposition.SkipMessage),
        ]);

        Assert.Equal(new InterfaceMappedValue("urgent", InterfaceValueState.Given) { TheirKey = "P1" }, Run(Item(("ref", "1"), ("type", " p1 ")), book, lines).Values["kind"]);
        Assert.Equal(new InterfaceMappedValue(null, InterfaceValueState.Unknown) { TheirKey = "UNK" }, Run(Item(("ref", "1"), ("type", "UNK")), book, lines).Values["kind"]);
        Assert.Equal(new InterfaceMappedValue(null, InterfaceValueState.NotRecorded) { TheirKey = "NR" }, Run(Item(("ref", "1"), ("type", "NR")), book, lines).Values["kind"]);
        var skipped = Run(Item(("ref", "1"), ("type", "test")), book, lines);
        Assert.True(skipped.Skipped);
        Assert.Empty(skipped.Problems);
        Assert.Equal(InterfaceMappedValue.Empty, Run(Item(("ref", "1"), ("type", "")), book, lines).Values["kind"]); // nothing to translate
    }

    [Fact]
    public void A_code_too_long_or_with_a_control_character_is_not_read_and_not_listed()
    {
        var lines = new[] { Line("reference", new InterfaceCopyChange("ref")), Line("kind", new InterfaceCrosswalkChange("type")) };

        foreach (var theirs in new[] { new string('A', 101), "A\u0001B" })
        {
            var made = Run(Item(("ref", "1"), ("type", theirs)), null, lines);
            Assert.Equal(InterfaceMappingProblemKind.ValueNotRead, Assert.Single(made.Problems).Kind);
            Assert.Empty(made.Unmatched);
        }
    }

    [Fact]
    public void A_code_copied_must_be_one_of_ours()
    {
        var copy = Line("kind", new InterfaceCopyChange("type"));
        Assert.Equal("urgent", Run(Item(("type", "URGENT")), null, copy).Values["kind"].Value);
        Assert.Equal("Kind: not one of our codes (use a crosswalk to translate the source's).",
            Assert.Single(Run(Item(("type", "other")), null, copy).Problems, p => p.Field == "kind").Reason);
    }

    // ---- what becomes of the message ----

    [Fact]
    public void A_message_is_held_for_the_first_cause_in_order_and_its_words_name_fields_never_values()
    {
        var lines = new[]
        {
            Line("reference", new InterfaceCopyChange("ref")),
            Line("kind", new InterfaceCrosswalkChange("type")),
            Line("length", new InterfaceCopyChange("n")),
        };
        var unmatched = Run(Item(("ref", "Quillfeather"), ("type", "X9"), ("n", "abc")), null, lines);
        var missing = Run(Item(("ref", ""), ("n", "abc")), null, lines);
        var notRead = Run(Item(("ref", "Quillfeather"), ("n", "abc")), null, lines);

        Assert.Equal(InterfaceHeldCause.UnmatchedCode, InterfaceMappingRunner.Decide(Type, [notRead, missing, unmatched]).HeldCause);
        var required = InterfaceMappingRunner.Decide(Type, [notRead, missing]);
        Assert.Equal(InterfaceHeldCause.RequiredFieldMissing, required.HeldCause);
        Assert.Equal("Reference is required and came out empty in 1 item.", required.Reason);
        Assert.Equal("2 items read; held for Reference.", required.Summary);
        var value = InterfaceMappingRunner.Decide(Type, [notRead]);
        Assert.Equal(InterfaceHeldCause.ValueNotRead, value.HeldCause);
        Assert.Equal("Length (inches): not a whole number.", value.Reason);
        foreach (var text in new[] { required.Reason, required.Summary, value.Reason, value.Summary })
            Assert.DoesNotContain("Quillfeather", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_every_item_of_which_was_skipped_is_skipped_and_one_with_some_left_is_mapped()
    {
        var lines = new[] { Line("reference", new InterfaceCopyChange("ref")), Line("kind", new InterfaceCrosswalkChange("type")) };
        var book = new InterfaceCrosswalkBook([Answer("TEST", InterfaceCrosswalkDisposition.SkipMessage), Answer("P1", InterfaceCrosswalkDisposition.MapTo, "urgent")]);
        var skip = Run(Item(("ref", "1"), ("type", "TEST")), book, lines);
        var keep = Run(Item(("ref", "2"), ("type", "P1")), book, lines);

        var skipped = InterfaceMappingRunner.Decide(Type, [skip, skip]);
        Assert.True(skipped.Skipped);
        Assert.Null(skipped.HeldCause);
        Assert.Equal("2 items read and skipped.", skipped.Summary);

        var mapped = InterfaceMappingRunner.Decide(Type, [skip, keep]);
        Assert.True(mapped.Mapped);
        Assert.Equal("1 of 2 items mapped: Reference, Kind.", mapped.Summary);
        Assert.Equal(InterfaceHeldCause.Unreadable, InterfaceMappingRunner.Decide(Type, []).HeldCause);
    }

    [Fact]
    public void A_skipped_item_holds_nothing_and_lists_nothing_whatever_else_it_lacks()
    {
        var lines = new[]
        {
            Line("reference", new InterfaceCopyChange("ref")),
            Line("kind", new InterfaceCrosswalkChange("type")),
            Line("length", new InterfaceUnitsChange("size", InterfaceUnitConversion.FeetAndInchesToInches)),
        };
        var book = new InterfaceCrosswalkBook([Answer("TEST", InterfaceCrosswalkDisposition.SkipMessage), Answer("P1", InterfaceCrosswalkDisposition.MapTo, "urgent")]);

        // No reference (required), a size not read, and a skip answer: the item is skipped, with no problem and nothing listed.
        var skip = Run(Item(("type", "TEST"), ("size", "tall")), book, lines);
        Assert.True(skip.Skipped);
        Assert.Empty(skip.Problems);
        Assert.Empty(skip.Unmatched);

        var keep = Run(Item(("ref", "2"), ("type", "P1")), book, lines);
        var verdict = InterfaceMappingRunner.Decide(Type, [skip, keep]);
        Assert.True(verdict.Mapped);
        Assert.Equal("1 of 2 items mapped: Reference, Kind.", verdict.Summary);

        // The kept item's own problem still holds the message.
        var held = InterfaceMappingRunner.Decide(Type, [skip, Run(Item(("type", "P1")), book, lines)]);
        Assert.Equal(InterfaceHeldCause.RequiredFieldMissing, held.HeldCause);
        Assert.Contains("in 1 item", held.Reason);
    }

    // ---- checking a mapping ----

    [Fact]
    public void A_mapping_is_checked_against_the_type_and_to_go_live_must_make_every_required_field()
    {
        Assert.Empty(InterfaceMappingRunner.Problems(Type, [Line("title", new InterfaceCopyChange("t"))], toGoLive: false));
        Assert.Equal(["Reference is required, and no line makes it"],
            InterfaceMappingRunner.Problems(Type, [Line("title", new InterfaceCopyChange("t"))], toGoLive: true));
        Assert.Equal(["Reference is required, and no line makes it", "it has no lines"], InterfaceMappingRunner.Problems(Type, [], toGoLive: true));

        var wrong = InterfaceMappingRunner.Problems(Type,
        [
            Line("nickname", new InterfaceCopyChange("a")),
            Line("occurred", new InterfaceCopyChange("a")),
            Line("title", new InterfaceDateTimeChange("a", InterfaceDatePattern.Iso8601, null)),
            Line("reference", new InterfaceCrosswalkChange("a")),
            Line("kind", new InterfaceConstantChange(null, "other")),
            Line("length", new InterfaceConstantChange(null, "5000")),
            Line("note", new InterfaceUnitsChange("a", InterfaceUnitConversion.CentimetersToInches)),
        ], toGoLive: false);
        Assert.Equal(
        [
            "nickname is not a field of Test item",
            "Occurred: a date and time is made by the date and time change",
            "Title: the date and time change makes a date and time field only",
            "Reference: a crosswalk makes a code field only",
            "Kind: the constant is not one of our codes",
            "Length (inches): the constant is not a whole number in the field's range",
            "Note: a unit change makes a number field only",
        ], wrong);
        Assert.Equal(["Occurred: this server does not know the time zone chosen"], InterfaceMappingRunner.Problems(Type,
            [Line("occurred", new InterfaceDateTimeChange("a", InterfaceDatePattern.Iso8601, "Mars/Olympus_Mons"))], toGoLive: false));
        Assert.Equal(["Occurred: this server does not know the time zone chosen"], InterfaceMappingRunner.Problems(Type,
            [Line("occurred", new InterfaceDateTimeChange("a", InterfaceDatePattern.Iso8601, "America"))], toGoLive: false)); // a folder, not a zone
    }

    [Fact]
    public void A_line_the_type_no_longer_takes_is_passed_over_when_run()
    {
        var made = Run(Item(("ref", "1"), ("a", "x")), null, Line("reference", new InterfaceCopyChange("ref")), Line("gone", new InterfaceCopyChange("a")),
            Line("occurred", new InterfaceCopyChange("a")));

        Assert.Empty(made.Problems);
        Assert.Equal(Type.Fields.Count, made.Values.Count);
    }

    [Fact]
    public void A_mapped_item_shows_no_value_when_printed()
    {
        var made = Run(Item(("ref", "Quillfeather")), null, Line("reference", new InterfaceCopyChange("ref")));
        Assert.DoesNotContain("Quillfeather", made.ToString(), StringComparison.Ordinal);
    }
}
