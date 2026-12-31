using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What becomes of an order when a later one takes its person out of a record that stays (roadmap 1.20 PR 10c; specification 3.3, D28 and B11 (4)).</summary>
public class CourtOrderPersonForgottenTests
{
    private const string Subject = "Marlowe Quillfeather";
    private const string Typed = "Quillfeather's attorney called.";
    private const string CourtsNumber = "EX-2026-114";

    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Now.AddDays(2);
    private static readonly DateOnly Received = new(2026, 11, 16);
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static CourtOrderDetails Details(string subject) =>
        new("County Court at Law No. 2", CourtsNumber, "Example", Received.AddDays(-9), Received.AddDays(-2), subject, new DateOnly(1994, 5, 2), null, false);

    private static CourtOrder Inspection() =>
        Log(CourtOrderKinds.TexasJuvenileInspection, new CourtOrderInspectionDetails(CourtOrderKinds.TexasNamedPerson, Subject, "Petition", Today.AddDays(30)));

    private static CourtOrder Log(string kind, CourtOrderInspectionDetails? inspection = null)
    {
        var of = CourtOrderKinds.FindAny(kind)!;
        return CourtOrder.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 7, of,
            Details(Subject) with { Authority = of.NeedsAuthority ? "Sec. 9 of the example code" : null },
            new CourtOrderReceipt(Received, CourtOrders.FromCourt, CourtOrders.CertifiedMail), null,
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, "CR-2025-00417", "Example Police Department", "TRN 9001")],
            30, Today, Clerk, Now, inspection);
    }

    private static CourtOrderScopeLine Add(CourtOrder order, string disposition, string recordType = CourtOrders.IncidentRecord, bool? closed = null)
    {
        Guid? person = CourtOrders.NeedsPerson(disposition, recordType) ? Guid.NewGuid() : null;
        var id = order.AddScopeLine(recordType, Guid.NewGuid(), 4177, disposition, person, "Paragraph 6 of the order.", closed,
            Clerk, Now, instruction: "Adviser: go on.", involvementIds: CourtOrders.NeedsInvolvements(disposition, recordType) ? [Guid.NewGuid()] : null);
        if (closed == true)
            order.SetRetainedLineTerms(id, "The person is charged again.", new DateOnly(2028, 3, 9), noReviewDate: false);
        return order.ScopeLines.Single(l => l.Id == id);
    }

    private static CourtOrder CarryOut(CourtOrder order)
    {
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        order.CarryOut(order.ScopeVersion, Today,
            order.ScopeLines.Where(l => l.Seals || l.Disposition is not (CourtOrders.Retain or CourtOrders.Exempt))
                .ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), WasRestricted: false)),
            filesToDelete: false, Supervisor, Now);
        order.ClearDomainEvents();
        return order;
    }

    private static CourtOrder End(CourtOrder order)
    {
        foreach (var letter in order.LettersOwed)
            order.RecordLetter(letter, Today, CourtOrders.CertifiedMail, Today, 0, false, keepsCourtReference: false);
        order.Verify(0, false, CourtOrderReduction.Of(false), Supervisor, Now);
        order.ClearDomainEvents();
        return order;
    }

    private static CourtOrder Withdraw(CourtOrder order)
    {
        order.ProposeClose(CourtOrders.Withdrawn, Typed, Clerk, Now, 0);
        order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, 0);
        order.ClearDomainEvents();
        return order;
    }

    /// <summary>A later order takes somebody out of the records of these lines, which stay.</summary>
    private static bool TakeOut(CourtOrder order, bool isCertain, params CourtOrderScopeLine[] lines) =>
        order.RecordsRemovedElsewhere([], false, Clerk, Later, lines.Select(l => new CourtOrderPersonOut(l.Id, isCertain)).ToList());

    private static bool Remove(CourtOrder order, CourtOrderScopeLine line) =>
        order.RecordsRemovedElsewhere([new CourtOrderGoneRecord(line.RecordType, line.RecordId, false, false)], false, Clerk, Later);

    private static IEnumerable<string> Said(CourtOrder order) => order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What);

    /// <summary>The register's own number stays, and the court's goes.</summary>
    private static void ForgotAndIsInForce(CourtOrder order)
    {
        Assert.Equal((true, false, CourtOrders.Verified), (order.IsPersonForgotten, order.IsReduced, order.Status));
        Assert.Equal((string.Empty, null, null, null, null), (order.SubjectName, order.SubjectDateOfBirth, order.Court, order.CauseNumber, order.County));
        Assert.Equal((null, null, null, null), (order.SignedOn, order.FinalOn, order.DueNote, order.ClosedNote));
        Assert.Empty(order.Matters);
        Assert.Empty(order.SetAsides);
        Assert.All(order.ScopeLines, l => Assert.Equal((null, null, null), (l.PersonNameId, l.Note, l.Instruction)));
        Assert.Equal(("CO-2026-000007", (DateOnly?)Received, (DateTime?)Now), (order.DisplayNumber, order.ReceivedOn, order.CarriedOutAtUtc));
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal)]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict)]
    public void AnOrderInForce_ForgetsItsPerson_AndCanStillBeLifted(string kind, string disposition)
    {
        var order = Log(kind);
        order.SetAside([new CourtOrderRecordRef(CourtOrders.CitationRecord, Guid.NewGuid(), 88)], CourtOrders.NotCoveredByOrder, Typed, Clerk, Now);
        var arrest = Add(order, disposition, CourtOrders.ArrestRecord);
        var report = Add(order, disposition);
        End(CarryOut(order));
        var entry = report.JournalEntryId;

        Assert.True(Remove(order, arrest));
        Assert.Equal((false, Subject), (order.IsPersonForgotten, order.SubjectName));
        Assert.True(TakeOut(order, isCertain: true, report));

        ForgotAndIsInForce(order);
        Assert.Equal((Later, true), (order.PersonForgottenAtUtc, order.PersonStateToJournal));
        // What a lift needs: which record, and what was done to it.
        Assert.Equal((CourtOrders.IncidentRecord, 4177, disposition, entry, false), (report.RecordType, report.RecordNumber, report.Disposition, report.JournalEntryId, report.IsEndedAsRemoved));
        Assert.Equal(disposition == CourtOrders.Seal, order.HoldsSeal(report));
        // Said once, and by no word of whom, or that another order did it.
        Assert.False(TakeOut(order, isCertain: true, report));
        Assert.Equal(["a record it named was removed", "what the register keeps of it changed"], Said(order));

        // Nothing can be written to the court any more: the register cannot say about whom.
        Assert.Empty(order.PossibleLetters);
        Assert.Equal("court-order.reduced", Code(() => order.RecordLetter(CourtOrders.CertificateLetter, Today, CourtOrders.CertifiedMail, Today, 0, false, false)));

        order.AskLift(Typed, Clerk, Later);
        Assert.Equal(Typed, order.Lift!.Authority);
        order.ConfirmLift(Supervisor, true, Guid.NewGuid(), Later);
        Assert.True(order.IsLifted);
        Assert.False(order.HoldsSeal(report));
        // What was typed cites a paper about the person: it goes once somebody has compared it.
        Assert.Null(order.Lift.Authority);
        Assert.Equal(report.RecordId, order.ScopeLines.Single(l => l.Id == report.Id).RecordId);
    }

    [Fact]
    public void AnOrder_KnowsItsPerson_AsLongAsOneRecordHasThem()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict);
        var other = Add(order, CourtOrders.Restrict);
        End(CarryOut(order));
        var person = other.PersonNameId;

        Assert.True(TakeOut(order, isCertain: true, report));
        Assert.Equal((false, Subject, CourtsNumber), (order.IsPersonForgotten, order.SubjectName, order.CauseNumber));
        Assert.Equal((true, null, false, person), (report.IsPersonOut, report.PersonNameId, other.IsPersonOut, other.PersonNameId));

        Assert.True(TakeOut(order, isCertain: true, other));
        ForgotAndIsInForce(order);
    }

    [Fact]
    public void ACourtsReference_StaysWhereTheAgencyKeepsIt()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict);
        End(CarryOut(order));
        Assert.True(order.RecordsRemovedElsewhere([], keepsCourtReference: true, Clerk, Later, [new CourtOrderPersonOut(report.Id, true)]));
        Assert.Equal((true, string.Empty, CourtsNumber), (order.IsPersonForgotten, order.SubjectName, order.CauseNumber));
    }

    /// <summary>It is told to those alone who may be asked, who read the line: the trail and the order's version, which others see, say nothing of it.</summary>
    [Fact]
    public void WhereItIsNotCertain_NothingIsForgotten_AndNothingIsSaid_UntilSomebodyAnswers()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        var report = Add(order, CourtOrders.Seal);
        End(CarryOut(order));
        var version = order.ContentVersion;

        Assert.True(TakeOut(order, isCertain: false, report));
        Assert.Equal((true, false, Subject), (report.IsPersonInDoubt, order.IsPersonForgotten, order.SubjectName));
        Assert.Equal((version, true), (order.ContentVersion, order.PersonStateToJournal));
        Assert.Empty(order.DomainEvents);
        Assert.False(TakeOut(order, isCertain: false, report));

        // They are still on it. A later order can take somebody out of the report once more.
        order.SettlePerson(report.Id, stillOnRecord: true, false, Clerk, Later);
        Assert.Equal((false, false, Subject), (report.IsPersonInDoubt, report.IsPersonOut, order.SubjectName));
        Assert.Equal((version, true), (order.ContentVersion, order.PersonStateToJournal));
        Assert.Empty(order.DomainEvents);
        Assert.Equal(CourtOrders.PersonCode, Code(() => order.SettlePerson(report.Id, stillOnRecord: false, false, Clerk, Later)));
        Assert.Equal(CourtOrders.PersonCode, Code(() => order.SettlePerson(Guid.NewGuid(), stillOnRecord: false, false, Clerk, Later)));

        Assert.True(TakeOut(order, isCertain: false, report));
        order.SettlePerson(report.Id, stillOnRecord: false, false, Clerk, Later);
        ForgotAndIsInForce(order);
        Assert.NotEqual(version, order.ContentVersion);
        Assert.True(order.HoldsSeal(report));
        Assert.Equal(CourtOrders.PersonCode, Code(() => order.SettlePerson(report.Id, stillOnRecord: true, false, Clerk, Later)));
    }

    [Fact]
    public void AnOrderThatOwesItsLetter_ForgetsItsPerson_WhenItIsVerified()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        var report = Add(order, CourtOrders.Seal);
        CarryOut(order);

        Assert.True(TakeOut(order, isCertain: true, report));
        // The letter needs the name and the court.
        Assert.Equal((CourtOrders.CarriedOut, false, Subject, CourtsNumber), (order.Status, order.IsPersonForgotten, order.SubjectName, order.CauseNumber));

        End(order);
        ForgotAndIsInForce(order);
        Assert.Equal(CourtOrders.SealingVerifiedLetter, Assert.Single(order.Letters).Kind);
    }

    [Fact]
    public void ALift_ThatWaits_KeepsWhatWasTyped_UntilItIsConfirmed_AndOneThatWasMade_LosesIt()
    {
        var waits = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(waits, CourtOrders.Restrict);
        End(CarryOut(waits));
        waits.AskLift(Typed, Clerk, Now);
        Assert.True(TakeOut(waits, isCertain: true, report));
        ForgotAndIsInForce(waits);
        Assert.Equal((Typed, false), (waits.Lift!.Authority, waits.IsLifted));
        waits.ConfirmLift(Supervisor, true, Guid.NewGuid(), Later);
        Assert.Equal((null, true), (waits.Lift.Authority, waits.IsLifted));

        var lifted = Log(CourtOrderKinds.TexasNondisclosure);
        report = Add(lifted, CourtOrders.Restrict);
        End(CarryOut(lifted));
        lifted.AskLift(Typed, Clerk, Now);
        lifted.ConfirmLift(Supervisor, true, Guid.NewGuid(), Now);
        Assert.True(TakeOut(lifted, isCertain: true, report));
        ForgotAndIsInForce(lifted);
        Assert.Equal((null, true), (lifted.Lift!.Authority, lifted.IsLifted));
    }

    [Fact]
    public void AForgottenOrder_WhoseLastRecordGoes_IsReduced()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict);
        End(CarryOut(order));
        Assert.True(TakeOut(order, isCertain: true, report));

        Assert.True(Remove(order, report));
        Assert.Equal((true, true, CourtOrders.Verified), (order.IsReduced, order.HasNoRecordLeft, order.Status));
        Assert.Equal("court-order.status", Code(() => order.AskLift(Typed, Clerk, Later)));
    }

    [Fact]
    public void AnInspectionOrder_ClosesAndIsReduced_WhereItsPersonIsOnNoneOfItsRecords()
    {
        var order = Inspection();
        var report = Add(order, CourtOrders.Inspect);
        order.OpenInspection(order.ScopeVersion, Today, Supervisor, Now);

        Assert.True(TakeOut(order, isCertain: true, report));

        Assert.Equal((CourtOrders.Verified, true, string.Empty, null), (order.Status, order.IsReduced, order.SubjectName, order.InspectorName));
        Assert.Equal((Later, Clerk), (order.ClosedAtUtc, order.ClosedByUserId));
    }

    /// <summary>One that nobody had opened yet closes as withdrawn, as when the seal comes off the last record it lists: nothing would tell whoever opens it.</summary>
    [Fact]
    public void AnInspectionOrder_ThatWasNotOpened_ClosesAsWithdrawn_AndIsReduced()
    {
        var order = Inspection();
        var first = Add(order, CourtOrders.Inspect);
        var second = Add(order, CourtOrders.Inspect);

        Assert.True(TakeOut(order, isCertain: true, first));
        Assert.Equal((CourtOrders.Received, Subject, false), (order.Status, order.SubjectName, order.IsReduced));
        Assert.True(TakeOut(order, isCertain: true, second));

        Assert.Equal((CourtOrders.Withdrawn, true, string.Empty, null, null), (order.Status, order.IsReduced, order.SubjectName, order.InspectorName, order.CauseNumber));
        Assert.Equal((Later, Clerk), (order.ClosedAtUtc, order.ClosedByUserId));
    }

    /// <summary>That the person is gone was said of whoever the open order named then. Corrected to somebody else, it has to be looked at again.</summary>
    [Fact]
    public void AnOpenOrder_CorrectedToSomebodyElse_IsNotCertainOfThemAnyMore()
    {
        (CourtOrder Order, CourtOrderScopeLine Line) Told()
        {
            var order = Log(CourtOrderKinds.TexasNondisclosure);
            var line = Add(order, CourtOrders.Restrict);
            Assert.True(TakeOut(order, isCertain: true, line));
            Assert.True(line.IsPersonOut);
            return (order, line);
        }

        var (named, report) = Told();
        named.Update(Details("Somebody Else"), null, Today);
        Assert.Equal((true, true), (report.IsPersonInDoubt, named.PersonStateToJournal));
        End(CarryOut(named));
        Assert.Equal((false, "Somebody Else"), (named.IsPersonForgotten, named.SubjectName));

        (named, report) = Told();
        named.Update(Details(Subject) with { County = "Another" }, null, Today);
        Assert.True(report.IsPersonOut);

        (named, report) = Told();
        named.ChangeScopeLine(report.Id, CourtOrders.Restrict, Guid.NewGuid(), null, null);
        Assert.True(report.IsPersonInDoubt);

        (named, report) = Told();
        named.ChangeScopeLine(report.Id, CourtOrders.Restrict, report.PersonNameId, "Paragraph 7.", null);
        Assert.True(report.IsPersonOut);
    }

    [Fact]
    public void AnOpenOrder_ThatIsWithdrawnOnceItsPersonIsGone_ForgetsThem_AsItCloses()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict);
        Assert.True(TakeOut(order, isCertain: true, report));
        order.ForgetOnceClosed(false, Supervisor, Later);
        Assert.Equal((false, Subject), (order.IsReduced, order.SubjectName));

        Withdraw(order);
        order.ForgetOnceClosed(false, Supervisor, Later);
        Assert.Equal((CourtOrders.Withdrawn, true, string.Empty, null, null), (order.Status, order.IsReduced, order.SubjectName, order.CauseNumber, order.ClosedNote));

        // One whose person is still on a record goes on naming them.
        order = Log(CourtOrderKinds.TexasNondisclosure);
        report = Add(order, CourtOrders.Restrict);
        Add(order, CourtOrders.Restrict);
        TakeOut(order, isCertain: true, report);
        Withdraw(order);
        order.ForgetOnceClosed(false, Supervisor, Later);
        Assert.Equal((false, Subject), (order.IsReduced, order.SubjectName));
    }

    /// <summary>What is left on the record is other people's, and the order lets nobody see that (3.3, B12).</summary>
    [Fact]
    public void AnInspectionOrder_PrintsNothingOfARecordThatNoLongerNamesItsPerson()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileInspection,
            new CourtOrderInspectionDetails(CourtOrderKinds.TexasNamedPerson, "Calloway Thistlewood", "Personal review", Today.AddDays(30), null));
        var (taken, destroyed, other) = (Add(order, CourtOrders.Inspect), Add(order, CourtOrders.Inspect), Add(order, CourtOrders.Inspect, CourtOrders.ArrestRecord));
        order.OpenInspection(order.ScopeVersion, Today, Supervisor, Now);
        Assert.Same(taken, order.EnsureInspectionPrints(taken.Id, Today));

        Assert.True(TakeOut(order, isCertain: true, taken));
        Assert.True(Remove(order, destroyed));

        foreach (var line in new[] { taken, destroyed })
        {
            Assert.Equal(CourtOrders.PersonCode, Assert.Throws<DomainException>(() => order.EnsureInspectionPrints(line.Id, Today)).Code);
            Assert.Equal(CourtOrders.PersonCode, Assert.Throws<DomainException>(() => order.AddInspectionPrint(line.Id, Guid.NewGuid(), Today)).Code);
        }
        Assert.Empty(order.InspectionPrints);
        Assert.Same(other, order.EnsureInspectionPrints(other.Id, Today));
    }

    [Fact]
    public void AnOrderThatWasWithdrawn_IsReduced_AndAnOpenOneThatMarksRecords_SaysThatThePersonIsGone()
    {
        var withdrawn = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(withdrawn, CourtOrders.Restrict);
        Withdraw(withdrawn);
        Assert.True(TakeOut(withdrawn, isCertain: true, report));
        Assert.Equal((CourtOrders.Withdrawn, true, string.Empty, null, null), (withdrawn.Status, withdrawn.IsReduced, withdrawn.SubjectName, withdrawn.CauseNumber, withdrawn.ClosedNote));

        // An open one says so of its line, and forgets nobody before it is carried out and verified.
        var open = Log(CourtOrderKinds.TexasNondisclosure);
        report = Add(open, CourtOrders.Restrict);
        Assert.True(TakeOut(open, isCertain: true, report));
        Assert.Equal((true, Subject, false, false), (report.IsPersonOut, open.SubjectName, open.IsPersonForgotten, open.IsReduced));
        // The line keeps the name record's id until the order is verified: the journal of its carry-out names it.
        Assert.NotNull(report.PersonNameId);
        CarryOut(open);
        Assert.False(open.IsPersonForgotten);
        End(open);
        ForgotAndIsInForce(open);
        Assert.Null(report.PersonNameId);

        // One that takes something away is told by its own steps, and is left as it is.
        var taking = Log(CourtOrderKinds.GenericRemove);
        report = Add(taking, CourtOrders.Obliterate);
        var person = report.PersonNameId;
        Assert.False(TakeOut(taking, isCertain: true, report));
        Assert.Equal((false, Subject, person), (report.IsPersonOut, taking.SubjectName, report.PersonNameId));
    }

    /// <summary>A removal done again after a restore can forget the person by the setting the backup has. The journal says what was kept of the court.</summary>
    [Fact]
    public void WhatTheJournalSaysWasKeptOfTheCourt_HoldsForAnOrderThatForgotAlready()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict);
        End(CarryOut(order));
        Assert.True(order.RecordsRemovedElsewhere([], keepsCourtReference: true, Clerk, Later, [new CourtOrderPersonOut(report.Id, true)]));
        Assert.Equal((true, CourtsNumber), (order.IsPersonForgotten, order.CauseNumber));

        var ended = new CourtOrderEnded(Guid.NewGuid(), CourtOrders.Verified, Later, Supervisor, Received, []);
        Assert.True(order.PersonAsJournaled(new CourtOrderPersonSaid(ended.JournalEntryId, [report.Id], [], ended), false, Later));

        Assert.Equal((null, null), (order.Court, order.CauseNumber));
    }

    /// <summary>Nothing was retained under an order that was never carried out: the line it had for that is emptied as any other.</summary>
    [Fact]
    public void AnOrderThatWasWithdrawn_LosesWhatWasTypedOfARecordItWouldHaveKept()
    {
        var withdrawn = Log(CourtOrderKinds.GenericRemove);
        var kept = Add(withdrawn, CourtOrders.Retain, closed: true);
        Withdraw(withdrawn);

        Assert.True(TakeOut(withdrawn, isCertain: true, kept));

        Assert.True(withdrawn.IsReduced);
        Assert.Equal((null, null, null, null, null), (kept.Note, kept.Instruction, kept.LiftCondition, kept.ReviewOn, kept.RecordNumber));
    }

    /// <summary>An order that took records away has forgotten its person already; the record it keeps closed still named them, for the custodian who looks at it again.</summary>
    [Fact]
    public void ARecordKeptClosed_LosesThePerson_AndStaysClosed()
    {
        var order = Log(CourtOrderKinds.GenericRemove);
        Add(order, CourtOrders.Remove, CourtOrders.ArrestRecord);
        var kept = Add(order, CourtOrders.Retain, closed: true);
        CarryOut(order);
        order.Verify(0, false, new CourtOrderReduction(false, new Dictionary<Guid, Guid> { [kept.Id] = Guid.NewGuid() }), Supervisor, Now);
        Assert.NotNull(kept.PersonNameId);

        Assert.True(TakeOut(order, isCertain: true, kept));

        Assert.Equal((null, true, true), (kept.PersonNameId, kept.KeepsClosed, order.IsReduced));
        Assert.NotNull(order.Authority);
        Assert.True(order.PersonStateToJournal);
    }

    [Fact]
    public void ALineThatTookThePersonOut_IsLeftToItsOwnOrder()
    {
        var order = Log(CourtOrderKinds.TexasExpunction);
        var line = Add(order, CourtOrders.Obliterate);
        CarryOut(order);
        Assert.False(TakeOut(order, isCertain: true, line));
        Assert.NotNull(line.PersonNameId);
        Assert.Null(line.PersonGone);
    }

    [Fact]
    public void WhatTheJournalSays_IsSetAgain_OnTheOrderOfABackup()
    {
        CourtOrder Backup(out CourtOrderScopeLine report)
        {
            var order = Log(CourtOrderKinds.TexasNondisclosure);
            report = Add(order, CourtOrders.Restrict);
            return CarryOut(order);
        }

        var entry = Guid.NewGuid();
        var order = Backup(out var line);
        var version = order.ContentVersion;
        Assert.False(order.PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [line.Id], null), false, Later));
        Assert.Equal((true, Subject, entry, false), (line.IsPersonInDoubt, order.SubjectName, order.PersonJournalEntryId, order.PersonStateToJournal));

        // The next entry says all there is to say, and so does one that somebody answered.
        Assert.False(order.PersonAsJournaled(new CourtOrderPersonSaid(Guid.NewGuid(), [], [], null), false, Later));
        Assert.Null(line.PersonGone);
        // Neither is anybody else's to know (D25).
        Assert.Equal(version, order.ContentVersion);
        Assert.Empty(order.DomainEvents);

        // The entry is the last word: the backup has the person of an open order as gone, and the order was corrected to somebody else after it.
        var corrected = Log(CourtOrderKinds.TexasNondisclosure);
        var told = Add(corrected, CourtOrders.Restrict);
        Assert.True(TakeOut(corrected, isCertain: true, told));
        Assert.False(corrected.PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [told.Id], null), false, Later));
        Assert.True(told.IsPersonInDoubt);
        TakeOut(corrected, isCertain: true, told);
        Assert.False(corrected.PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [], null), false, Later));
        Assert.Null(told.PersonGone);

        var ended = new CourtOrderEnded(entry, CourtOrders.Verified, Later, Supervisor, Received, []);
        Assert.True(order.PersonAsJournaled(new CourtOrderPersonSaid(entry, [line.Id], [], ended), false, Later));
        ForgotAndIsInForce(order);
        Assert.Equal((Later, Supervisor, entry), (order.ClosedAtUtc, order.ClosedByUserId, order.PersonJournalEntryId));

        // One that was withdrawn can have been in doubt too.
        var withdrawn = Log(CourtOrderKinds.TexasNondisclosure);
        line = Add(withdrawn, CourtOrders.Restrict);
        Withdraw(withdrawn);
        Assert.False(withdrawn.PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [line.Id], null), false, Later));
        Assert.True(line.IsPersonInDoubt);

        // Not while a record still has the person, nor of an order that is still worked on.
        var other = Backup(out _);
        Assert.Throws<InvalidOperationException>(() => other.PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [], ended), false, Later));
        Assert.Throws<InvalidOperationException>(() => Log(CourtOrderKinds.GenericRemove).PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [], null), false, Later));
        // An open one that marks records can have lost its person, and has forgotten nobody.
        Assert.Throws<InvalidOperationException>(() => Log(CourtOrderKinds.TexasNondisclosure).PersonAsJournaled(new CourtOrderPersonSaid(entry, [], [], ended), false, Later));
    }
}
