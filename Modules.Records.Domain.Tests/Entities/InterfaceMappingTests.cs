using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A mapping version and a crosswalk entry of the interface engine (roadmap 1G.0 PR 4, D2, D9, D35, D37): a draft changes
/// until it goes live, then never; the second person; versions kept, never deleted; every change from the fixed list
/// checked in itself and kept as data (no formula); a crosswalk's answers by its owner's kind, matched by trimmed upper case.
/// </summary>
public sealed class InterfaceMappingTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private static readonly InterfaceMappingLine[] EveryChange =
    [
        new("reference", new InterfaceCopyChange("ref")),
        new("title", new InterfaceCombineChange(["first", "last"], " ")),
        new("a", new InterfaceSplitChange("whole", "|", 2, null, null)),
        new("b", new InterfaceSplitChange("whole", null, null, 3, 4)),
        new("occurred", new InterfaceDateTimeChange("when", InterfaceDatePattern.MonthDayYear12Hour, "America/Chicago")),
        new("length", new InterfaceUnitsChange("height", InterfaceUnitConversion.FeetAndInchesToInches)),
        new("note", new InterfaceCaseAndSpacingChange("note", InterfaceLetterCase.Title, true, false)),
        new("c", new InterfaceConstantChange(null, "routine")),
        new("kind", new InterfaceCrosswalkChange("type")),
    ];

    private static InterfaceMapping Draft(int number = 1, IReadOnlyList<InterfaceMappingLine>? lines = null, int? copiedFrom = null) =>
        InterfaceMapping.Draft(Jurisdiction, Agency, Connection, "test-item", 1, number, lines ?? [], copiedFrom, Editor, Now);

    [Fact]
    public void Every_change_is_kept_as_data_and_read_back_the_same()
    {
        var mapping = Draft(lines: EveryChange);

        Assert.Equal(EveryChange.Length, mapping.Lines.Count);
        foreach (var (kept, given) in mapping.Lines.Zip(EveryChange))
        {
            Assert.Equal(given.To, kept.To);
            Assert.Equal(given.Change.GetType(), kept.Change.GetType());
        }
        Assert.Equal(EveryChange.Select(l => l.Change.Reads()), mapping.Lines.Select(l => l.Change.Reads()));
        Assert.Equal(new InterfaceSplitChange("whole", null, null, 3, 4), mapping.Lines[3].Change);
        Assert.Equal(new InterfaceDateTimeChange("when", InterfaceDatePattern.MonthDayYear12Hour, "America/Chicago"), mapping.Lines[4].Change);
        Assert.Contains("\"change\":\"crosswalk\"", mapping.LinesJson, StringComparison.Ordinal);
    }

    [Fact]
    public void A_draft_changes_until_it_goes_live_and_then_never()
    {
        var mapping = Draft();
        mapping.SaveLines([new("reference", new InterfaceCopyChange("ref"))], Other, Now.AddMinutes(1));
        Assert.Equal((1L, Other, Now.AddMinutes(1)), (mapping.Revision, mapping.LastEditedByUserId, mapping.LastEditedUtc));

        mapping.PutLive(secondPersonRequired: false, Other, Now.AddMinutes(2));
        Assert.Equal(InterfaceMappingStatus.Live, mapping.Status);
        Assert.Equal((Other, (DateTime?)Now.AddMinutes(2)), (mapping.WentLiveByUserId, mapping.WentLiveUtc));

        Assert.Equal("interface.mapping.not-draft",
            Assert.Throws<DomainException>(() => mapping.SaveLines([], Other, Now)).Code);
        Assert.Equal("interface.mapping.not-draft",
            Assert.Throws<DomainException>(() => mapping.PutLive(false, Other, Now)).Code);
        Assert.Equal("interface.mapping.not-draft", Assert.Throws<DomainException>(() => mapping.Discard(Now)).Code);

        mapping.Supersede(Now.AddMinutes(3));
        Assert.Equal((InterfaceMappingStatus.Earlier, (DateTime?)Now.AddMinutes(3)), (mapping.Status, mapping.EndedUtc));
        Assert.Throws<InvalidOperationException>(() => mapping.Supersede(Now));
    }

    [Fact]
    public void With_a_second_person_required_the_last_editor_cannot_put_it_live()
    {
        var mapping = Draft();

        Assert.Equal("interface.second-person", Assert.Throws<DomainException>(() => mapping.PutLive(true, Editor, Now)).Code);
        Assert.Equal(InterfaceMappingStatus.Draft, mapping.Status);
        mapping.PutLive(true, Other, Now);
        Assert.Equal(InterfaceMappingStatus.Live, mapping.Status);
    }

    [Fact]
    public void A_mapping_is_never_deleted_and_a_discarded_draft_is_kept()
    {
        var mapping = Draft();
        Assert.Equal("interface.mapping.never-deleted", Assert.Throws<DomainException>(() => mapping.SoftDelete(Editor)).Code);

        mapping.Discard(Now);
        Assert.Equal((InterfaceMappingStatus.Discarded, (DateTime?)Now), (mapping.Status, mapping.EndedUtc));
        Assert.Equal("interface.mapping.not-draft", Assert.Throws<DomainException>(() => mapping.PutLive(false, Other, Now)).Code);
    }

    [Fact]
    public void A_copy_follows_the_version_it_copies()
    {
        Assert.Equal(1, Draft(number: 3, copiedFrom: 1).CopiedFromNumber);
        Assert.Throws<ArgumentException>(() => Draft(number: 2, copiedFrom: 2));
        Assert.Throws<ArgumentException>(() => Draft(number: 0));
        Assert.Throws<ArgumentException>(() => InterfaceMapping.Draft(Jurisdiction, Agency, Guid.Empty, "test-item", 1, 1, [], null, Editor, Now));
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_line_that_is_incomplete_or_out_of_bounds_is_refused_in_plain_words(InterfaceMappingLine line, string problem)
    {
        Assert.Equal([problem], InterfaceMapping.Problems([line]));
        var refusal = Assert.Throws<DomainException>(() => Draft(lines: [line]));
        Assert.Equal("interface.mapping.lines", refusal.Code);
    }

    public static TheoryData<InterfaceMappingLine, string> Refused() => new()
    {
        { new("reference", new InterfaceCopyChange(" ")), "line 1: name the source's field" },
        { new("reference", new InterfaceCopyChange(new string('x', 201))), "line 1: the source's field has a name over 200 characters" },
        { new("reference", new InterfaceCopyChange("a\nb")), "line 1: the source's field has a name holding a control character" },
        { new("", new InterfaceCopyChange("a")), "line 1 names no field of ours or no change" },
        { new("title", new InterfaceCombineChange(["a"], " ")), "line 1: combine 2 to 10 of the source's fields" },
        { new("title", new InterfaceCombineChange([.. Enumerable.Range(1, 11).Select(i => $"f{i}")], " ")), "line 1: combine 2 to 10 of the source's fields" },
        { new("title", new InterfaceCombineChange(["a", "b"], new string('-', 11))), "line 1: the separator is at most 10 characters, none of them a control character" },
        { new("a", new InterfaceSplitChange("f", "|", null, 1, 2)), "line 1: split either by a separator and a part, or by a start and a length" },
        { new("a", new InterfaceSplitChange("f", null, null, null, null)), "line 1: split either by a separator and a part, or by a start and a length" },
        { new("a", new InterfaceSplitChange("f", "|", 0, null, null)), "line 1: the part is 1 to 1000" },
        { new("a", new InterfaceSplitChange("f", "", 1, null, null)), "line 1: the separator is 1 to 10 characters, none of them a control character" },
        { new("a", new InterfaceSplitChange("f", null, null, 0, 2)), "line 1: the start and the length are 1 to 1000" },
        { new("a", new InterfaceSplitChange("f", null, null, 1, 1001)), "line 1: the start and the length are 1 to 1000" },
        { new("occurred", new InterfaceDateTimeChange("f", InterfaceDatePattern.Unspecified, null)), "line 1: choose the pattern the source writes its dates in" },
        { new("occurred", new InterfaceDateTimeChange("f", (InterfaceDatePattern)99, null)), "line 1: choose the pattern the source writes its dates in" },
        { new("occurred", new InterfaceDateTimeChange("f", InterfaceDatePattern.Iso8601, "")), "line 1: choose a time zone by its name" },
        { new("length", new InterfaceUnitsChange("f", InterfaceUnitConversion.Unspecified)), "line 1: choose the units to change from" },
        { new("note", new InterfaceCaseAndSpacingChange("f", InterfaceLetterCase.AsGiven, false, false)), "line 1: choose a case, collapsing spaces or taking out punctuation" },
        { new("note", new InterfaceConstantChange(null, " ")), "line 1: the constant is 1 to 500 characters, none of them a control character" },
        { new("note", new InterfaceConstantChange(null, new string('x', 501))), "line 1: the constant is 1 to 500 characters, none of them a control character" },
    };

    [Fact]
    public void One_field_of_ours_is_made_by_one_line_and_a_mapping_has_at_most_a_hundred()
    {
        Assert.Equal(["more than one line makes title"], InterfaceMapping.Problems(
            [new("title", new InterfaceCopyChange("a")), new("title", new InterfaceCopyChange("b"))]));
        var many = Enumerable.Range(1, InterfaceMapping.MaxLines + 1).Select(i => new InterfaceMappingLine($"f{i}", new InterfaceCopyChange("a"))).ToList();
        Assert.Equal(["it has more than 100 lines"], InterfaceMapping.Problems(many));
    }

    [Fact]
    public void A_crosswalk_value_is_matched_trimmed_in_upper_case_and_a_code_is_at_most_a_hundred_characters()
    {
        Assert.Equal("PRI-2", InterfaceCrosswalkEntry.MatchKeyOf("  pri-2 "));
        Assert.Null(InterfaceCrosswalkEntry.MatchKeyOf("   "));
        Assert.Null(InterfaceCrosswalkEntry.MatchKeyOf(new string('A', 101)));
        Assert.Null(InterfaceCrosswalkEntry.MatchKeyOf("A\tB"));
        Assert.Equal("interface.crosswalk.their-value", Assert.Throws<DomainException>(() => Entry(" ")).Code);
    }

    private static InterfaceCrosswalkEntry Entry(string theirs, InterfaceCrosswalkOwnerKind owner = InterfaceCrosswalkOwnerKind.Connection) =>
        InterfaceCrosswalkEntry.Unmatched(Jurisdiction, Agency, owner, Connection, "test-item-kind", theirs, Now);

    [Fact]
    public void A_value_with_no_answer_counts_the_messages_it_holds_until_it_is_answered()
    {
        var entry = Entry(" p1 ");
        Assert.Equal(("p1", "P1", InterfaceCrosswalkDisposition.NoneYet, 1, (DateTime?)Now), (entry.TheirValue, entry.MatchKey, entry.Disposition, entry.TimesHeld, entry.FirstHeldUtc));
        entry.Held(Now.AddHours(1));
        Assert.Equal((2, (DateTime?)Now, (DateTime?)Now.AddHours(1)), (entry.TimesHeld, entry.FirstHeldUtc, entry.LastHeldUtc));

        entry.Held(Now, repeat: true); // One received earlier: neither counted nor the last.
        Assert.Equal((2, (DateTime?)Now.AddHours(1)), (entry.TimesHeld, entry.LastHeldUtc));

        entry.Answer(InterfaceCrosswalkDisposition.MapTo, " urgent ", Editor, Now.AddHours(2));
        Assert.Equal(("urgent", Editor, (DateTime?)Now.AddHours(2)), (entry.OurValue, entry.AnsweredByUserId, entry.AnsweredUtc));
        Assert.Throws<InvalidOperationException>(() => entry.Held(Now));

        entry.Answer(InterfaceCrosswalkDisposition.NoneYet, null, Editor, Now.AddHours(3)); // back on the unmatched list
        Assert.Null(entry.OurValue);
        entry.Held(Now.AddHours(4));
    }

    [Fact]
    public void An_answer_is_one_its_owners_kind_allows_and_only_map_to_names_a_value_of_ours()
    {
        var connection = Entry("A");
        Assert.Equal("interface.crosswalk.disposition",
            Assert.Throws<DomainException>(() => connection.Answer(InterfaceCrosswalkDisposition.RejectRow, null, Editor, Now)).Code);
        Assert.Equal("interface.crosswalk.our-value",
            Assert.Throws<DomainException>(() => connection.Answer(InterfaceCrosswalkDisposition.MapTo, " ", Editor, Now)).Code);
        Assert.Equal("interface.crosswalk.our-value",
            Assert.Throws<DomainException>(() => connection.Answer(InterfaceCrosswalkDisposition.Unknown, "routine", Editor, Now)).Code);
        Assert.Equal("interface.crosswalk.disposition",
            Assert.Throws<DomainException>(() => connection.Answer((InterfaceCrosswalkDisposition)99, null, Editor, Now)).Code);

        var project = Entry("A", InterfaceCrosswalkOwnerKind.ImportProject);
        project.Answer(InterfaceCrosswalkDisposition.RejectRow, null, Editor, Now);
        Assert.Equal("interface.crosswalk.disposition",
            Assert.Throws<DomainException>(() => project.Answer(InterfaceCrosswalkDisposition.SkipMessage, null, Editor, Now)).Code);

        Assert.DoesNotContain(InterfaceCrosswalkDisposition.RejectRow, InterfaceCrosswalkDispositions.For(InterfaceCrosswalkOwnerKind.Connection));
        Assert.Empty(InterfaceCrosswalkDispositions.For(InterfaceCrosswalkOwnerKind.Unspecified));
        Assert.Equal("interface.crosswalk.never-deleted", Assert.Throws<DomainException>(() => connection.SoftDelete(Editor)).Code);
    }

    [Fact]
    public void A_skipped_message_ends_with_its_outcome_and_the_version_that_skipped_it()
    {
        var message = InterfaceMessage.Receive(Jurisdiction, Agency, Connection, "test-item", 1, false, Now, "F-1", new string('a', 64), null, Editor);
        Assert.True(message.Claim(Now, 10));

        message.Skip("A crosswalk answer said to skip it.", "1 item read and skipped.", 3, Now);

        Assert.Equal((InterfaceMessageOutcome.Skipped, InterfaceHeldCause.None), (message.Outcome, message.HeldCause));
        var attempt = Assert.Single(message.AttemptHistory);
        Assert.Equal((InterfaceAttemptResult.Skipped, (int?)3), (attempt.Result, attempt.MappingVersion));
    }
}
