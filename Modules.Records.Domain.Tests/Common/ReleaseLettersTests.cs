using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// The letters to a requester (Documents/specs/3.4-letters-and-fees.md). The Texas statements follow Gov't Code 552.221,
/// 552.222 and 552.301 as read on 2026-12-27; the phrases are listed in <see cref="ReleaseLetters.TexasRequirements"/>, and a
/// change of a statement fails here until the provision is read again.
/// </summary>
public sealed class ReleaseLettersTests
{
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static readonly StateProfile Oklahoma = new("OK");

    /// <summary>Every fact a letter can carry, so every statement prints.</summary>
    private static readonly ReleaseLetterFacts Complete = new(
        new DateOnly(2026, 12, 18), new TimeOnly(14, 30), ReleaseLetters.InActiveUse, "OR2025-01234", true, true, "Which report do you mean?");

    private static string Body(string kind, StateProfile state, ReleaseLetterFacts facts, string? typed = null) =>
        string.Join('\n', ReleaseLetters.Statements(kind, state, facts, typed).Select(p => p.Text));

    [Fact]
    public void Every_texas_letter_holds_every_phrase_its_provision_requires()
    {
        Assert.Equal(ReleaseLetters.Kinds.Order(), ReleaseLetters.TexasRequirements.Select(r => r.Kind).Distinct().Order());
        Assert.All(ReleaseLetters.TexasRequirements, r => Assert.Contains(r.Phrase, Body(r.Kind, Texas, Complete)));
    }

    [Fact]
    public void A_required_statement_is_fixed_and_what_the_clerk_typed_never_replaces_one()
    {
        foreach (var kind in ReleaseLetters.Kinds)
        {
            var with = ReleaseLetters.Statements(kind, Texas, Complete, "A paragraph of the clerk's own.");
            var without = ReleaseLetters.Statements(kind, Texas, Complete, null);
            Assert.Equal(without.Where(p => p.Fixed), with.Where(p => p.Fixed));
            Assert.NotEmpty(with.Where(p => p.Fixed));
            // A clarification prints the question, not a second paragraph; the others print the paragraph, unfixed.
            var typed = Assert.Single(with, p => !p.Fixed);
            Assert.Equal(kind == ReleaseLetters.Clarification ? "Which report do you mean?" : "A paragraph of the clerk's own.", typed.Text);
        }
    }

    [Fact]
    public void A_texas_letter_writes_the_date_and_the_hour_and_cites_its_provision()
    {
        var body = Body(ReleaseLetters.MoreTime, Texas, Complete);
        Assert.Contains("will be available for inspection or duplication on December 18, 2026 at 2:30 PM.", body);
        Assert.Contains("(Government Code section 552.221(d))", body);
        Assert.Contains("in active use (Government Code section 552.221(c))", Body(ReleaseLetters.InUseOrStorage, Texas, Complete));
        Assert.Contains("in storage (Government Code section 552.221(c))",
            Body(ReleaseLetters.InUseOrStorage, Texas, Complete with { Unavailability = ReleaseLetters.InStorage }));
    }

    [Theory]
    [InlineData(ReleaseLetters.RulingNotice, "ruling,enclosure")]
    [InlineData(ReleaseLetters.MoreTime, "availableOn,availableAt")]
    [InlineData(ReleaseLetters.InUseOrStorage, "unavailability,availableOn,availableAt")]
    [InlineData(ReleaseLetters.NoRecords, "")]
    [InlineData(ReleaseLetters.PreviousDetermination, "determination")]
    [InlineData(ReleaseLetters.Clarification, "question")]
    public void A_texas_letter_names_each_fact_it_still_needs(string kind, string codes)
    {
        Assert.Equal(codes, string.Join(',', ReleaseLetters.Gaps(kind, Texas, new ReleaseLetterFacts()).Select(g => g.Code)));
        Assert.Empty(ReleaseLetters.Gaps(kind, Texas, Complete));
    }

    [Fact]
    public void Without_the_hour_a_texas_letter_does_not_print_half_a_promise()
    {
        var facts = Complete with { AvailableAt = null };
        Assert.DoesNotContain("will be available", Body(ReleaseLetters.MoreTime, Texas, facts));
        Assert.Equal(["availableAt"], ReleaseLetters.Gaps(ReleaseLetters.MoreTime, Texas, facts).Select(g => g.Code));
    }

    [Fact]
    public void Another_state_is_offered_no_texas_letter_and_no_texas_words()
    {
        Assert.Equal(
            [ReleaseLetters.Clarification, ReleaseLetters.MoreTime, ReleaseLetters.InUseOrStorage, ReleaseLetters.NoRecords],
            ReleaseLetters.KindsFor(Oklahoma));
        foreach (var kind in ReleaseLetters.Kinds)
        {
            Assert.Null(ReleaseLetters.Citation(kind, Oklahoma));
            var (opening, closing) = ReleaseLetters.Supplied(kind, Oklahoma);
            var text = string.Join('\n', opening, Body(kind, Oklahoma, Complete, "A paragraph."), closing);
            foreach (var texan in new[] { "Texas", "Government Code", "552", "Attorney General", "certifies", "public information" })
                Assert.DoesNotContain(texan, text, StringComparison.OrdinalIgnoreCase);
        }
        // No hour is required where no law on file asks for one, and the day prints without it.
        Assert.Empty(ReleaseLetters.Gaps(ReleaseLetters.MoreTime, Oklahoma, Complete with { AvailableAt = null }));
        Assert.Contains("The records will be available on December 18, 2026.",
            Body(ReleaseLetters.MoreTime, Oklahoma, Complete with { AvailableAt = null }));
    }

    [Fact]
    public void The_supplied_wording_makes_no_legal_statement_of_its_own()
    {
        // What the law requires is printed from Statements, where a test holds it to the provision; the supplied opening and
        // closing say only what the letter is about and where to answer.
        foreach (var state in new[] { Texas, Oklahoma })
            foreach (var kind in ReleaseLetters.KindsFor(state))
            {
                var (opening, closing) = ReleaseLetters.Supplied(kind, state);
                Assert.False(string.IsNullOrWhiteSpace(opening));
                Assert.False(string.IsNullOrWhiteSpace(closing));
                foreach (var legal in new[] { "Attorney General", "Government Code", "section", "withdrawn", "certif" })
                    Assert.DoesNotContain(legal, opening + closing, StringComparison.OrdinalIgnoreCase);
            }
    }

    [Fact]
    public void A_letter_is_quoted_by_its_requests_number_and_its_place()
    {
        Assert.Equal("R-2026-000012-L2", ReleaseLetters.FormatNumber("R-2026-000012", 2));
    }

    [Fact]
    public void A_sent_clarification_counts_toward_withdrawal_only_by_certified_mail_or_e_mail()
    {
        Assert.Equal(ReleaseRequests.CertifiedMailToRequester, ReleaseLetters.ClarificationMethod(ReleaseLetters.CertifiedMail));
        Assert.Equal(ReleaseRequests.EmailToRequester, ReleaseLetters.ClarificationMethod(ReleaseLetters.Email));
        foreach (var other in new[] { ReleaseLetters.FirstClassMail, ReleaseLetters.InPerson, ReleaseLetters.Fax })
            Assert.Equal(ReleaseRequests.OtherClarificationMethod, ReleaseLetters.ClarificationMethod(other));
    }

    [Fact]
    public void Only_a_texas_clarification_says_how_it_has_to_go_out_and_by_how_the_request_came()
    {
        Assert.Contains("by e-mail to the address it came from", ReleaseLetters.Delivery(ReleaseLetters.Clarification, Texas, ReleaseRequests.Email));
        foreach (var other in ReleaseRequests.ReceivedVia.Except([ReleaseRequests.Email]))
        {
            var delivery = ReleaseLetters.Delivery(ReleaseLetters.Clarification, Texas, other);
            Assert.StartsWith("Send this letter by certified mail", delivery);
            Assert.Contains("A request that gave a physical or mailing address is not withdrawn", delivery);
            Assert.DoesNotContain("e-mail", delivery);
        }
        Assert.Null(ReleaseLetters.Delivery(ReleaseLetters.Clarification, Oklahoma, ReleaseRequests.Email));
        Assert.All(ReleaseLetters.Kinds.Except([ReleaseLetters.Clarification]), k => Assert.Null(ReleaseLetters.Delivery(k, Texas, ReleaseRequests.Email)));
    }

    // ---- The agency's wording and the attorney's review ----

    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc);

    private static ReleaseLetterWording Wording(string kind = ReleaseLetters.NoRecords) =>
        ReleaseLetterWording.For(Guid.NewGuid(), Guid.NewGuid(), kind, User, Now);

    [Fact]
    public void The_agencys_wording_replaces_the_supplied_text_only_where_it_is_set()
    {
        var wording = Wording();
        var supplied = ReleaseLetters.Supplied(ReleaseLetters.NoRecords, Texas);
        Assert.Equal(supplied, ReleaseLetterWording.Effective(wording, ReleaseLetters.NoRecords, Texas));
        Assert.Equal(supplied, ReleaseLetterWording.Effective(null, ReleaseLetters.NoRecords, Texas));

        Assert.True(wording.SetText("  Thank you for writing.  ", " ", User, Now));
        Assert.Equal(("Thank you for writing.", supplied.Closing), ReleaseLetterWording.Effective(wording, ReleaseLetters.NoRecords, Texas));
        Assert.Null(wording.Closing);
        Assert.False(wording.SetText("Thank you for writing.", null, User, Now));
    }

    [Fact]
    public void A_review_is_of_the_exact_wording_and_ends_when_any_of_it_changes()
    {
        var wording = Wording();
        Assert.False(wording.IsReviewed(Texas));
        wording.MarkReviewed(Texas, Print(wording), User, Now);
        Assert.True(wording.IsReviewed(Texas));
        Assert.Equal((User, Now), (wording.ReviewedByUserId!.Value, wording.ReviewedAtUtc!.Value));

        // The same text again leaves the review; a change of the text ends it.
        wording.SetText(null, null, User, Now);
        Assert.True(wording.IsReviewed(Texas));
        wording.SetText(null, "Call us with any question.", User, Now);
        Assert.False(wording.IsReviewed(Texas));
        Assert.Null(wording.ReviewedByUserId);

        // A review made under one state's statements does not stand under another's.
        wording.MarkReviewed(Texas, Print(wording), User, Now);
        Assert.False(wording.IsReviewed(Oklahoma));
        wording.ClearReview(User, Now);
        Assert.False(wording.IsReviewed(Texas));
    }

    private static string Print(ReleaseLetterWording wording)
    {
        var (opening, closing) = ReleaseLetterWording.Effective(wording, wording.Kind, Texas);
        return ReleaseLetters.WordingFingerprint(wording.Kind, Texas, opening, closing);
    }

    [Fact]
    public void A_review_of_wording_that_was_changed_since_it_was_read_is_refused()
    {
        var wording = Wording();
        var read = Print(wording);
        wording.SetText("Another opening.", null, User, Now);

        Assert.Throws<RecordVersionConflictException>(() => wording.MarkReviewed(Texas, read, User, Now));
        Assert.False(wording.IsReviewed(Texas));
        Assert.Null(wording.ReviewedAtUtc);
        wording.MarkReviewed(Texas, Print(wording), User, Now);
        Assert.True(wording.IsReviewed(Texas));
    }

    [Fact]
    public void The_fingerprint_covers_the_opening_the_closing_the_kind_and_every_required_statement()
    {
        var print = ReleaseLetters.WordingFingerprint(ReleaseLetters.MoreTime, Texas, "Opening.", "Closing.");
        Assert.Equal(print, ReleaseLetters.WordingFingerprint(ReleaseLetters.MoreTime, Texas, " Opening. ", "Closing. "));
        Assert.NotEqual(print, ReleaseLetters.WordingFingerprint(ReleaseLetters.MoreTime, Texas, "Opening!", "Closing."));
        Assert.NotEqual(print, ReleaseLetters.WordingFingerprint(ReleaseLetters.MoreTime, Texas, "Opening.", "Closing!"));
        Assert.NotEqual(print, ReleaseLetters.WordingFingerprint(ReleaseLetters.InUseOrStorage, Texas, "Opening.", "Closing."));
        Assert.NotEqual(print, ReleaseLetters.WordingFingerprint(ReleaseLetters.MoreTime, Oklahoma, "Opening.", "Closing."));
    }
}
