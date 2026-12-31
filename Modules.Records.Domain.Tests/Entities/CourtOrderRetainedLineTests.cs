using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>A record retained and closed inside an order to destroy, and the end of its line (roadmap 1.20 PR 7b-3; D16, B3, B6).</summary>
public class CourtOrderRetainedLineTests
{
    private const string Clause = "Paragraph 6: the agency may retain the arrest record until the limitations period ends.";
    private const string Condition = "The person is again arrested or charged for the same transaction.";
    private const string Charged = "Charged again on 3 March 2027 under cause 27-0312.";

    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Custodian = Guid.NewGuid();
    private static readonly Guid SecondCustodian = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static readonly DateOnly ReviewOn = new(2028, 3, 9);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    /// <summary>An expunction with one arrest removed and one retained and closed; the scope is open.</summary>
    private static (CourtOrder Order, Guid Retained) Open(bool closed = true)
    {
        var order = CourtOrder.Log(Jurisdiction, Agency, 2026, 14, CourtOrderKinds.FindAny(CourtOrderKinds.TexasExpunction)!,
            new CourtOrderDetails("County Court", "EX-1", "Example", Today.AddDays(-40), Today.AddDays(-5), "Jane Q. Example", null, null, false),
            new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
            [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, Today, Clerk, Now);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now, instruction: "Adviser: go on.");
        var retained = order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 42, CourtOrders.Retain, null, Clause, closed, Clerk, Now, instruction: "Adviser: go on.");
        return (order, retained);
    }

    /// <summary>The same, carried out: the retained record is sealed, and its line kept a name's FBI number.</summary>
    private static (CourtOrder Order, CourtOrderScopeLine Retained, Guid Name) CarriedOut()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, noReviewDate: false);
        var name = Guid.NewGuid();
        order.DecideNameFields(retained, [new CourtOrderNameFieldChoice(name, CourtOrders.NameFbiNumber, new string('a', CourtOrders.DigestLength), Clear: true)]);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        order.CarryOut(order.ScopeVersion, Today, order.ScopeLines.ToDictionary(l => l.Id, l => l.Id == retained
                ? new CourtOrderLineRemoval(Guid.NewGuid(), false, WasSealed: true, [new CourtOrderClearedNameField(name, CourtOrders.NameFbiNumber, "730114KB6")])
                : new CourtOrderLineRemoval(Guid.NewGuid(), false)),
            filesToDelete: false, Custodian, Now);
        return (order, order.ScopeLines.Single(l => l.Id == retained), name);
    }

    [Fact]
    public void Terms_AreSaidOnlyOfARecordRetainedAndClosed()
    {
        var (order, retained) = Open();
        var removed = order.ScopeLines.Single(l => l.Id != retained).Id;
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineTerms(removed, Condition, ReviewOn, false)));

        var (inUse, kept) = Open(closed: false);
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => inUse.SetRetainedLineTerms(kept, Condition, ReviewOn, false)));
        Assert.False(inUse.HasClosedRetainedLine);
        Assert.True(order.HasClosedRetainedLine);
    }

    [Fact]
    public void Terms_NeedWhatLiftsIt_AndADayOrThatThereIsNone_NotBoth()
    {
        var (order, retained) = Open();
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineTerms(retained, "  ", ReviewOn, false)));
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineTerms(retained, new string('x', CourtOrders.LiftConditionMaxLength + 1), ReviewOn, false)));
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineTerms(retained, Condition, null, false)));
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineTerms(retained, Condition, ReviewOn, true)));

        order.SetRetainedLineTerms(retained, Condition, null, noReviewDate: true);
        var line = order.ScopeLines.Single(l => l.Id == retained);
        Assert.Equal((Condition, null, true), (line.LiftCondition, line.ReviewOn, line.NoReviewDate));
    }

    [Fact]
    public void Terms_AreMissingUntilSaid()
    {
        var (order, retained) = Open();
        Assert.Equal(CourtOrders.RetainedLineCode, Code(order.EnsureRetainedTermsSaid));
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        order.EnsureRetainedTermsSaid();

        var (inUse, _) = Open(closed: false);
        inUse.EnsureRetainedTermsSaid();
    }

    [Fact]
    public void Terms_AreAskedAtCarryOutToo_OfAnOrderConfirmedWithoutThem()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        order.EnsureReadyToCarryOut(Today);

        // As the image before the terms confirmed one.
        var line = order.ScopeLines.Single(l => l.Id == retained);
        typeof(CourtOrderScopeLine).GetProperty(nameof(CourtOrderScopeLine.LiftCondition))!.SetValue(line, null);

        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.EnsureReadyToCarryOut(Today)));
    }

    [Fact]
    public void Terms_ArePartOfTheScope_ADeclaredScopeIsOpenAgain_AndTheSameTermsChangeNothing()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        order.DeclareScopeComplete(Clerk, Now, 0);
        var version = order.ScopeVersion;

        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        Assert.Equal((CourtOrders.Scoped, version), (order.Status, order.ScopeVersion));

        order.SetRetainedLineTerms(retained, Condition, ReviewOn.AddDays(30), false);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.NotEqual(version, order.ScopeVersion);
    }

    [Fact]
    public void Terms_GoWhenTheLineIsNoLongerRetainedAndClosed()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        order.DecideNameFields(retained, [new CourtOrderNameFieldChoice(Guid.NewGuid(), CourtOrders.NameFbiNumber, new string('a', CourtOrders.DigestLength), Clear: true)]);

        order.ChangeScopeLine(retained, CourtOrders.Retain, null, Clause, retainClosed: false, instruction: "Adviser: go on.");

        var line = order.ScopeLines.Single(l => l.Id == retained);
        Assert.Equal((null, null, false), (line.LiftCondition, line.ReviewOn, line.NoReviewDate));
        Assert.Empty(line.NameFields);
        Assert.False(line.Seals);
    }

    [Fact]
    public void NameFields_AreDecidedOnARecordRetainedAndClosed_NotOnOneKeptInOrdinaryUse()
    {
        var choice = new CourtOrderNameFieldChoice(Guid.NewGuid(), CourtOrders.NameFbiNumber, new string('a', CourtOrders.DigestLength), Clear: true);
        var (order, retained) = Open();
        order.DecideNameFields(retained, [choice]);
        Assert.Single(order.ScopeLines.Single(l => l.Id == retained).NameFields);

        var (inUse, kept) = Open(closed: false);
        Assert.Equal(CourtOrders.NameFieldsCode, Code(() => inUse.DecideNameFields(kept, [choice])));
    }

    [Fact]
    public void CarryOut_NeedsTheJournalEntryOfARecordRetainedAndClosed_AndTheLineSaysItSealed()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, false);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        var removedOnly = order.ScopeLines.Where(l => l.Id != retained).ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false));
        Assert.Throws<InvalidOperationException>(() => order.CarryOut(order.ScopeVersion, Today, removedOnly, false, Custodian, Now));

        var (done, line, name) = CarriedOut();
        Assert.True(line.WasSealed);
        Assert.True(line.KeepsClosed);
        Assert.Equal((name, "730114KB6"), (line.NameFields.Single().NameId, line.NameFields.Single().Kept));
        Assert.Equal(CourtOrders.CarriedOut, done.Status);
    }

    [Fact]
    public void CarryOut_ARecordKeptInOrdinaryUseNeedsNoEntry()
    {
        var (order, retained) = Open(closed: false);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        order.CarryOut(order.ScopeVersion, Today,
            order.ScopeLines.Where(l => l.Id != retained).ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false)), false, Custodian, Now);
        Assert.False(order.ScopeLines.Single(l => l.Id == retained).KeepsClosed);
    }

    [Fact]
    public void Review_IsSetOnlyOnceTheOrderWasCarriedOut_AndRaisesNoScopeChange()
    {
        var (open, waiting) = Open();
        Assert.Equal("court-order.status", Code(() => open.SetRetainedLineReview(waiting, ReviewOn, false)));

        var (order, line, _) = CarriedOut();
        var scope = order.ScopeVersion;
        order.ClearDomainEvents();
        order.SetRetainedLineReview(line.Id, null, noReviewDate: true);
        Assert.Equal((null, true, scope), (line.ReviewOn, line.NoReviewDate, order.ScopeVersion));
        Assert.IsType<CourtOrderChangedDomainEvent>(Assert.Single(order.DomainEvents));

        order.ClearDomainEvents();
        order.SetRetainedLineReview(line.Id, null, noReviewDate: true);
        Assert.Empty(order.DomainEvents);
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.SetRetainedLineReview(line.Id, null, false)));
    }

    [Fact]
    public void End_IsAskedOnlyOfARecordRetainedAndClosedThatWasCarriedOut()
    {
        var (open, waiting) = Open();
        Assert.Equal("court-order.status", Code(() => open.AskRetainedLineEnd(waiting, CourtOrders.EndedAsLifted, Charged, Custodian, Now)));

        var (order, line, _) = CarriedOut();
        var removed = order.ScopeLines.Single(l => l.Id != line.Id).Id;
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.AskRetainedLineEnd(removed, CourtOrders.EndedAsLifted, Charged, Custodian, Now)));
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.AskRetainedLineEnd(line.Id, "Forgotten", Charged, Custodian, Now)));
        Assert.Equal(CourtOrders.RetainedLineAuthorityCode, Code(() => order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, " ", Custodian, Now)));
        Assert.Equal(CourtOrders.RetainedLineAuthorityCode,
            Code(() => order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, new string('x', CourtOrders.LiftAuthorityMaxLength + 1), Custodian, Now)));
    }

    [Fact]
    public void End_AsRemovedIsAnOrderOfItsOwn_AndTheRecordStaysClosed()
    {
        var (order, line, _) = CarriedOut();
        var refused = Assert.Throws<DomainException>(() => order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsRemoved, Charged, Custodian, Now));
        Assert.Equal(CourtOrders.RetainedLineCode, refused.Code);
        Assert.StartsWith("Log an order to destroy the record from this line.", refused.Message);
        Assert.True(line.KeepsClosed);
        Assert.Null(line.EndAskedAs);
    }

    private static CourtOrder Later(Guid? ofLine, string kind = CourtOrderKinds.TexasExpunction) =>
        CourtOrder.Log(Jurisdiction, Agency, 2028, 3, CourtOrderKinds.FindAny(kind)!,
            new CourtOrderDetails("County Court", "EX-2", "Example", Today.AddDays(-40), Today.AddDays(-5), "Jane Q. Example", null, null, false),
            new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail), null, [], 30, Today, Custodian, Now, ofRetainedLineId: ofLine);

    [Fact]
    public void Log_OfARetainedLine_IsOnlyOfAnOrderThatDestroysRecords_AndIsSaidForGood()
    {
        var line = Guid.NewGuid();
        var order = Later(line);
        Assert.Equal(line, order.OfRetainedLineId);
        Assert.Null(Later(null).OfRetainedLineId);
        Assert.Throws<ArgumentException>(() => Later(Guid.Empty));
        Assert.Equal("court-order.kind", Code(() => Later(line, CourtOrderKinds.GenericSeal)));

        order.ProposeClose(CourtOrders.Withdrawn, "Logged by mistake.", Custodian, Now, undecidedCandidates: 0);
        order.ConfirmClose(CourtOrders.Withdrawn, SecondCustodian, anotherUserRequired: true, Now, undecidedCandidates: 0);
        Assert.Equal((CourtOrders.Withdrawn, line), (order.Status, order.OfRetainedLineId));
    }

    [Fact]
    public void Removal_IsOfALineThatKeepsItsRecordClosed_AndWhoseEndNobodyAskedFor()
    {
        var (order, line, _) = CarriedOut();
        order.EnsureRetainedLineCanBeRemoved(line.Id);
        var removed = order.ScopeLines.Single(l => l.Id != line.Id).Id;
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.EnsureRetainedLineCanBeRemoved(removed)));

        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        Assert.Equal("court-order.status", Code(() => order.EnsureRetainedLineCanBeRemoved(line.Id)));
        order.CancelRetainedLineEnd(line.Id);
        order.EnsureRetainedLineCanBeRemoved(line.Id);

        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, Guid.NewGuid(), Now);
        Assert.Equal("court-order.status", Code(() => order.EnsureRetainedLineCanBeRemoved(line.Id)));

        var (open, waiting) = Open();
        Assert.Equal("court-order.status", Code(() => open.EnsureRetainedLineCanBeRemoved(waiting)));
    }

    [Fact]
    public void End_ChangesNothingUntilASecondPersonConfirms()
    {
        var (order, line, _) = CarriedOut();
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);

        Assert.True(line.KeepsClosed);
        Assert.Equal((CourtOrders.EndedAsLifted, Charged, Custodian), (line.EndAskedAs, line.EndAuthority, line.EndAskedByUserId));
        Assert.Equal("court-order.second-person", Code(() => order.ConfirmRetainedLineEnd(line.Id, Custodian, true, Guid.NewGuid(), Now)));
        order.EnsureRetainedLineEndCanBeConfirmed(line.Id, Custodian, anotherUserRequired: false);
        Assert.Single(line.NameFields);
    }

    [Fact]
    public void End_Confirmed_TheLineEndsAsLifted_KeepsItsClauseAndAuthority_AndNothingOfAName()
    {
        var (order, line, _) = CarriedOut();
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        var entry = Guid.NewGuid();
        order.ClearDomainEvents();

        order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, entry, Now.AddHours(1));

        Assert.False(line.KeepsClosed);
        Assert.Equal((CourtOrders.EndedAsLifted, Now.AddHours(1), SecondCustodian, entry), (line.EndedAs, line.EndedAtUtc, line.EndedByUserId, line.EndJournalEntryId));
        Assert.Equal((Clause, Condition, Charged), (line.Note, line.LiftCondition, line.EndAuthority));
        Assert.Equal((null, null, false), (line.EndAskedAs, line.ReviewOn, line.NoReviewDate));
        Assert.Empty(line.NameFields);
        Assert.True(line.IsRetainedClosed); // what the order said of it stands; that it ended is beside it
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        var changed = Assert.IsType<CourtOrderChangedDomainEvent>(Assert.Single(order.DomainEvents));
        Assert.DoesNotContain(Charged, changed.What, StringComparison.Ordinal);
    }

    [Fact]
    public void End_Confirmed_IsNotAskedOrConfirmedAgain_AndHasNoDayToLookAgain()
    {
        var (order, line, _) = CarriedOut();
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, Guid.NewGuid(), Now);

        Assert.Equal("court-order.status", Code(() => order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now)));
        Assert.Equal("court-order.status", Code(() => order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, Guid.NewGuid(), Now)));
        Assert.Equal("court-order.status", Code(() => order.SetRetainedLineReview(line.Id, ReviewOn, false)));
    }

    [Fact]
    public void End_TakenBack_NothingWaits_AndItCanBeAskedAgain()
    {
        var (order, line, _) = CarriedOut();
        Assert.Equal("court-order.status", Code(() => order.CancelRetainedLineEnd(line.Id)));
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);

        order.CancelRetainedLineEnd(line.Id);

        Assert.Equal((null, null, null, null), (line.EndAskedAs, line.EndAuthority, line.EndAskedByUserId, line.EndAskedAtUtc));
        Assert.Equal("court-order.status", Code(() => order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, Guid.NewGuid(), Now)));
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, SecondCustodian, Now);
        Assert.Equal(SecondCustodian, line.EndAskedByUserId);
    }

    [Fact]
    public void EndToRepeat_AfterARestore_TheLineStaysClosed_UntilACustodianEndsItAgain()
    {
        var (order, line, _) = CarriedOut();
        var journaled = Guid.NewGuid();

        Assert.True(order.NoteRetainedLineEndToRepeat(line.Id, journaled));
        Assert.False(order.NoteRetainedLineEndToRepeat(line.Id, journaled));
        Assert.True(line.IsEndToRepeat);
        Assert.True(line.KeepsClosed);

        // Taking back what somebody asked does not take back what the journal says.
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        order.CancelRetainedLineEnd(line.Id);
        Assert.True(line.IsEndToRepeat);

        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        var again = Guid.NewGuid();
        order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, again, Now);
        Assert.False(line.IsEndToRepeat);
        Assert.Equal(again, line.EndJournalEntryId);
    }

    [Fact]
    public void Removal_WaitsForAnEndToBeDoneAgain_AndIsNotOfALineWhosePersonIsOut()
    {
        var (order, line, _) = CarriedOut();
        order.NoteRetainedLineEndToRepeat(line.Id, Guid.NewGuid());
        Assert.Equal("court-order.status", Code(() => order.EnsureRetainedLineCanBeRemoved(line.Id)));

        var (left, kept, _) = CarriedOut();
        left.RecordsRemovedElsewhere([], false, Clerk, Now, [new CourtOrderPersonOut(kept.Id, IsCertain: true)]);
        Assert.True(kept.IsPersonOut);
        var refused = Assert.Throws<DomainException>(() => left.EnsureRetainedLineCanBeRemoved(kept.Id));
        Assert.Equal(CourtOrders.RetainedLineCode, refused.Code);
        Assert.Contains("nothing of the person is left", refused.Message);
        left.AskRetainedLineEnd(kept.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
    }

    [Fact]
    public void EndToRepeat_IsOnlyOfALineInForce()
    {
        var (open, waiting) = Open();
        Assert.Throws<InvalidOperationException>(() => open.NoteRetainedLineEndToRepeat(waiting, Guid.NewGuid()));

        var (order, line, _) = CarriedOut();
        Assert.Throws<InvalidOperationException>(() => order.NoteRetainedLineEndToRepeat(line.Id, Guid.Empty));
        Assert.Throws<InvalidOperationException>(() => order.NoteRetainedLineEndToRepeat(order.ScopeLines.Single(l => l.Id != line.Id).Id, Guid.NewGuid()));
    }

    [Fact]
    public void HoldsSeal_ALineInForceDoes_AndOneThatEndedDoesNot()
    {
        var (open, waiting) = Open();
        Assert.False(open.HoldsSeal(open.ScopeLines.Single(l => l.Id == waiting)));

        var (order, line, _) = CarriedOut();
        Assert.True(order.HoldsSeal(line));
        Assert.False(order.HoldsSeal(order.ScopeLines.Single(l => l.Id != line.Id)));
        order.AskRetainedLineEnd(line.Id, CourtOrders.EndedAsLifted, Charged, Custodian, Now);
        order.ConfirmRetainedLineEnd(line.Id, SecondCustodian, true, Guid.NewGuid(), Now);
        Assert.False(order.HoldsSeal(line));
    }

    [Fact]
    public void Scope_IsNeitherDeclaredNorConfirmedUntilTheClosedLineSaysItsTerms()
    {
        var (order, retained) = Open();
        Assert.Equal(CourtOrders.RetainedLineCode, Code(() => order.DeclareScopeComplete(Clerk, Now, 0)));
        order.SetRetainedLineTerms(retained, Condition, null, noReviewDate: true);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
    }

    [Fact]
    public void CarriedOutAgainAfterARestore_TheClosedLineHasNoEntry_UntilTheCheckSealsItsRecordAgain()
    {
        var (order, retained) = Open();
        order.SetRetainedLineTerms(retained, Condition, ReviewOn, noReviewDate: false);
        var name = Guid.NewGuid();
        order.DecideNameFields(retained, [new CourtOrderNameFieldChoice(name, CourtOrders.NameFbiNumber, new string('a', CourtOrders.DigestLength), Clear: true)]);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Custodian, true, Now, 0);
        var removed = order.ScopeLines.Single(l => l.Id != retained).Id;
        var said = new CourtOrderLineRemoval(Guid.NewGuid(), false, WasSealed: true, [new CourtOrderClearedNameField(name, CourtOrders.NameFbiNumber, "730114KB6")]);
        // Before the order is carried out again nothing is written on its line.
        Assert.Throws<InvalidOperationException>(() => order.NoteRetainedLineSealedAgain(retained, said));

        // It is the order that was carried out only where the journal says that this record, and no other, was sealed with it.
        var gone = new Dictionary<Guid, string> { [removed] = CourtOrders.Remove };
        Assert.True(order.WasCarriedOutAs(gone, new HashSet<Guid> { retained }));
        Assert.False(order.WasCarriedOutAs(gone, new HashSet<Guid>()));
        Assert.False(order.WasCarriedOutAs(gone, new HashSet<Guid> { retained, removed }));

        // The system removes the one record again on the journal's word: the order is carried out, and the closed line is in force with no entry yet.
        order.CarryOutAgain([removed], new Dictionary<Guid, CourtOrderLineRemoval> { [removed] = new(Guid.NewGuid(), false) }, new HashSet<Guid>(), Now);
        var line = order.ScopeLines.Single(l => l.Id == retained);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.True(line is { KeepsClosed: true, JournalEntryId: null, WasSealed: false });
        Assert.True(order.HoldsSeal(line));

        // The check sealed its record again: the line says so as the journal has it, once.
        Assert.True(order.NoteRetainedLineSealedAgain(retained, said));
        Assert.False(order.NoteRetainedLineSealedAgain(retained, said));
        Assert.True(line is { KeepsClosed: true, WasSealed: true });
        Assert.Equal(said.JournalEntryId, line.JournalEntryId);
        Assert.Equal("730114KB6", Assert.Single(line.NameFields).Kept);
        Assert.Throws<InvalidOperationException>(() => order.NoteRetainedLineSealedAgain(removed, new CourtOrderLineRemoval(Guid.NewGuid(), false, WasSealed: true)));
    }
}
