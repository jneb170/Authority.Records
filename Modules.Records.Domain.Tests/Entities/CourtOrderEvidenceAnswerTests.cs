using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What an order says of evidence and whether that is done, kept on it with who answered and when (roadmap 1.20 PR 10e).</summary>
public class CourtOrderEvidenceAnswerTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Now.AddHours(3);
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static CourtOrderDetails Details() =>
        new("County Court at Law No. 2", "CR-2025-00417", "Travis", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 20), "Marlowe Quillfeather", new DateOnly(1990, 4, 12), null, false);

    private static CourtOrderReceipt Receipt() => new(new DateOnly(2026, 11, 16), CourtOrders.FromCourt, CourtOrders.SecureEmail);

    private static CourtOrder Log(string kind = CourtOrderKinds.TexasExpunction, bool noticeOnly = false, CourtOrderDetails? details = null) =>
        CourtOrder.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 7, CourtOrderKinds.FindAny(kind)!, details ?? Details(), noticeOnly ? null : Receipt(),
            noticeOnly ? new DateOnly(2026, 12, 20) : null,
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, "CR-2025-00417", "Example Police Department", null)], 30, Today, Clerk, Now);

    private static CourtOrder Answered(string answer = CourtOrders.EvidenceToDo, string kind = CourtOrderKinds.TexasExpunction)
    {
        var order = Log(kind);
        order.AnswerEvidence(answer, Clerk, Now);
        order.ClearDomainEvents();
        return order;
    }

    private static (string? Answer, Guid? By, DateTime? At) AnswerOf(CourtOrder order) => (order.EvidenceAnswer, order.EvidenceAnsweredByUserId, order.EvidenceAnsweredAtUtc);

    private static readonly (string?, Guid?, DateTime?) None = (null, null, null);

    private static readonly Guid Left = Guid.NewGuid();
    private static readonly Guid Another = Guid.NewGuid();

    private static Guid Confirm(CourtOrder order)
    {
        var line = order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);
        return line;
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasExpunction)]
    [InlineData(CourtOrderKinds.TexasExpunctionIdentity)]
    public void An_order_that_takes_something_away_is_asked_from_the_day_it_is_received(string kind)
    {
        var notice = Log(kind, noticeOnly: true);
        Assert.False(notice.AsksOfEvidence);
        Assert.Equal("court-order.status", Assert.Throws<DomainException>(() => notice.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now)).Code);
        Assert.Equal(None, AnswerOf(notice));

        notice.ReceiveOrder(Receipt(), 30, Today, Clerk, Now);
        Assert.True(notice.AsksOfEvidence);
        Assert.Equal(None, AnswerOf(notice));
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasNondisclosure)]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing)]
    public void An_order_that_takes_nothing_away_is_not_asked(string kind)
    {
        var order = Log(kind);
        var version = order.ContentVersion;

        Assert.False(order.AsksOfEvidence);
        Assert.Equal("court-order.kind", Assert.Throws<DomainException>(() => order.AnswerEvidence(CourtOrders.EvidenceNotDirected, Clerk, Now)).Code);
        Assert.Equal((None, version), (AnswerOf(order), order.ContentVersion));
    }

    [Fact]
    public void The_last_answer_stands_with_who_gave_it_and_when_and_the_confirmed_scope_stays_confirmed()
    {
        var order = Log();
        Confirm(order);
        order.ClearDomainEvents();
        var (version, scope) = (order.ContentVersion, order.ScopeVersion);

        order.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now);
        Assert.Equal((CourtOrders.EvidenceToDo, Clerk, Now), AnswerOf(order));
        Assert.Equal((CourtOrders.Confirmed, scope), (order.Status, order.ScopeVersion));
        Assert.NotEqual(version, order.ContentVersion); // somebody who was shown the order before is told that it changed
        Assert.Equal("what it says of evidence answered", Assert.Single(order.DomainEvents.OfType<CourtOrderChangedDomainEvent>()).What); // and not what was answered

        // That it is done is somebody's word, and the order says whose and since when.
        order.AnswerEvidence(CourtOrders.EvidenceDone, Supervisor, Later);
        Assert.Equal((CourtOrders.EvidenceDone, Supervisor, Later), AnswerOf(order));
    }

    [Theory]
    [InlineData("")]
    [InlineData("done")]
    [InlineData("Yes")]
    public void Only_one_of_the_four_answers_is_kept(string answer)
    {
        var order = Log();

        Assert.Equal(CourtOrders.EvidenceAnswerCode, Assert.Throws<DomainException>(() => order.AnswerEvidence(answer, Clerk, Now)).Code);

        Assert.Equal(None, AnswerOf(order));
    }

    /// <summary>
    /// An item that another order says to return or destroy may go although this one covers it too, once somebody has read this one and it leaves the item: never while nobody has answered,
    /// and never one that it says to keep or that nobody spoke of (1.11, D28).
    /// </summary>
    [Theory]
    [InlineData(null, false, false)]
    [InlineData(CourtOrders.EvidenceNotDirected, true, true)] // it says nothing of any evidence
    [InlineData(CourtOrders.EvidenceToKeep, true, false)]
    [InlineData(CourtOrders.EvidenceToDo, true, false)]
    [InlineData(CourtOrders.EvidenceDone, true, false)]
    public void An_order_leaves_an_item_to_another_order_only_where_its_answer_does(string? answer, bool leavesTheOneNamed, bool leavesEveryOther)
    {
        var order = Log();
        if (answer is not null)
            order.AnswerEvidence(answer, Clerk, Now, [Left]);

        Assert.Equal((leavesTheOneNamed, leavesEveryOther), (order.LeavesEvidence(Left), order.LeavesEvidence(Another)));

        if (answer is null or CourtOrders.EvidenceNotDirected)
            return;
        order.AnswerEvidence(answer, Clerk, Later); // the same again, and this time it leaves none
        Assert.False(order.LeavesEvidence(Left));
        order.AnswerEvidence(answer, Clerk, Later, [Another, Left, Another]);
        Assert.Equal(new[] { Left, Another }.Order(), CourtOrder.LeftItems(order.EvidenceLeftItemIds));
    }

    /// <summary>What is read of it after the order has ended is nothing: it holds no evidence any more.</summary>
    [Fact]
    public void An_order_that_has_ended_keeps_no_item_it_left()
    {
        var order = Log();
        order.AnswerEvidence(CourtOrders.EvidenceToKeep, Clerk, Now, [Left]);
        order.ProposeClose(CourtOrders.Withdrawn, "The court set it aside.", Clerk, Now, undecidedCandidates: 0);
        if (order.IsOpen)
            order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);

        Assert.Equal((CourtOrders.Withdrawn, null), (order.Status, order.EvidenceLeftItemIds));
    }

    [Fact]
    public void An_answer_takes_back_a_close_that_waits_for_a_second_person()
    {
        var order = Log();
        order.ProposeClose(CourtOrders.NoRecords, "Searched by name and date of birth.", Clerk, Now, undecidedCandidates: 0);
        Assert.NotNull(order.ProposedOutcome);

        order.AnswerEvidence(CourtOrders.EvidenceToDo, Supervisor, Later);

        Assert.Null(order.ProposedOutcome);
    }

    public static TheoryData<string> Corrections => [.. Corrected.Keys];

    private static readonly Dictionary<string, CourtOrderDetails> Corrected = new()
    {
        ["court"] = Details() with { Court = "District Court 147" },
        ["cause number"] = Details() with { CauseNumber = "CR-2025-00418" },
        ["county"] = Details() with { County = "Hays" },
        ["day it was signed"] = Details() with { SignedOn = new DateOnly(2026, 11, 3) },
        ["person"] = Details() with { SubjectName = "Marlow Quillfeather" },
        ["date of birth"] = Details() with { SubjectDateOfBirth = new DateOnly(1990, 4, 13) },
        ["return only"] = Details() with { ReturnOnly = true },
    };

    [Theory]
    [MemberData(nameof(Corrections))]
    public void What_was_answered_of_a_paper_that_was_read_wrong_is_asked_again(string corrected)
    {
        var order = Answered();
        order.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now, [Left]);

        order.Update(Corrected[corrected], null, Today);

        Assert.Equal(None, AnswerOf(order));
        Assert.False(order.LeavesEvidence(Left)); // until somebody has read it again
        Assert.True(order.AsksOfEvidence);
    }

    [Fact]
    public void The_law_a_generic_order_cites_is_part_of_what_it_says()
    {
        var details = Details() with { Authority = "22 O.S. sec. 18" };
        var order = Log(CourtOrderKinds.GenericRemove, details: details);
        order.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now);

        order.Update(details with { Authority = "22 O.S. sec. 19" }, null, Today);

        Assert.Equal(None, AnswerOf(order));
    }

    /// <summary>None of it is what the paper says, so nobody is asked twice.</summary>
    [Fact]
    public void Dates_matters_holds_and_the_scope_leave_the_answer()
    {
        var order = Answered();
        order.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now, [Left]);

        order.Update(Details(), null, Today); // saved again as it was
        order.Update(Details() with { FinalOn = new DateOnly(2026, 11, 25) }, new DateOnly(2027, 2, 1), Today);
        order.CorrectReceipt(Receipt() with { ReceivedOn = new DateOnly(2026, 11, 17) }, 30, Today);
        order.SetDueOn(new DateOnly(2026, 12, 1), "Sooner.");
        order.AddMatter(new CourtOrderMatterDetails("Trespass", null, null, null, null, null), Today);
        order.RemoveMatter(order.Matters[0].Id);
        order.Hold(CourtOrders.AppealPending, null, Clerk, Now);
        order.ReleaseHold();
        Confirm(order);
        order.ReopenScope();

        Assert.Equal((CourtOrders.EvidenceToDo, Clerk, Now), AnswerOf(order));
        Assert.True(order.LeavesEvidence(Left));
    }

    /// <summary>The order arrives once more after nobody could tell who it was about: it is another paper.</summary>
    [Fact]
    public void A_corrected_order_that_arrives_is_asked_about_again()
    {
        var order = Answered();
        order.ProposeClose(CourtOrders.CannotIdentify, "No record has that name.", Clerk, Now, undecidedCandidates: 0);
        if (order.Status != CourtOrders.CannotIdentify)
            order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);
        Assert.Equal((CourtOrders.CannotIdentify, (CourtOrders.EvidenceToDo, Clerk, Now)), (order.Status, AnswerOf(order)));
        Assert.Equal("court-order.status", Assert.Throws<DomainException>(() => order.AnswerEvidence(CourtOrders.EvidenceNotDirected, Clerk, Later)).Code);

        order.ReceiveOrder(Receipt(), 30, Today, Clerk, Later);

        Assert.Equal((CourtOrders.Received, None), (order.Status, AnswerOf(order)));
    }

    [Fact]
    public void Nobody_changes_it_once_the_order_is_carried_out_and_it_stays_on_the_order()
    {
        var order = Answered(CourtOrders.EvidenceDone);
        var line = Confirm(order);
        order.CarryOut(order.ScopeVersion, Today, new Dictionary<Guid, CourtOrderLineRemoval> { [line] = new(Guid.NewGuid(), false) }, filesToDelete: false, Supervisor, Later);

        Assert.Equal("court-order.status", Assert.Throws<DomainException>(() => order.AnswerEvidence(CourtOrders.EvidenceToDo, Supervisor, Later)).Code);
        Assert.Equal((CourtOrders.EvidenceDone, Clerk, Now), AnswerOf(order));
    }

    /// <summary>The order goes on holding the evidence of a report that stays until it is verified, so what it leaves is still asked.</summary>
    [Fact]
    public void What_an_order_leaves_to_another_stands_while_it_is_carried_out_and_not_verified()
    {
        var order = Log();
        order.AnswerEvidence(CourtOrders.EvidenceToKeep, Clerk, Now, [Left]);
        var line = Confirm(order);
        order.CarryOut(order.ScopeVersion, Today, new Dictionary<Guid, CourtOrderLineRemoval> { [line] = new(Guid.NewGuid(), false) }, filesToDelete: false, Supervisor, Later);

        Assert.Equal((CourtOrders.CarriedOut, true, false), (order.Status, order.LeavesEvidence(Left), order.LeavesEvidence(Another)));
    }
}
