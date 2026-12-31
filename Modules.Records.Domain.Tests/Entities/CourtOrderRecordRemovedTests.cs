using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What becomes of an order when another one removes a record that it names (roadmap 1.20 PR 10b; amendment B11 (4)).</summary>
public class CourtOrderRecordRemovedTests
{
    private const string Subject = "Marlowe Quillfeather";
    private const string Typed = "Quillfeather's attorney called.";

    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Now.AddDays(2);
    private static readonly DateOnly Received = new(2026, 11, 16);
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static CourtOrder Log(string kind, CourtOrderInspectionDetails? inspection = null)
    {
        var of = CourtOrderKinds.FindAny(kind)!;
        return CourtOrder.Log(Jurisdiction, Agency, 2026, 7, of,
            new CourtOrderDetails("County Court at Law No. 2", "EX-2026-114", "Example", Received.AddDays(-9), Received.AddDays(-2), Subject,
                new DateOnly(1994, 5, 2), of.NeedsAuthority ? "Sec. 9 of the example code" : null, false),
            new CourtOrderReceipt(Received, CourtOrders.FromCourt, CourtOrders.CertifiedMail), null,
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, "CR-2025-00417", "Example Police Department", "TRN 9001")],
            30, Today, Clerk, Now, inspection);
    }

    private static CourtOrderScopeLine Add(CourtOrder order, string disposition, string recordType = CourtOrders.ArrestRecord, bool? closed = null)
    {
        Guid? person = CourtOrders.NeedsPerson(disposition, recordType) ? Guid.NewGuid() : null;
        var id = order.AddScopeLine(recordType, Guid.NewGuid(), 4177, disposition, person, CourtOrders.NeedsNote(disposition) ? "Paragraph 6 of the order." : null, closed,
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

    private static CourtOrder Verified(CourtOrder order)
    {
        CarryOut(order);
        foreach (var letter in order.LettersOwed)
            order.RecordLetter(letter, Today, CourtOrders.CertifiedMail, Today, 0, false, keepsCourtReference: false);
        order.Verify(0, false, CourtOrderReduction.Of(false), Supervisor, Now);
        order.ClearDomainEvents();
        return order;
    }

    private static CourtOrderGoneRecord Gone(CourtOrderScopeLine line, bool restricted = false, bool @sealed = false) =>
        new(line.RecordType, line.RecordId, restricted, @sealed);

    private static bool Remove(CourtOrder order, params CourtOrderGoneRecord[] records) => order.RecordsRemovedElsewhere(records, false, Clerk, Later);

    private static void SaysNothing(CourtOrderScopeLine line)
    {
        Assert.Equal((null, null, null, null, null), (line.RecordNumber, line.PersonNameId, line.Note, line.Instruction, line.LiftCondition));
        Assert.Equal((null, false, null, null), (line.ReviewOn, line.NoReviewDate, line.EndAskedAs, line.EndAuthority));
        Assert.Empty(line.NameFields);
        Assert.Empty(line.Involvements);
    }

    private static void ForgotThePerson(CourtOrder order)
    {
        Assert.True(order.IsReduced);
        Assert.Equal((string.Empty, null, null, null), (order.SubjectName, order.SubjectDateOfBirth, order.Court, order.CauseNumber));
        Assert.Empty(order.Matters);
        Assert.Empty(order.SetAsides);
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal)]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict)]
    public void AVerifiedOrder_ForgetsThePerson_WhenItsLastRecordWasRemoved(string kind, string disposition)
    {
        var order = Log(kind);
        var line = Add(order, disposition);
        var other = Add(order, disposition, CourtOrders.CitationRecord);
        Verified(order);
        var entry = line.JournalEntryId;

        Assert.True(Remove(order, Gone(line, restricted: true, @sealed: true)));

        SaysNothing(line);
        Assert.Equal((CourtOrders.EndedAsRemoved, Later, null), (line.EndedAs, line.EndedAtUtc, line.EndedByUserId));
        Assert.Equal((CourtOrders.ArrestRecord, disposition, entry, true, true), (line.RecordType, line.Disposition, line.JournalEntryId, line.WasRestricted, line.WasSealed));
        Assert.NotEqual(Guid.Empty, line.RecordId);
        // It still has a record: it says of that one whom it is about.
        Assert.False(order.IsReduced);
        Assert.Equal(Subject, order.SubjectName);
        Assert.Equal(disposition == CourtOrders.Seal, order.HoldsSeal(other));
        Assert.False(order.HoldsSeal(line));

        Assert.True(Remove(order, Gone(other)));
        ForgotThePerson(order);
        Assert.Equal(CourtOrders.Verified, order.Status);
        Assert.Equal("court-order.status", Code(() => order.AskLift("A later order.", Clerk, Later)));
        // It is said once, and by no word of whom or which.
        Assert.False(Remove(order, Gone(line), Gone(other)));
        Assert.Equal(["a record it named was removed", "a record it named was removed"], order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));
    }

    [Fact]
    public void AnOrderThatStillOwesItsLetter_ForgetsThePerson_WhenItIsVerified()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        var line = Add(order, CourtOrders.Seal);
        CarryOut(order);

        Assert.True(Remove(order, Gone(line)));
        Assert.True(order.HasNoRecordLeft);
        Assert.False(order.IsReduced);
        Assert.Equal((Subject, "EX-2026-114"), (order.SubjectName, order.CauseNumber));

        order.RecordLetter(Assert.Single(order.LettersOwed), Today, CourtOrders.CertifiedMail, Today, 0, false, keepsCourtReference: false);
        order.Verify(0, false, CourtOrderReduction.Of(false), Supervisor, Later);
        ForgotThePerson(order);
        Assert.Single(order.Letters);
    }

    [Fact]
    public void ALiftedOrder_KeepsItsSteps_AndLosesWhatWasTyped_AndALiftThatWaitsIsDropped()
    {
        var lifted = Log(CourtOrderKinds.TexasNondisclosure);
        var line = Add(lifted, CourtOrders.Restrict);
        Verified(lifted);
        lifted.AskLift(Typed, Clerk, Now);
        lifted.ConfirmLift(Supervisor, true, Guid.NewGuid(), Now);
        Assert.True(Remove(lifted, Gone(line)));
        ForgotThePerson(lifted);
        Assert.True(lifted.IsLifted);
        Assert.Null(lifted.Lift!.Authority);

        var asked = Log(CourtOrderKinds.TexasNondisclosure);
        line = Add(asked, CourtOrders.Restrict);
        Verified(asked);
        asked.AskLift(Typed, Clerk, Now);
        Assert.True(Remove(asked, Gone(line)));
        ForgotThePerson(asked);
        Assert.Null(asked.Lift);
    }

    [Fact]
    public void ACourtsReference_StaysWhereTheAgencyKeepsIt()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var line = Add(order, CourtOrders.Restrict);
        Verified(order);
        Assert.True(order.RecordsRemovedElsewhere([Gone(line)], keepsCourtReference: true, Clerk, Later));
        Assert.True(order.IsReduced);
        Assert.Equal((string.Empty, "EX-2026-114"), (order.SubjectName, order.CauseNumber));
    }

    [Fact]
    public void ARecordThatIsExempt_KeepsTheOrder()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        var line = Add(order, CourtOrders.Seal);
        var exempt = Add(order, CourtOrders.Exempt);
        Verified(order);

        Assert.True(Remove(order, Gone(line)));
        Assert.False(order.IsReduced);
        Assert.Equal("Paragraph 6 of the order.", exempt.Note);

        Assert.True(Remove(order, Gone(exempt)));
        ForgotThePerson(order);
        SaysNothing(exempt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetainedRecord_OfAReducedOrder_EndsAsRemoved(bool closed)
    {
        var order = Log(CourtOrderKinds.GenericRemove);
        Add(order, CourtOrders.Remove);
        var retained = Add(order, CourtOrders.Retain, CourtOrders.CitationRecord, closed);
        Verified(order);
        Assert.True(order.IsReduced);
        Assert.Equal(closed, retained.KeepsClosed);
        Assert.Equal(closed, order.Authority is not null);
        if (closed)
            order.AskRetainedLineEnd(retained.Id, CourtOrders.EndedAsLifted, Typed, Clerk, Now);

        Assert.True(Remove(order, Gone(retained)));

        SaysNothing(retained);
        Assert.True(retained.IsEndedAsRemoved);
        Assert.False(retained.KeepsClosed);
        // The law was kept for the prints of the closed record.
        Assert.Null(order.Authority);
        // One kept in ordinary use never had an ending to ask for.
        Assert.Equal(closed ? "court-order.status" : CourtOrders.RetainedLineCode,
            Code(() => order.AskRetainedLineEnd(retained.Id, CourtOrders.EndedAsLifted, Typed, Clerk, Later)));
    }

    [Fact]
    public void AnOpenOrder_KeepsItsLine_AndLosesWhatWasSetAside()
    {
        var order = Log(CourtOrderKinds.TexasExpunction);
        var line = Add(order, CourtOrders.Remove);
        var citation = Guid.NewGuid();
        order.SetAside([new CourtOrderRecordRef(CourtOrders.CitationRecord, citation, 88)], CourtOrders.NotCoveredByOrder, Typed, Clerk, Now);

        Assert.False(Remove(order, Gone(line)));
        Assert.Equal(4177, line.RecordNumber);
        // The same id under another type is another record.
        Assert.False(Remove(order, new CourtOrderGoneRecord(CourtOrders.ArrestRecord, citation, false, false)));
        Assert.True(Remove(order, new CourtOrderGoneRecord(CourtOrders.CitationRecord, citation, false, false)));
        Assert.Empty(order.SetAsides);
    }

    [Fact]
    public void AnOrderThatWasWithdrawn_HasItsLineEmptied_AndForgetsThePersonWithTheLastOne()
    {
        var order = Log(CourtOrderKinds.TexasExpunction);
        var line = Add(order, CourtOrders.Remove);
        var other = Add(order, CourtOrders.Remove, CourtOrders.CitationRecord);
        order.ProposeClose(CourtOrders.Withdrawn, Typed, Clerk, Now, 0);
        order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, 0);

        Assert.True(Remove(order, Gone(line)));
        SaysNothing(line);
        Assert.Null(line.EndedAs);
        Assert.Equal((false, Subject), (order.IsReduced, order.SubjectName));
        Assert.False(Remove(order, Gone(line)));

        Assert.True(Remove(order, Gone(other)));
        ForgotThePerson(order);
        Assert.Equal(CourtOrders.Withdrawn, order.Status);
        Assert.False(Remove(order, Gone(line), Gone(other)));
    }

    [Fact]
    public void ALineThatTookAPersonOut_IsLeftToItsOwnOrder()
    {
        var order = Log(CourtOrderKinds.TexasExpunction);
        var line = Add(order, CourtOrders.Obliterate, CourtOrders.IncidentRecord);
        CarryOut(order);

        Assert.False(Remove(order, Gone(line)));
        Assert.NotNull(line.PersonNameId);
        Assert.Null(line.EndedAs);
    }

    [Fact]
    public void ALineAboutARecordThatStays_LosesTheIdOfThePerson_WhoseNameRecordWasRemoved()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict, CourtOrders.IncidentRecord);
        Verified(order);
        var person = new CourtOrderGoneRecord(CourtOrders.NameRecord, report.PersonNameId!.Value, WasRestricted: true, WasSealed: true);

        Assert.False(Remove(order, person with { RecordId = Guid.NewGuid() }));
        Assert.False(Remove(order, person with { RecordType = CourtOrders.ArrestRecord }));
        Assert.True(Remove(order, person));

        // The report is still kept from the public, and what the removal found of the name record is not said of the report.
        Assert.Equal((null, null, CourtOrders.Restrict, false, false), (report.PersonNameId, report.EndedAs, report.Disposition, report.WasRestricted, report.WasSealed));
        Assert.Equal((CourtOrders.Verified, false, false), (order.Status, order.IsReduced, order.HasNoRecordLeft));
        Assert.False(Remove(order, person));
        Assert.Equal(["a record it named was removed"], order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));
    }

    [Theory]
    [InlineData(CourtOrders.Withdrawn, true)]
    [InlineData(null, false)]
    public void ALineOfAnOrderThatWasNotCarriedOut_LosesTheIdOfThePerson_OnceTheOrderIsClosed(string? closedAs, bool forgets)
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);
        var report = Add(order, CourtOrders.Restrict, CourtOrders.IncidentRecord);
        if (closedAs is not null)
        {
            order.ProposeClose(closedAs, Typed, Clerk, Now, 0);
            order.ConfirmClose(closedAs, Supervisor, true, Now, 0);
        }

        Assert.Equal(forgets, Remove(order, new CourtOrderGoneRecord(CourtOrders.NameRecord, report.PersonNameId!.Value, false, false)));
        Assert.Equal(forgets, report.PersonNameId is null);
    }

    [Fact]
    public void ALineThatTookAPersonOut_KeepsTheirId_UntilItsOwnOrderEnds()
    {
        var order = Log(CourtOrderKinds.TexasExpunction);
        var line = Add(order, CourtOrders.Obliterate, CourtOrders.IncidentRecord);
        CarryOut(order);

        Assert.False(Remove(order, new CourtOrderGoneRecord(CourtOrders.NameRecord, line.PersonNameId!.Value, false, false)));
        Assert.NotNull(line.PersonNameId);
    }

    [Fact]
    public void AnInspectionOrder_ClosesAndForgets_WithTheLastRecordItLists()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileInspection, new CourtOrderInspectionDetails(CourtOrderKinds.TexasNamedPerson, Subject, "Petition", Today.AddDays(30)));
        var line = Add(order, CourtOrders.Inspect);
        var other = Add(order, CourtOrders.Inspect);
        order.OpenInspection(order.ScopeVersion, Today, Supervisor, Now);
        order.AddInspectionPrint(line.Id, Guid.NewGuid(), Today);

        Assert.True(Remove(order, Gone(line)));
        Assert.Equal((CourtOrders.CarriedOut, Subject), (order.Status, order.InspectorName));

        Assert.True(Remove(order, Gone(other)));
        ForgotThePerson(order);
        Assert.Equal((CourtOrders.Verified, Clerk), (order.Status, order.ClosedByUserId));
        Assert.Equal((null, null, null), (order.InspectorName, order.InspectionPurpose, order.InspectionReleasedTo));
        Assert.Empty(order.InspectionPrints);
    }
}
