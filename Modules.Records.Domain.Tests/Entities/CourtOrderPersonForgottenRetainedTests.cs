using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What was typed of a record that an order let the agency keep, once a later order has taken the person out of it (roadmap 1.20 PR 10c; specification 3.3, D16 and D28).</summary>
public class CourtOrderPersonForgottenRetainedTests
{
    private const string Authority = "Quillfeather was charged again on 14 March 2027.";
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Received = new(2026, 11, 16);
    private static readonly DateOnly ReviewOn = new(2028, 3, 9);

    /// <summary>An order to destroy, carried out, with a record that is kept closed.</summary>
    private static (CourtOrder Order, CourtOrderScopeLine Kept) Keeping()
    {
        var order = CourtOrder.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 7, CourtOrderKinds.FindAny(CourtOrderKinds.TexasExpunction)!,
            new CourtOrderDetails("County Court at Law No. 2", "EX-2026-114", "Example", Received.AddDays(-9), Received.AddDays(-2), "Marlowe Quillfeather",
                new DateOnly(1994, 5, 2), null, false),
            new CourtOrderReceipt(Received, CourtOrders.FromCourt, CourtOrders.CertifiedMail), null,
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, "CR-2025-00417", "Example Police Department", "TRN 9001")], 30, new DateOnly(2026, 11, 30), Clerk, Now);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 88, CourtOrders.Remove, null, null, null, Clerk, Now, instruction: "Adviser: go on.");
        var id = order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 4177, CourtOrders.Retain, null, "Quillfeather sued the city.", true, Clerk, Now, instruction: "Adviser: keep it.");
        order.SetRetainedLineTerms(id, "Until Quillfeather's lawsuit has ended.", ReviewOn, noReviewDate: false);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        order.CarryOut(order.ScopeVersion, new DateOnly(2026, 11, 30), order.ScopeLines.ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), WasRestricted: false)),
            filesToDelete: false, Supervisor, Now);
        return (order, order.ScopeLines.Single(l => l.Id == id));
    }

    private static void End(CourtOrder order)
    {
        foreach (var letter in order.LettersOwed)
            order.RecordLetter(letter, new DateOnly(2026, 11, 30), CourtOrders.CertifiedMail, new DateOnly(2026, 11, 30), 0, false, keepsCourtReference: false);
        order.Verify(0, false, CourtOrderReduction.Of(false), Supervisor, Now);
    }

    private static void TakeOut(CourtOrder order, CourtOrderScopeLine line) =>
        order.RecordsRemovedElsewhere([], false, Clerk, Now, [new CourtOrderPersonOut(line.Id, IsCertain: true)]);

    /// <summary>The record, its number, that it is closed and the day to look again stay; the words go.</summary>
    private static void SaysNothing(CourtOrderScopeLine kept)
    {
        Assert.Equal((null, null, null, null), (kept.Note, kept.Instruction, kept.LiftCondition, kept.PersonNameId));
        Assert.Equal((true, 4177L, ReviewOn), (kept.KeepsClosed, kept.RecordNumber!.Value, kept.ReviewOn!.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatWasTyped_Goes_OnceTheOrderKnowsNobody(bool endedFirst)
    {
        var (order, kept) = Keeping();
        if (endedFirst)
            End(order);
        Assert.NotNull(kept.Note);
        Assert.NotNull(kept.LiftCondition);

        TakeOut(order, kept);
        if (!endedFirst)
        {
            // The order still knows its person, for the letter it owes.
            Assert.Equal((false, true), (order.IsReduced, kept.Note is not null));
            End(order);
        }

        Assert.True(order.IsReduced);
        SaysNothing(kept);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatWasTypedForItsEnd_Stays_UntilThatIsConfirmed(bool confirmedFirst)
    {
        var (order, kept) = Keeping();
        End(order);
        order.AskRetainedLineEnd(kept.Id, CourtOrders.EndedAsLifted, Authority, Clerk, Now);
        if (confirmedFirst)
            order.ConfirmRetainedLineEnd(kept.Id, Supervisor, true, Guid.NewGuid(), Now);
        TakeOut(order, kept);
        Assert.Equal(confirmedFirst ? null : Authority, kept.EndAuthority);
        if (!confirmedFirst)
            order.ConfirmRetainedLineEnd(kept.Id, Supervisor, true, Guid.NewGuid(), Now);

        Assert.Equal((CourtOrders.EndedAsLifted, null, null, null), (kept.EndedAs, kept.EndAuthority, kept.LiftCondition, kept.Note));
        Assert.Null(order.Authority);
    }

    /// <summary>The words can say whose the record is where the register does not: somebody who may be asked reads them and says.</summary>
    [Fact]
    public void WhereItIsNotCertain_TheWordsStay_UntilSomebodyAnswers()
    {
        var (order, kept) = Keeping();
        End(order);
        Assert.True(kept.HasTypedRetention);
        order.RecordsRemovedElsewhere([], false, Clerk, Now, [new CourtOrderPersonOut(kept.Id, IsCertain: false)]);
        Assert.Equal((true, true), (kept.IsPersonInDoubt, kept.Note is not null));

        order.SettlePerson(kept.Id, stillOnRecord: false, false, Clerk, Now);
        SaysNothing(kept);
        Assert.False(kept.HasTypedRetention);
    }
}
