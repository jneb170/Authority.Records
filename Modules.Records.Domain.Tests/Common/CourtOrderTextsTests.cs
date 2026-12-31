using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>What a person decided about a text of a record that stays, and how it is taken out (roadmap 1.20 PR 5a, D23).</summary>
public sealed class CourtOrderTextsTests
{
    private const string Text = "Marlowe Quillfeather ran. Marlowe was found.";

    private static CourtOrderTextSpan[] Spans(params (int Start, int Length)[] spans) => [.. spans.Select(s => new CourtOrderTextSpan(s.Start, s.Length))];

    private static string Refused(Action act)
    {
        var refused = Assert.Throws<DomainException>(act);
        Assert.Equal(CourtOrderTexts.InvalidCode, refused.Code);
        return refused.Message;
    }

    [Fact]
    public void What_is_marked_is_replaced_and_nothing_else_changes() =>
        Assert.Equal("[redacted] ran. [redacted] was found.", CourtOrderTexts.Apply(Text, CourtOrderTexts.Normalize(Text, Spans((26, 7), (0, 20)))));

    [Theory]
    [InlineData("8:12,0:9", "0:20")] // overlapping
    [InlineData("0:7,7:13", "0:20")] // touching
    [InlineData("0:20,8:3", "0:20")] // one inside the other
    [InlineData("0:20,0:20", "0:20")] // the same twice
    [InlineData("26:7,0:20", "0:20,26:7")]
    public void Marks_are_put_in_order_and_joined(string marked, string stored)
    {
        var spans = marked.Split(',').Select(s => s.Split(':')).Select(s => new CourtOrderTextSpan(int.Parse(s[0]), int.Parse(s[1]))).ToList();
        Assert.Equal(stored, CourtOrderTexts.Write(CourtOrderTexts.Normalize(Text, spans)));
    }

    [Theory]
    [InlineData(-1, 3)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 45)]
    [InlineData(44, 1)]
    [InlineData(40, 5)]
    [InlineData(10, int.MaxValue)]
    public void A_mark_outside_the_text_is_refused(int start, int length)
    {
        Assert.Equal(44, Text.Length);
        Assert.Contains("not inside the text", Refused(() => CourtOrderTexts.Normalize(Text, Spans((start, length)))), StringComparison.Ordinal);
    }

    [Fact]
    public void No_mark_and_too_many_are_refused()
    {
        Refused(() => CourtOrderTexts.Normalize(Text, []));
        Refused(() => CourtOrderTexts.Normalize(new string('a', 3000), Enumerable.Range(0, CourtOrderTexts.MaxSpans + 1).Select(i => new CourtOrderTextSpan(i * 2, 1)).ToList()));
        Assert.Equal(CourtOrderTexts.MaxSpans, CourtOrderTexts.Normalize(
            new string('a', 3000), Enumerable.Range(0, CourtOrderTexts.MaxSpans).Select(i => new CourtOrderTextSpan(i * 2, 1)).ToList()).Count);
    }

    /// <summary>A character outside the first plane is two units long: half of one is no text any more.</summary>
    [Fact]
    public void A_mark_never_cuts_a_character_in_two()
    {
        const string text = "a😀b😀c";
        Assert.Equal("1:2", CourtOrderTexts.Write(CourtOrderTexts.Normalize(text, Spans((2, 1)))));
        Assert.Equal("0:3", CourtOrderTexts.Write(CourtOrderTexts.Normalize(text, Spans((0, 2)))));
        Assert.Equal("a[redacted]c", CourtOrderTexts.Apply(text, CourtOrderTexts.Normalize(text, Spans((2, 3)))));
    }

    /// <summary>The digest decides first; this is what keeps a wrong text from being cut wherever it happens to be long enough.</summary>
    [Fact]
    public void Marks_that_do_not_fit_a_text_take_nothing_out()
    {
        Assert.Null(CourtOrderTexts.Apply("short", Spans((0, 20))));
        Assert.Null(CourtOrderTexts.Apply(Text, Spans((10, 5), (12, 2))));
        Assert.Equal(Text, CourtOrderTexts.Apply(Text, []));
    }

    [Theory]
    [InlineData("4")]
    [InlineData("4:")]
    [InlineData(":4")]
    [InlineData("4:0")]
    [InlineData("-4:2")]
    [InlineData("4:2,")]
    [InlineData("4:2,5:3")] // overlapping: Write never does
    [InlineData("9:2,1:3")]
    [InlineData("2147483647:2")]
    [InlineData("a:b")]
    public void Spans_nobody_wrote_are_not_read(string stored) => Assert.Null(CourtOrderTexts.Read(stored));

    [Fact]
    public void Spans_are_read_as_they_were_written()
    {
        Assert.Equal([], CourtOrderTexts.Read(string.Empty)!);
        Assert.Equal(Spans((0, 20), (26, 7)), CourtOrderTexts.Read("0:20,26:7"));
    }

    [Fact]
    public void A_redaction_longer_than_the_field_is_refused()
    {
        Refused(() => CourtOrderTexts.EnsureStorable("Mo ran", "[redacted] ran", 13));
        CourtOrderTexts.EnsureStorable("Mo ran", "[redacted] ran", 14);
        CourtOrderTexts.EnsureStorable("Mo ran", "[redacted] ran", null);
    }

    /// <summary>A call's remarks and what a sender's message changed are kept as JSON: nothing could open them again after a cut through it.</summary>
    [Fact]
    public void A_field_kept_as_json_stays_json()
    {
        const string json = """{"remarks":"Marlowe ran"}""";
        var inside = CourtOrderTexts.Apply(json, Spans((12, 7)))!;
        Assert.Equal("""{"remarks":"[redacted] ran"}""", inside);
        CourtOrderTexts.EnsureStorable(json, inside, null);
        Refused(() => CourtOrderTexts.EnsureStorable(json, CourtOrderTexts.Apply(json, Spans((10, 9)))!, null));
        // Prose that only looks like it is prose.
        CourtOrderTexts.EnsureStorable("[sic] Marlowe ran", "[sic] [redacted] ran", null);
    }

    [Fact]
    public void A_decision_holds_for_the_text_and_the_scope_it_was_made_about_and_no_other()
    {
        var (order, row, scope) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var review = new CourtOrderTextReview(order, Guid.NewGuid(), "Narratives", row, "Content");
        Assert.Equal(CourtOrderTextReview.IdOf(order, "Narratives", row, "Content"), review.Id);
        Assert.NotEqual(CourtOrderTextReview.IdOf(order, "Narratives", row, "Title"), review.Id);
        Assert.NotEqual(CourtOrderTextReview.IdOf(Guid.NewGuid(), "Narratives", row, "Content"), review.Id);

        var digest = CourtOrderTexts.Digest(Text);
        review.Decide(review.LineId, CourtOrderTexts.Redact, digest, Spans((0, 20)), scope, Guid.NewGuid(), DateTime.UtcNow);
        Assert.True(review.Answers(scope, digest));
        Assert.False(review.Answers(scope, CourtOrderTexts.Digest(Text + " ")));
        Assert.False(review.Answers(Guid.NewGuid(), digest));
        var first = review.Version;
        Assert.DoesNotContain("Marlowe", string.Join(' ', typeof(CourtOrderTextReview).GetProperties().Select(p => p.GetValue(review))), StringComparison.Ordinal);

        // Decided again, the other way.
        review.Decide(review.LineId, CourtOrderTexts.NoReference, digest, [], scope, Guid.NewGuid(), DateTime.UtcNow);
        Assert.NotEqual(first, review.Version);
        Assert.Equal((CourtOrderTexts.NoReference, string.Empty), (review.Decision, review.Spans));
    }

    [Fact]
    public void A_decision_that_says_two_things_is_refused()
    {
        var review = new CourtOrderTextReview(Guid.NewGuid(), Guid.NewGuid(), "Incidents", Guid.NewGuid(), "Description");
        void Decide(string decision, CourtOrderTextSpan[] spans) => review.Decide(review.LineId, decision, CourtOrderTexts.Digest(Text), spans, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
        Refused(() => Decide(CourtOrderTexts.Redact, []));
        Refused(() => Decide(CourtOrderTexts.NoReference, Spans((0, 2))));
        Refused(() => Decide(CourtOrderTexts.DeleteRequest, Spans((0, 2))));
        Refused(() => Decide("Keep", []));
    }

    [Fact]
    public void What_a_copy_for_an_inspector_prints_is_said_in_answers_that_change_no_record()
    {
        Assert.Equal([CourtOrderTexts.PrintWhole, CourtOrderTexts.PrintMarked, CourtOrderTexts.PrintNone], CourtOrderTexts.InspectionDecisions);
        // What carries an order out reads the others, and none of these may ever be taken for one.
        Assert.Empty(CourtOrderTexts.InspectionDecisions.Intersect(CourtOrderTexts.Decisions));
        Assert.All(CourtOrderTexts.InspectionDecisions, d => Assert.False(CourtOrderTexts.AnswersBesideSeal(d)));
        Assert.Equal([CourtOrderTexts.Redact, CourtOrderTexts.PrintMarked],
            CourtOrderTexts.Decisions.Concat(CourtOrderTexts.InspectionDecisions).Where(CourtOrderTexts.TakesMarks));

        var review = new CourtOrderTextReview(Guid.NewGuid(), Guid.NewGuid(), "Incidents", Guid.NewGuid(), "Description");
        void Decide(string decision, CourtOrderTextSpan[] spans) => review.Decide(review.LineId, decision, CourtOrderTexts.Digest(Text), spans, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
        Refused(() => Decide(CourtOrderTexts.PrintMarked, []));
        Refused(() => Decide(CourtOrderTexts.PrintWhole, Spans((0, 2))));
        Refused(() => Decide(CourtOrderTexts.PrintNone, Spans((0, 2))));
        Decide(CourtOrderTexts.PrintMarked, Spans((0, 2)));
        Assert.Equal((CourtOrderTexts.PrintMarked, CourtOrderTexts.Write(Spans((0, 2)))), (review.Decision, review.Spans));
        Decide(CourtOrderTexts.PrintWhole, []);
        Assert.Equal((CourtOrderTexts.PrintWhole, string.Empty), (review.Decision, review.Spans));
    }

    [Fact]
    public void Beside_a_seal_a_text_is_read_or_left_and_an_answer_carried_to_a_scope_its_own_review_opened_stands()
    {
        // Nothing that changes a text is said beside a seal (amendment B8), and a record still to join the order does not let it be carried out.
        Assert.Equal([CourtOrderTexts.NoReference, CourtOrderTexts.JoinScope, CourtOrderTexts.LeftAsItIs], CourtOrderTexts.DecisionsBesideSeal);
        Assert.All(CourtOrderTexts.DecisionsBesideSeal, d => Assert.Contains(d, CourtOrderTexts.Decisions));
        Assert.True(CourtOrderTexts.AnswersBesideSeal(CourtOrderTexts.NoReference));
        Assert.True(CourtOrderTexts.AnswersBesideSeal(CourtOrderTexts.LeftAsItIs));
        Assert.All(new[] { CourtOrderTexts.JoinScope, CourtOrderTexts.Redact, CourtOrderTexts.DeleteRequest, CourtOrderTexts.KeepFile, CourtOrderTexts.DeleteFile },
            d => Assert.False(CourtOrderTexts.AnswersBesideSeal(d)));

        var (order, shown, opened, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var digest = CourtOrderTexts.Digest(Text);
        CourtOrderTextReview Decided(string decision, Guid scope)
        {
            var review = new CourtOrderTextReview(order, Guid.NewGuid(), "Incidents", Guid.NewGuid(), "Description");
            review.Decide(review.LineId, decision, digest, [], scope, Guid.NewGuid(), new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc));
            return review;
        }

        // Left as it is against the scope that was shown: it stands against the scope the same review opened, and its version does not move.
        var left = Decided(CourtOrderTexts.LeftAsItIs, shown);
        var version = left.Version;
        left.CarryTo(shown, opened);
        Assert.True(left.Answers(opened, digest));
        Assert.False(left.Answers(shown, digest));
        Assert.Equal(version, left.Version);

        // Not one made against another scope, and not the decision that put a record on the order.
        var older = Decided(CourtOrderTexts.NoReference, other);
        older.CarryTo(shown, opened);
        Assert.False(older.Answers(opened, digest));
        var joined = Decided(CourtOrderTexts.JoinScope, shown);
        joined.CarryTo(shown, opened);
        Assert.False(joined.Answers(opened, digest));
    }
}
