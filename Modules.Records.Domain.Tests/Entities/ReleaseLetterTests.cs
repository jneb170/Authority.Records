using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>One letter to a requester (Documents/specs/3.4-letters-and-fees.md): what it needs, the clock it is held to, and the address it shares with its request.</summary>
public sealed class ReleaseLetterTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static readonly DateTime Now = new(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>Friday 4 December 2026, two in the afternoon on the agency's clock.</summary>
    private static readonly DateTime LocalNow = new(2026, 12, 4, 14, 0, 0);
    private static readonly DateOnly Today = DateOnly.FromDateTime(LocalNow);

    private static readonly ReleaseDeadlinePolicy Policy = new(Texas, new PublicRecordsCalendar(Texas), 10, ReleaseRequests.BusinessDays);

    private static ReleaseRequest Request(string? organization = "The Daily Example", string? contact = "PO Box 12\nAlder, TX 75000") =>
        ReleaseRequest.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 12, new ReleaseRequester("A. Requester", organization, contact, ReleaseRequests.Media),
            new ReleaseReceipt(Now, new DateOnly(2026, 11, 25), ReleaseRequests.Mail, null), "Offense report 26-000123", [], null, Policy, Today, Clerk, Now);

    private static ReleaseLetter Letter(ReleaseRequest request, string kind, ReleaseLetterEdit? edit = null)
    {
        var letter = ReleaseLetter.Start(request, 1, kind, Texas, Clerk, Now);
        if (edit is not null)
            letter.Edit(request, edit, Today, Now);
        return letter;
    }

    private static ReleaseLetterEdit Edit(
        string? address = null, string? body = null, DateOnly? on = null, TimeOnly? at = null, string? determination = null) =>
        new("A. Requester", address, null, body, on, at, null, determination, false, Clerk);

    private static void MakeFinal(ReleaseRequest request, ReleaseLetter letter, DateTime? localNow = null) =>
        letter.MakeFinal(request, Texas, new ReleaseLetterFinal("Opening.", "Closing.", "Dana Signwell", "Records", Today, Guid.NewGuid(), "P-2026-000001", new string('a', 64)),
            localNow ?? LocalNow, Clerk, Now);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void A_promised_day_and_hour_are_still_to_come_when_the_letter_is_made_final()
    {
        var request = Request();
        ReleaseLetter At(DateOnly day, TimeOnly hour) => Letter(request, ReleaseLetters.MoreTime, Edit(on: day, at: hour));

        Assert.Equal("release.letter.date", Code(() => MakeFinal(request, At(Today.AddDays(-1), new TimeOnly(15, 0)))));
        Assert.Equal("release.letter.date", Code(() => MakeFinal(request, At(Today, new TimeOnly(13, 59)))));
        MakeFinal(request, At(Today, new TimeOnly(14, 0)));
        MakeFinal(request, At(Today.AddDays(1), new TimeOnly(8, 0)));
    }

    [Fact]
    public void A_second_clarification_is_not_made_final_while_the_first_waits_for_its_answer()
    {
        var request = Request();
        var first = Letter(request, ReleaseLetters.Clarification, Edit(body: "Which night do you mean?"));
        var second = Letter(request, ReleaseLetters.Clarification, Edit(body: "Which street do you mean?"));
        MakeFinal(request, first);
        // Two may be written while neither was sent: only one can wait for an answer.
        Assert.Empty(second.Gaps(request, Texas));
        first.MarkSent(request, Policy, Today, ReleaseLetters.CertifiedMail, "7019 0000 0000 0000 0001", Today, Clerk, Now);

        Assert.Equal(["pending"], second.Gaps(request, Texas).Select(g => g.Code));
        Assert.Equal("release.letter.incomplete", Code(() => MakeFinal(request, second)));
        // Another kind of letter does not wait for it.
        Assert.Empty(Letter(request, ReleaseLetters.NoRecords).Gaps(request, Texas));

        request.RecordClarificationAnswered(Today, false, null, Policy, Today, Clerk, Now);
        MakeFinal(request, second);
    }

    [Fact]
    public void Two_clarifications_made_final_before_either_went_out_are_marked_sent_one_answer_apart()
    {
        var request = Request();
        var first = Letter(request, ReleaseLetters.Clarification, Edit(body: "Which night do you mean?"));
        var second = Letter(request, ReleaseLetters.Clarification, Edit(body: "Which street do you mean?"));
        var other = Letter(request, ReleaseLetters.NoRecords);
        foreach (var letter in new[] { first, second, other })
        {
            MakeFinal(request, letter);
            Assert.Null(letter.WhyNotSent(request, Texas));
        }
        void Send(ReleaseLetter letter) => letter.MarkSent(request, Policy, Today, ReleaseLetters.Email, null, Today, Clerk, Now);
        Send(first);

        // What the page says and what the step refuses are one rule. Another kind of letter does not wait.
        Assert.Equal("release.clarification.pending", second.WhyNotSent(request, Texas)?.Code);
        Assert.Equal("release.clarification.pending", Code(() => Send(second)));
        Assert.Null(other.WhyNotSent(request, Texas));

        request.RecordClarificationAnswered(Today, false, null, Policy, Today, Clerk, Now);
        Assert.Null(second.WhyNotSent(request, Texas));
        Send(second);
        Assert.True(second.IsSent);
    }

    [Theory]
    [InlineData("OR2025-01234")]
    [InlineData("OR2025-01234.")]
    [InlineData(" OR2025-01234. ")]
    public void A_determination_typed_with_its_full_stop_ends_the_sentence_once(string typed)
    {
        var request = Request();
        var letter = Letter(request, ReleaseLetters.PreviousDetermination, Edit(determination: typed));
        Assert.Contains(ReleaseLetters.Statements(letter.Kind, Texas, letter.FactsWith(request), null),
            p => p.Text == "The previous determination this office is relying on is: OR2025-01234.");
        MakeFinal(request, letter);
        letter.MarkSent(request, Policy, Today, ReleaseLetters.FirstClassMail, null, Today, Clerk, Now);
        Assert.StartsWith("OR2025-01234. Letter R-2026-000012-L1", Assert.Single(request.Entries).Note);
    }

    [Fact]
    public void A_determination_of_nothing_but_a_full_stop_names_none()
    {
        var request = Request();
        Assert.Equal(["determination"], Letter(request, ReleaseLetters.PreviousDetermination, Edit(determination: " . ")).Gaps(request, Texas).Select(g => g.Code));
    }

    [Fact]
    public void The_address_goes_to_the_request_without_the_organization_it_already_has()
    {
        var request = Request();
        var first = Letter(request, ReleaseLetters.NoRecords);
        Assert.Equal("The Daily Example\nPO Box 12\nAlder, TX 75000", first.Address);
        Assert.Equal("PO Box 12\nAlder, TX 75000", first.AddressAsContact(request));

        // Saved, the next letter starts with the same address, not the organization twice; and so does one after a contact that already leads with it.
        request.CorrectRequesterContact(first.AddressAsContact(request), Clerk, Now);
        Assert.Equal(first.Address, Letter(request, ReleaseLetters.NoRecords).Address);
        request.CorrectRequesterContact("the daily example\nSuite 4", Clerk, Now);
        Assert.Equal("the daily example\nSuite 4", Letter(request, ReleaseLetters.NoRecords).Address);

        // An address without the organization is the contact as it is; the organization alone is no address.
        Assert.Equal("Suite 9", Letter(request, ReleaseLetters.NoRecords, Edit(address: "Suite 9")).AddressAsContact(request));
        Assert.Null(Letter(request, ReleaseLetters.NoRecords, Edit(address: "The Daily Example")).AddressAsContact(request));
        var alone = Request(organization: null);
        Assert.Equal("PO Box 12\nAlder, TX 75000", Letter(alone, ReleaseLetters.NoRecords).AddressAsContact(alone));
    }
}
