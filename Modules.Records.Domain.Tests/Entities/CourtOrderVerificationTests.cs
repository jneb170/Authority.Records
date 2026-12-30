using System.Reflection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The letters of an order, its verification and what the register keeps of it afterwards (roadmap 1.20 PR 10a; D10, D27, D28, B15 (f)).</summary>
public class CourtOrderVerificationTests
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
    private static readonly string Read = new('a', CourtOrders.DigestLength);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static CourtOrder Log(string kind = CourtOrderKinds.TexasExpunction)
    {
        var of = CourtOrderKinds.FindAny(kind)!;
        var order = CourtOrder.Log(Jurisdiction, Agency, 2026, 7, of,
            new CourtOrderDetails("County Court at Law No. 2", "EX-2026-114", "Example", Received.AddDays(-9), Received.AddDays(-2), Subject,
                new DateOnly(1994, 5, 2), of.NeedsAuthority ? "Sec. 9 of the example code" : null, false),
            new CourtOrderReceipt(Received, CourtOrders.FromCourt, CourtOrders.CertifiedMail), new DateOnly(2026, 11, 20),
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, "CR-2025-00417", "Example Police Department", "TRN 9001")],
            30, Today, Clerk, Now);
        order.SetDueOn(Received.AddDays(20), Typed);
        return order;
    }

    private static Guid Add(CourtOrder order, string disposition, string recordType = CourtOrders.ArrestRecord, bool? closed = null)
    {
        Guid? person = CourtOrders.NeedsPerson(disposition, recordType) ? Guid.NewGuid() : null;
        var note = CourtOrders.NeedsNote(disposition) ? "Paragraph 6 of the order." : null;
        return order.AddScopeLine(recordType, Guid.NewGuid(), 4177, disposition, person, note, closed, Clerk, Now, instruction: "Adviser: go on.",
            involvementIds: CourtOrders.NeedsInvolvements(disposition, recordType) ? [Guid.NewGuid()] : null,
            identity: CourtOrders.NeedsIdentityBasis(disposition) ? new CourtOrderIdentity(CourtOrders.GivenFalsely, Guid.NewGuid(), false) : null);
    }

    private static void CarryOut(CourtOrder order, bool filesToDelete = false)
    {
        foreach (var line in order.ScopeLines.Where(l => l.IsRetainedClosed))
            order.SetRetainedLineTerms(line.Id, "The person is charged again.", new DateOnly(2028, 3, 9), noReviewDate: false);
        order.SetAside([new CourtOrderRecordRef(CourtOrders.CitationRecord, Guid.NewGuid(), 88)], CourtOrders.NotCoveredByOrder, Typed, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        order.CarryOut(order.ScopeVersion, Today,
            order.ScopeLines.Where(l => l.Seals || l.Disposition != CourtOrders.Retain)
                .ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), WasRestricted: true, WasSealed: true)),
            filesToDelete, Supervisor, Now);
        order.ClearDomainEvents();
    }

    private static CourtOrder CarriedOut(string kind, params string[] dispositions)
    {
        var order = Log(kind);
        foreach (var disposition in dispositions)
            Add(order, disposition, disposition == CourtOrders.Obliterate ? CourtOrders.IncidentRecord : CourtOrders.ArrestRecord);
        CarryOut(order);
        return order;
    }

    private static CourtOrder Closed(string outcome, string kind = CourtOrderKinds.TexasJuvenileSealing)
    {
        var order = Log(kind);
        order.ProposeClose(outcome, Typed, Clerk, Now, 0);
        order.ConfirmClose(outcome, Supervisor, true, Now, 0);
        order.ClearDomainEvents();
        return order;
    }

    private static void Send(CourtOrder order, string letter, DateOnly? on = null, string method = CourtOrders.CertifiedMail, int undecided = 0, bool keeps = false) =>
        order.RecordLetter(letter, on ?? Today, method, Today, undecided, false, keeps);

    private static void Verify(CourtOrder order, int undecided = 0, bool keeps = false) =>
        order.Verify(undecided, false, CourtOrderReduction.Of(keeps), Supervisor, Later);

    // ---- Letters ----

    [Theory]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, new[] { CourtOrders.ReturnOfRecordsLetter })]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Obliterate, new[] { CourtOrders.ObliterationLetter })]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal, new[] { CourtOrders.SealingVerifiedLetter })]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, new string[0])]
    [InlineData(CourtOrderKinds.TexasExpunctionIdentity, CourtOrders.ReIdentify, new string[0])]
    [InlineData(CourtOrderKinds.GenericRemove, CourtOrders.Remove, new string[0])]
    [InlineData(CourtOrderKinds.GenericSeal, CourtOrders.Seal, new string[0])]
    public void A_carried_out_order_owes_the_letters_its_own_law_asks_for(string kind, string disposition, string[] owed)
    {
        var order = CarriedOut(kind, disposition);
        Assert.Equal(owed, order.LettersOwed);
        Assert.Contains(CourtOrders.CertificateLetter, order.PossibleLetters);
        Assert.DoesNotContain(CourtOrders.CertificateLetter, order.LettersOwed);
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.NoRecords, new[] { CourtOrders.NoRecordsLetter })]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.CannotIdentify, new[] { CourtOrders.CannotIdentifyLetter })]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.NoRecords, new string[0])]
    [InlineData(CourtOrderKinds.GenericSeal, CourtOrders.CannotIdentify, new string[0])]
    public void An_order_closed_without_an_effect_owes_the_letter_of_how_it_ended_and_any_kind_can_send_it(string kind, string outcome, string[] owed)
    {
        var order = Closed(outcome, kind);
        Assert.Equal(owed, order.LettersOwed);
        Assert.Equal(outcome == CourtOrders.NoRecords ? CourtOrders.NoRecordsLetter : CourtOrders.CannotIdentifyLetter, Assert.Single(order.PossibleLetters));
    }

    [Fact]
    public void Only_a_Texas_kind_owes_a_letter_and_each_letter_has_a_label()
    {
        Assert.All(CourtOrderKinds.For(new StateProfile("OK")), k => Assert.Null(k.OwesLetters));
        Assert.All(CourtOrderKinds.For(StateProfile.Texas), k => Assert.All(k.OwesLetters ?? [], l => Assert.Contains(l, CourtOrders.LetterKinds)));
        Assert.All(CourtOrders.LetterKinds.Where(k => k != CourtOrders.CertificateLetter), k => Assert.Contains(' ', CourtOrders.LetterLabel(k)));
    }

    [Fact]
    public void A_letter_is_recorded_once_for_each_kind_and_recording_it_again_replaces_the_day_and_the_method()
    {
        var order = CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove);
        Send(order, CourtOrders.ReturnOfRecordsLetter);
        var version = order.ContentVersion;
        Send(order, CourtOrders.ReturnOfRecordsLetter, Today.AddDays(-1), CourtOrders.HandDelivery);

        var letter = Assert.Single(order.Letters);
        Assert.Equal((CourtOrders.ReturnOfRecordsLetter, Today.AddDays(-1), CourtOrders.HandDelivery), (letter.Kind, letter.SentOn, letter.Method));
        Assert.NotEqual(version, order.ContentVersion);
        Assert.Empty(order.LettersOwed);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);

        // The same again changes nothing, so it raises nothing and gives no new version.
        (version, var events) = (order.ContentVersion, order.DomainEvents.Count);
        Send(order, CourtOrders.ReturnOfRecordsLetter, Today.AddDays(-1), CourtOrders.HandDelivery);
        Assert.Equal((version, events), (order.ContentVersion, order.DomainEvents.Count));
    }

    [Fact]
    public void A_letter_names_its_kind_method_and_a_day_between_the_receipt_and_today()
    {
        var order = CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove);
        Assert.Equal(CourtOrders.LetterCode, Code(() => Send(order, "Postcard")));
        Assert.Equal(CourtOrders.LetterCode, Code(() => Send(order, CourtOrders.ReturnOfRecordsLetter, method: "Pigeon")));
        Assert.Equal("court-order.date", Code(() => Send(order, CourtOrders.ReturnOfRecordsLetter, Today.AddDays(1))));
        Assert.Equal("court-order.date", Code(() => Send(order, CourtOrders.ReturnOfRecordsLetter, Received.AddDays(-1))));
        Send(order, CourtOrders.ReturnOfRecordsLetter, Received);
        Assert.Equal(Received, Assert.Single(order.Letters).SentOn);
    }

    [Fact]
    public void A_letter_fits_how_the_order_ended()
    {
        var removed = CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove);
        Assert.All([CourtOrders.SealingVerifiedLetter, CourtOrders.NoRecordsLetter, CourtOrders.CannotIdentifyLetter, CourtOrders.ObliterationLetter],
            kind => Assert.Equal(CourtOrders.LetterCode, Code(() => Send(removed, kind))));
        var nothing = Closed(CourtOrders.NoRecords);
        Assert.All(CourtOrders.LetterKinds.Where(k => k != CourtOrders.NoRecordsLetter), kind => Assert.Equal(CourtOrders.LetterCode, Code(() => Send(nothing, kind))));
    }

    [Fact]
    public void No_letter_goes_before_the_order_ended_or_while_files_wait_or_for_an_inspection()
    {
        Assert.Equal("court-order.status", Code(() => Send(Log(), CourtOrders.ReturnOfRecordsLetter)));
        var waiting = Log();
        Add(waiting, CourtOrders.Remove);
        CarryOut(waiting, filesToDelete: true);
        Assert.Equal("court-order.status", Code(() => Send(waiting, CourtOrders.ReturnOfRecordsLetter)));
        Assert.Equal("court-order.status", Code(() => Send(Closed(CourtOrders.Withdrawn), CourtOrders.NoRecordsLetter)));

        var inspection = CourtOrder.Log(Jurisdiction, Agency, 2026, 9, CourtOrderKinds.FindAny(CourtOrderKinds.TexasJuvenileInspection)!,
            new CourtOrderDetails("County Court", "J-1", null, null, null, Subject, null, null, false),
            new CourtOrderReceipt(Received, CourtOrders.FromCourt, CourtOrders.Fax), null, [], 30, Today, Clerk, Now,
            new CourtOrderInspectionDetails(CourtOrderKinds.TexasProsecutor, "Example County", "Punishment", Today.AddDays(9)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Send(inspection, CourtOrders.CertificateLetter)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => Verify(inspection)));
        Assert.Equal(CourtOrders.InspectionCode, Code(() => inspection.EnsureCertificatePossible(false)));
        Assert.Empty(inspection.LettersOwed);
        Assert.Empty(inspection.VerificationWaitsFor(3, false));
    }

    [Fact]
    public void A_letter_about_the_first_order_does_not_answer_the_corrected_one()
    {
        var order = Closed(CourtOrders.CannotIdentify);
        Send(order, CourtOrders.CannotIdentifyLetter, Received.AddDays(3));
        Assert.Empty(order.LettersOwed);
        Assert.False(order.IsReduced);

        order.ReceiveOrder(new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.Fax), 30, Today, Clerk, Later);
        order.ProposeClose(CourtOrders.CannotIdentify, null, Clerk, Later, 0);
        order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Later, 0);
        Assert.Equal([CourtOrders.CannotIdentifyLetter], order.LettersOwed);
        Send(order, CourtOrders.CannotIdentifyLetter);
        Assert.Empty(order.LettersOwed);
        Assert.Equal(Today, Assert.Single(order.Letters).SentOn);
    }

    /// <summary>Both can be of one day, and the day the corrected order arrived can itself be corrected: it is the order that came again, not a date, that says so.</summary>
    [Fact]
    public void A_letter_sent_the_day_the_corrected_order_arrives_does_not_answer_it_either()
    {
        var order = Closed(CourtOrders.CannotIdentify);
        Send(order, CourtOrders.CannotIdentifyLetter);
        Assert.Empty(order.LettersOwed);

        order.ReceiveOrder(new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.Fax), 30, Today, Clerk, Later);
        order.CorrectReceipt(new CourtOrderReceipt(Today.AddDays(-1), CourtOrders.FromCourt, CourtOrders.Fax), 30, Today);
        order.ProposeClose(CourtOrders.CannotIdentify, null, Clerk, Later, 0);
        order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Later, 0);
        Assert.Equal([CourtOrders.CannotIdentifyLetter], order.LettersOwed);
        Assert.True(Assert.Single(order.Letters).IsOfEarlierReceipt);

        // The same day and the same way again: another letter all the same.
        Send(order, CourtOrders.CannotIdentifyLetter);
        Assert.Empty(order.LettersOwed);
        Assert.False(Assert.Single(order.Letters).IsOfEarlierReceipt);
    }

    /// <summary>The order reaches none of its records (B15 (e)): a letter that says they are sealed would say what is not so.</summary>
    [Fact]
    public void A_sealing_order_that_sealed_nothing_owes_no_letter_and_can_send_none_that_says_it_did()
    {
        var order = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Exempt);
        Assert.Equal([CourtOrders.CertificateLetter], order.PossibleLetters);
        Assert.Empty(order.LettersOwed);
        Assert.Equal(CourtOrders.LetterCode, Code(() => Send(order, CourtOrders.SealingVerifiedLetter)));
        Verify(order);
        Assert.Equal(CourtOrders.Verified, order.Status);

        Assert.Equal([CourtOrders.SealingVerifiedLetter], CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Exempt, CourtOrders.Seal).LettersOwed);
    }

    /// <summary>A file that a running request stored is found after the order was said to be carried out: what the papers say is not so while it is there.</summary>
    [Fact]
    public void A_file_found_after_the_order_was_carried_out_holds_up_its_papers_and_its_end()
    {
        var order = CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove);
        Assert.Equal([CourtOrders.WaitsForFiles, CourtOrders.WaitsForLetters], order.VerificationWaitsFor(0, true));
        Assert.All(
            new Action[]
            {
                () => order.EnsureCertificatePossible(true),
                () => order.EnsureLetterPossible(CourtOrders.ReturnOfRecordsLetter, 0, true),
                () => order.RecordLetter(CourtOrders.ReturnOfRecordsLetter, Today, CourtOrders.CertifiedMail, Today, 0, true, false),
            },
            step => Assert.Equal("court-order.status", Code(step)));
        Send(order, CourtOrders.ReturnOfRecordsLetter);
        Assert.Equal("court-order.status", Code(() => order.Verify(0, true, CourtOrderReduction.Of(false), Supervisor, Later)));
        Assert.False(order.IsReduced);
        Verify(order);
        Assert.True(order.IsReduced);
    }

    // ---- Verify ----

    [Fact]
    public void An_order_is_verified_once_its_files_are_gone_and_its_owed_letters_went()
    {
        var order = Log();
        Add(order, CourtOrders.Remove);
        Assert.Equal("court-order.status", Code(() => Verify(order)));
        Assert.Empty(order.VerificationWaitsFor(0, false));
        CarryOut(order, filesToDelete: true);
        Assert.Equal([CourtOrders.WaitsForFiles], order.VerificationWaitsFor(0, false));
        Assert.Equal("court-order.status", Code(() => Verify(order)));
        order.FilesDeleted();
        Assert.Equal([CourtOrders.WaitsForLetters], order.VerificationWaitsFor(0, false));
        Assert.Equal(CourtOrders.LetterCode, Code(() => Verify(order)));

        Send(order, CourtOrders.ReturnOfRecordsLetter);
        Assert.Empty(order.VerificationWaitsFor(0, false));
        Verify(order);
        Assert.Equal((CourtOrders.Verified, Later, Supervisor), (order.Status, order.ClosedAtUtc!.Value, order.ClosedByUserId!.Value));
        Assert.False(order.IsOpen);
    }

    [Fact]
    public void A_certificate_is_of_an_order_that_is_carried_out_to_the_last_file_and_not_forgotten()
    {
        var waiting = Log();
        Assert.Equal("court-order.status", Code(() => waiting.EnsureCertificatePossible(false)));
        Add(waiting, CourtOrders.Remove);
        CarryOut(waiting, filesToDelete: true);
        Assert.Equal("court-order.status", Code(() => waiting.EnsureCertificatePossible(false)));
        Assert.All(CourtOrders.ClosingOutcomes, outcome => Assert.Equal("court-order.status", Code(() => Closed(outcome).EnsureCertificatePossible(false))));

        CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove).EnsureCertificatePossible(false);
        // One that restricts is whole after it is verified, and after it is lifted.
        var marked = CarriedOut(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict);
        Verify(marked);
        marked.EnsureCertificatePossible(false);
        marked.AskLift("Order of 3 March 2027.", Clerk, Later);
        marked.ConfirmLift(Supervisor, true, Guid.NewGuid(), Later);
        marked.EnsureCertificatePossible(false);
    }

    /// <summary>What can still be printed can be recorded as sent (D10). The letter that the verification rests on stays as it was recorded.</summary>
    [Fact]
    public void Of_a_verified_order_that_stays_whole_the_certificate_alone_can_still_go()
    {
        var order = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal);
        Send(order, CourtOrders.SealingVerifiedLetter);
        Verify(order);
        Assert.Equal([CourtOrders.CertificateLetter], order.PossibleLetters);
        Assert.Empty(order.LettersOwed);
        Assert.Empty(order.VerificationWaitsFor(0, false));

        Send(order, CourtOrders.CertificateLetter);
        Assert.Equal([CourtOrders.CertificateLetter, CourtOrders.SealingVerifiedLetter], order.Letters.Select(l => l.Kind).Order(StringComparer.Ordinal));
        Assert.Equal((CourtOrders.Verified, false), (order.Status, order.IsReduced));
        Assert.Equal("court-order.status", Code(() => Send(order, CourtOrders.SealingVerifiedLetter)));
    }

    [Fact]
    public void An_order_the_system_carries_out_again_after_a_restore_takes_no_letter_and_is_not_verified()
    {
        var order = Log();
        var line = Add(order, CourtOrders.Remove);
        order.DeclareScopeComplete(Clerk, Now, 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, 0);
        order.AwaitRemovalAgain([line], Later);

        Assert.Equal([CourtOrders.WaitsForRestore], order.VerificationWaitsFor(0, false));
        Assert.Equal("court-order.status", Code(() => Verify(order)));
        Assert.Equal("court-order.status", Code(() => Send(order, CourtOrders.ReturnOfRecordsLetter)));
        Assert.Equal("court-order.status", Code(() => order.EnsureCertificatePossible(false)));
        Assert.Equal("court-order.status", Code(() => order.SetAsideFoundSince([Found()], CourtOrders.DifferentPerson, null, Clerk, Later)));
    }

    [Fact]
    public void A_sealing_order_and_its_letter_wait_for_the_records_found_since_and_no_other_order_does()
    {
        var sealing = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal);
        Assert.Equal([CourtOrders.WaitsForCandidates, CourtOrders.WaitsForLetters], sealing.VerificationWaitsFor(2, false));
        Assert.Equal("court-order.candidates-undecided", Code(() => Send(sealing, CourtOrders.SealingVerifiedLetter, undecided: 1)));
        // The certificate shows them, so it does not wait for them.
        Send(sealing, CourtOrders.CertificateLetter, undecided: 1);
        Send(sealing, CourtOrders.SealingVerifiedLetter);
        Assert.Equal("court-order.candidates-undecided", Code(() => Verify(sealing, undecided: 1)));
        Verify(sealing);
        Assert.Equal(CourtOrders.Verified, sealing.Status);

        var removal = CarriedOut(CourtOrderKinds.GenericRemove, CourtOrders.Remove);
        Assert.Empty(removal.VerificationWaitsFor(5, false));
        Verify(removal, undecided: 5);
        Assert.Equal(CourtOrders.Verified, removal.Status);
    }

    [Theory]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict)]
    [InlineData(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal)]
    public void An_order_that_marked_records_is_verified_and_kept_whole_and_can_still_be_lifted(string kind, string disposition)
    {
        var order = CarriedOut(kind, disposition);
        if (order.LettersOwed.Count > 0)
            Send(order, CourtOrders.SealingVerifiedLetter);
        Verify(order);

        Assert.Equal(CourtOrders.Verified, order.Status);
        Assert.False(order.IsReduced);
        Assert.Equal(Subject, order.SubjectName);
        Assert.Equal("EX-2026-114", order.CauseNumber);
        Assert.Equal(4177, Assert.Single(order.ScopeLines).RecordNumber);
        Assert.Single(order.SetAsides);

        order.EnsureVersion(order.ContentVersion);
        order.AskLift("Order of 3 March 2027.", Clerk, Later);
        order.ConfirmLift(Supervisor, true, Guid.NewGuid(), Later);
        Assert.True(order.IsLifted);
        Assert.Equal("court-order.status", Code(() => Verify(order)));
    }

    [Fact]
    public void A_sealing_order_lifted_before_its_letter_went_owes_none_and_waits_for_no_record()
    {
        var order = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal);
        order.AskLift("Order of 3 March 2027.", Clerk, Later);
        order.ConfirmLift(Supervisor, true, Guid.NewGuid(), Later);

        Assert.Empty(order.LettersOwed);
        Assert.Equal(CourtOrders.LetterCode, Code(() => Send(order, CourtOrders.SealingVerifiedLetter)));
        Verify(order, undecided: 2);
        Assert.Equal(CourtOrders.Verified, order.Status);
    }

    // ---- Records found since ----

    private static CourtOrderRecordRef Found(string type = CourtOrders.ArrestRecord) => new(type, Guid.NewGuid(), 512);

    [Fact]
    public void A_record_found_since_is_set_aside_without_opening_the_scope_and_can_be_decided_again()
    {
        var order = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal);
        var (scope, version, found) = (order.ScopeVersion, order.ContentVersion, Found());
        order.SetAsideFoundSince([found], CourtOrders.DifferentPerson, null, Clerk, Later);

        Assert.Equal((scope, CourtOrders.CarriedOut), (order.ScopeVersion, order.Status));
        Assert.NotEqual(version, order.ContentVersion);
        Assert.Equal(2, order.SetAsides.Count);
        order.SetAsideFoundSince([found], CourtOrders.NotCoveredByOrder, "Heard in the municipal court.", Clerk, Later.AddHours(1));
        Assert.Equal(CourtOrders.NotCoveredByOrder, order.SetAsides.Single(a => a.RecordId == found.RecordId).Reason);
        Assert.Equal(2, order.SetAsides.Count);
        Assert.All(order.DomainEvents, e => Assert.Equal("records found since the order was carried out set aside", Assert.IsType<CourtOrderChangedDomainEvent>(e).What));
    }

    [Fact]
    public void What_was_decided_before_the_order_was_carried_out_stays_and_a_reason_is_asked_as_before()
    {
        var order = CarriedOut(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Seal);
        var before = Assert.Single(order.SetAsides);
        Assert.Equal("court-order.set-aside", Code(() => order.SetAsideFoundSince(
            [Found(), new CourtOrderRecordRef(before.RecordType, before.RecordId, before.RecordNumber)], CourtOrders.DifferentPerson, null, Clerk, Later)));
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal("court-order.record", Code(() => order.SetAsideFoundSince(
            [new CourtOrderRecordRef(line.RecordType, line.RecordId, null)], CourtOrders.DifferentPerson, null, Clerk, Later)));
        Assert.Equal("court-order.note", Code(() => order.SetAsideFoundSince([Found()], CourtOrders.NotCoveredByOrder, " ", Clerk, Later)));
        Assert.Equal("court-order.set-aside", Code(() => order.SetAsideFoundSince([Found()], "Because", null, Clerk, Later)));
        Assert.Equal(CourtOrders.NotCoveredByOrder, Assert.Single(order.SetAsides).Reason);
    }

    [Fact]
    public void Records_are_set_aside_as_found_since_only_between_the_carry_out_and_the_verification()
    {
        var open = Log();
        Assert.Equal("court-order.status", Code(() => open.SetAsideFoundSince([Found()], CourtOrders.DifferentPerson, null, Clerk, Later)));
        var verified = CarriedOut(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict);
        Verify(verified);
        Assert.Equal("court-order.status", Code(() => verified.SetAsideFoundSince([Found()], CourtOrders.DifferentPerson, null, Clerk, Later)));
        // The scope's own step stays closed once the order was carried out.
        var carriedOut = CarriedOut(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict);
        Assert.Equal("court-order.status", Code(() => carriedOut.SetAside([Found()], CourtOrders.DifferentPerson, null, Clerk, Later)));
    }

    // ---- The reduction ----

    private static CourtOrder Reduced(bool keeps = false)
    {
        var order = CarriedOut(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, CourtOrders.Obliterate);
        Send(order, CourtOrders.ReturnOfRecordsLetter);
        Send(order, CourtOrders.ObliterationLetter);
        Verify(order, keeps: keeps);
        return order;
    }

    [Fact]
    public void A_verified_order_to_destroy_forgets_the_person_and_keeps_what_was_done()
    {
        var order = Reduced();

        Assert.True(order.IsReduced);
        Assert.Equal(string.Empty, order.SubjectName);
        Assert.Null(order.SubjectDateOfBirth);
        Assert.Equal((null, null, null, null), (order.Court, order.CauseNumber, order.County, order.Authority));
        Assert.Equal((null, null, null), (order.SignedOn, order.FinalOn, order.HearingOn));
        Assert.Equal((null, null, null, null), (order.DueNote, order.ClosedNote, order.HoldNote, order.ProposedNote));
        Assert.Empty(order.Matters);
        Assert.Empty(order.SetAsides);

        Assert.Equal(("CO-2026-000007", CourtOrderKinds.TexasExpunction, CourtOrders.Remove), (order.DisplayNumber, order.KindCode, order.Effect));
        Assert.Equal((Received, CourtOrders.FromCourt, CourtOrders.CertifiedMail), (order.ReceivedOn, order.ReceivedFrom, order.ReceivedBy));
        Assert.Equal(Received.AddDays(20), order.DueOn);
        Assert.Equal((Clerk, Supervisor, Supervisor), (order.ScopedByUserId, order.ConfirmedByUserId, order.CarriedOutByUserId));
        Assert.Equal((Now, Later), (order.CarriedOutAtUtc, order.ClosedAtUtc));
        Assert.Equal(2, order.Letters.Count);
        Assert.Empty(order.PossibleLetters);
    }

    [Fact]
    public void A_line_keeps_what_the_journal_is_compared_with_and_nothing_of_the_person()
    {
        foreach (var (kind, disposition, type) in new[]
        {
            (CourtOrderKinds.TexasExpunction, CourtOrders.Remove, CourtOrders.ArrestRecord),
            (CourtOrderKinds.TexasExpunction, CourtOrders.Obliterate, CourtOrders.IncidentRecord),
            (CourtOrderKinds.TexasExpunctionIdentity, CourtOrders.ReIdentify, CourtOrders.ArrestRecord),
        })
        {
            var order = Log(kind);
            Add(order, disposition, type);
            CarryOut(order);
            var line = Assert.Single(order.ScopeLines);
            var kept = (line.Id, line.RecordType, line.RecordId, line.Disposition, line.DoneAtUtc, line.JournalEntryId);
            foreach (var letter in order.LettersOwed.ToList())
                Send(order, letter);
            Verify(order);

            Assert.True(order.IsReduced);
            Assert.Equal(kept, (line.Id, line.RecordType, line.RecordId, line.Disposition, line.DoneAtUtc, line.JournalEntryId));
            Assert.NotNull(line.JournalEntryId);
            Assert.True(line.WasRestricted && line.WasSealed);
            Assert.Equal((null, null, null, null), (line.RecordNumber, line.PersonNameId, line.Note, line.Instruction));
            Assert.Equal((null, null, null), (line.IdentityBasis, line.SubstituteNameId, line.ProtectionOrderNamedWrongPerson));
            Assert.Empty(line.Involvements);
            Assert.Empty(line.RowDecisions);
            Assert.Empty(line.NameFields);
        }
    }

    [Fact]
    public void The_court_and_the_cause_number_stay_where_the_agency_keeps_them_and_nothing_else_does()
    {
        var order = Reduced(keeps: true);
        Assert.Equal(("County Court at Law No. 2", "EX-2026-114"), (order.Court, order.CauseNumber));
        Assert.Equal((string.Empty, null, null), (order.SubjectName, order.County, order.SignedOn));
        Assert.Empty(order.Matters);

        var nothing = Closed(CourtOrders.NoRecords);
        Send(nothing, CourtOrders.NoRecordsLetter, keeps: true);
        Assert.Equal((true, "EX-2026-114", string.Empty), (nothing.IsReduced, nothing.CauseNumber, nothing.SubjectName));
    }

    /// <summary>Everything the order and its children hold as text, whatever is added to them later: the subject and what was typed must be nowhere.</summary>
    [Fact]
    public void Nothing_a_reduced_order_holds_says_whom_it_was_about()
    {
        var order = Log();
        order.Hold(CourtOrders.OtherHold, Typed, Clerk, Now);
        order.ReleaseHold();
        Add(order, CourtOrders.Remove);
        CarryOut(order);
        Send(order, CourtOrders.ReturnOfRecordsLetter);
        Assert.Contains(Texts(order), t => t.Contains("Quillfeather"));
        Verify(order);

        var left = Texts(order);
        Assert.DoesNotContain(left, t => t.Contains("Quillfeather") || t.Contains("EX-2026") || t.Contains("County") || t.Contains("CR-2025") || t.Contains("Adviser") || t.Contains("9001"));
        Assert.All(order.DomainEvents, e => Assert.True(e is CourtOrderChangedDomainEvent or CourtOrderStatusChangedDomainEvent));
        // The trail has the steps, and no row that only an order that takes records away gets (D25).
        Assert.Equal(["letter recorded as sent"], order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));
    }

    private static List<string> Texts(CourtOrder order)
    {
        var found = new List<string>();
        void Read(object holder)
        {
            foreach (var property in holder.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
            {
                if (property.Name == nameof(CourtOrder.DomainEvents))
                    continue;
                switch (property.GetValue(holder))
                {
                    case string text:
                        found.Add(text);
                        break;
                    case System.Collections.IEnumerable children when children.Cast<object>().Any(c => c.GetType().Namespace == typeof(CourtOrder).Namespace):
                        foreach (var child in children)
                            Read(child);
                        break;
                }
            }
        }
        Read(order);
        return found;
    }

    [Fact]
    public void A_reduced_order_keeps_the_internal_id_of_a_case_it_left_on_a_report_and_nothing_that_was_said_of_it()
    {
        var order = Log();
        Add(order, CourtOrders.Obliterate, CourtOrders.IncidentRecord);
        var (left, elsewhere) = (Guid.NewGuid(), Guid.NewGuid());
        order.SetAside([new(CourtOrders.CaseRecord, left, null), new(CourtOrders.CaseRecord, elsewhere, null)], CourtOrders.OtherSetAside, Typed, Clerk, Now);
        CarryOut(order);
        Send(order, CourtOrders.ObliterationLetter);
        order.Verify(0, false, CourtOrderReduction.Of(false) with { CasesLeft = new HashSet<Guid> { left } }, Supervisor, Later);

        var kept = Assert.Single(order.SetAsides);
        Assert.Equal((CourtOrders.CaseRecord, left, null, CourtOrders.NotCoveredByOrder, null), (kept.RecordType, kept.RecordId, kept.RecordNumber, kept.Reason, kept.Note));
    }

    [Fact]
    public void An_order_that_found_no_records_is_reduced_once_its_letter_went()
    {
        var owed = Closed(CourtOrders.NoRecords);
        Assert.Equal([CourtOrders.WaitsForLetters], owed.VerificationWaitsFor(0, false));
        Assert.Equal(CourtOrders.LetterCode, Code(() => Verify(owed)));
        Assert.False(owed.IsReduced);
        Send(owed, CourtOrders.NoRecordsLetter);
        Assert.Equal((CourtOrders.NoRecords, true, string.Empty), (owed.Status, owed.IsReduced, owed.SubjectName));
        Assert.Equal((Now, Supervisor), (owed.ClosedAtUtc, owed.ClosedByUserId));
        // The trail says that this letter ended the order, and so who did and when; and not that the person was forgotten.
        Assert.Equal(["letter recorded as sent", "ended"], owed.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));

        var unknown = Closed(CourtOrders.CannotIdentify);
        Send(unknown, CourtOrders.CannotIdentifyLetter);
        Assert.Equal(["letter recorded as sent"], unknown.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));
    }

    [Fact]
    public void An_order_that_found_no_records_and_owes_no_letter_is_reduced_by_its_letter_or_by_whoever_ends_it()
    {
        var ended = Closed(CourtOrders.NoRecords, CourtOrderKinds.TexasExpunction);
        Assert.False(ended.IsReduced);
        Assert.Equal(Subject, ended.SubjectName);
        Verify(ended);
        Assert.Equal(["ended"], ended.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What));
        // Ending it is not a second close: who confirmed it, and when, stay.
        Assert.Equal((CourtOrders.NoRecords, true, Now), (ended.Status, ended.IsReduced, ended.ClosedAtUtc));

        var told = Closed(CourtOrders.NoRecords, CourtOrderKinds.GenericRemove);
        Send(told, CourtOrders.NoRecordsLetter);
        Assert.True(told.IsReduced);
    }

    [Theory]
    [InlineData(CourtOrders.NoRecords, CourtOrderKinds.TexasNondisclosure)]
    [InlineData(CourtOrders.CannotIdentify, CourtOrderKinds.TexasJuvenileSealing)]
    [InlineData(CourtOrders.Withdrawn, CourtOrderKinds.TexasExpunction)]
    public void An_order_that_says_why_nothing_was_done_is_never_reduced(string outcome, string kind)
    {
        var order = Closed(outcome, kind);
        foreach (var letter in order.PossibleLetters.ToList())
            Send(order, letter);
        Assert.Equal("court-order.status", Code(() => Verify(order)));
        Assert.Equal((false, Subject, Typed), (order.IsReduced, order.SubjectName, order.ClosedNote));
    }

    [Fact]
    public void A_record_the_order_lets_the_agency_keep_stays_whole_on_an_order_that_is_reduced()
    {
        var order = Log();
        Add(order, CourtOrders.Remove);
        var closed = Add(order, CourtOrders.Retain, closed: true);
        var inUse = Add(order, CourtOrders.Retain, closed: false);
        CarryOut(order);
        Send(order, CourtOrders.ReturnOfRecordsLetter);
        var (person, removed) = (Guid.NewGuid(), order.ScopeLines.Single(l => l.Disposition == CourtOrders.Remove).Id);
        order.Verify(0, false, new CourtOrderReduction(false, new Dictionary<Guid, Guid> { [closed] = person, [inUse] = person, [removed] = person }), Supervisor, Later);

        Assert.Equal(string.Empty, order.SubjectName);
        var line = order.ScopeLines.Single(l => l.Id == closed);
        Assert.Equal((4177L, "Paragraph 6 of the order.", "The person is charged again."), (line.RecordNumber, line.Note, line.LiftCondition));
        Assert.Equal(person, line.PersonNameId);
        Assert.True(line.KeepsClosed && order.HoldsSeal(line));
        var used = order.ScopeLines.Single(l => l.Id == inUse);
        Assert.Equal((4177L, "Paragraph 6 of the order.", null), (used.RecordNumber, used.Note, used.PersonNameId));
        Assert.Null(order.ScopeLines.Single(l => l.Id == removed).PersonNameId);
    }

    [Fact]
    public void The_steps_of_a_retained_record_go_on_after_the_order_is_reduced_and_its_end_forgets_the_person()
    {
        var order = Log(CourtOrderKinds.GenericRemove);
        var closed = Add(order, CourtOrders.Retain, closed: true);
        CarryOut(order);
        order.Verify(0, false, new CourtOrderReduction(false, new Dictionary<Guid, Guid> { [closed] = Guid.NewGuid() }), Supervisor, Later);
        Assert.True(order.IsReduced);
        AssertLaw("Sec. 9 of the example code");

        order.EnsureRetainedLineVersion(order.ContentVersion);
        Assert.Throws<RecordVersionConflictException>(() => order.EnsureRetainedLineVersion(Guid.NewGuid()));
        order.SetRetainedLineReview(closed, new DateOnly(2029, 1, 1), false);
        order.AskRetainedLineEnd(closed, CourtOrders.EndedAsLifted, "Charged again under 27-0312.", Clerk, Later);
        order.CancelRetainedLineEnd(closed);
        order.AskRetainedLineEnd(closed, CourtOrders.EndedAsLifted, "Charged again under 27-0312.", Clerk, Later);
        order.ConfirmRetainedLineEnd(closed, Supervisor, true, Guid.NewGuid(), Later);

        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((CourtOrders.EndedAsLifted, null), (line.EndedAs, line.PersonNameId));
        Assert.Equal(("Paragraph 6 of the order.", "Charged again under 27-0312."), (line.Note, line.EndAuthority));
        AssertLaw(null);

        // The prints of the closed record name the law it is closed by, which only the order has where no state defines its kind.
        void AssertLaw(string? law) => Assert.Equal(law, order.Authority);
    }

    [Fact]
    public void A_reduced_order_takes_no_change()
    {
        var order = Reduced();
        var line = order.ScopeLines[0].Id;
        var refusals = new Dictionary<string, Action>
        {
            ["version"] = () => order.EnsureVersion(order.ContentVersion),
            ["any version"] = () => order.EnsureVersion(null),
            ["letter"] = () => Send(order, CourtOrders.CertificateLetter),
            ["print"] = () => order.EnsureLetterPossible(CourtOrders.CertificateLetter, 0, false),
            ["certificate"] = () => order.EnsureCertificatePossible(false),
            ["verify"] = () => Verify(order),
            ["found since"] = () => order.SetAsideFoundSince([Found()], CourtOrders.DifferentPerson, null, Clerk, Later),
        };
        Assert.All(refusals, r => Assert.Equal(CourtOrders.ReducedCode, Code(r.Value)));

        // Every other step asks where the order stands, and refuses for that.
        Action[] steps =
        [
            () => order.Update(new CourtOrderDetails("A", "B", null, null, null, "C", null, null, false), null, Today),
            () => order.ReceiveOrder(new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.Fax), 30, Today, Clerk, Later),
            () => order.CorrectReceipt(new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.Fax), 30, Today),
            () => order.SetDueOn(Today, Typed),
            () => order.AddMatter(new CourtOrderMatterDetails("Theft", null, null, null, null, null), Today),
            () => Add(order, CourtOrders.Remove),
            () => order.RemoveScopeLine(line),
            () => order.SetAside([Found()], CourtOrders.DifferentPerson, null, Clerk, Later),
            () => order.DeclareScopeComplete(Clerk, Later, 0),
            () => order.ReopenScope(),
            () => order.Hold(CourtOrders.OtherHold, Typed, Clerk, Later),
            () => order.ProposeClose(CourtOrders.Withdrawn, Typed, Clerk, Later, 0),
            () => order.AskLift("Later order", Clerk, Later),
        ];
        Assert.All(steps, s => Assert.Throws<DomainException>(s));
        Assert.Equal(string.Empty, order.SubjectName);
        Assert.Empty(order.Matters);
    }
}
