using Authority.Records.Testing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>
/// Roadmap 1.11 PR 3a: the evidence item and its chain of custody (D1 to D9, D12, D25). Every act from every status, allowed and
/// refused; pending hand-offs received only by their receiver and withdrawn only by their giver; witnesses, receivers and approvers
/// as second persons; corrections and what they may not set aside; occurred-time order and late entries; values fixed at
/// acceptance; the class at intake raised by the item's facts. After every event the item's columns are compared with the state
/// replayed from its chain (D25): <see cref="Harness.Do"/> checks it each time.
/// </summary>
public sealed class EvidenceItemTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static readonly EvidencePerson Officer = new(Guid.NewGuid(), "Officer Ortiz", "ORT-7");
    private static readonly EvidencePerson Witness = new(Guid.NewGuid(), "Officer Wade", "2345");
    private static readonly EvidencePerson Custodian = new(Guid.NewGuid(), "Tech Cole", "E-7");
    private static readonly EvidencePerson Custodian2 = new(Guid.NewGuid(), "Tech Diaz", null);
    private static readonly EvidencePerson Approver = new(Guid.NewGuid(), "Sgt. Price", "88");
    private static readonly EvidencePerson Detective = new(Guid.NewGuid(), "Det. Lane", "D-4");
    private static readonly EvidenceOutsideParty Lab = new("DPS-LAB", "Analyst Kim", "L-55");

    private static readonly EvidencePlace DropLocker = new(Guid.NewGuid(), "MAIN Main property room / DROP-1 Drop locker 1", IsTemporary: true, IsActive: true);
    private static readonly EvidencePlace ShelfA = new(Guid.NewGuid(), "MAIN Main property room / SHELF-A Shelf A", IsTemporary: false, IsActive: true);
    private static readonly EvidencePlace ShelfB = new(Guid.NewGuid(), "MAIN Main property room / SHELF-B Shelf B", IsTemporary: false, IsActive: true);
    private static readonly EvidencePlace OldShelf = new(Guid.NewGuid(), "MAIN Main property room / OLD Old shelf", IsTemporary: false, IsActive: false);

    private static readonly DateTime Start = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Due = new(2026, 12, 20);

    private static readonly EvidenceStateRules NoStateRules = new([], RecordsPawnshop: false, RecordedStolen: false);

    private static ReportPropertySnapshot Copy()
    {
        var item = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07",
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "SN-1",
            Description = "Black backpack",
        });
        return ReportPropertySnapshot.Of(item, Officer.UserId);
    }

    private static EvidenceIntake Intake(
        string retentionClass = EvidenceRetentionClasses.General,
        EvidencePackage? package = null,
        EvidenceStateRules? rules = null,
        EvidenceSeizureBasis? basis = null,
        bool? pawnshop = null,
        string tag = "EV-2026-000001") =>
        new(Jurisdiction, Agency, tag, Guid.NewGuid(), InvolvementOwnerTypes.Incident, Guid.NewGuid(), 1, Copy(),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, "GeneralEvidence", retentionClass, basis, pawnshop),
            rules ?? NoStateRules,
            package ?? new EvidencePackage(1, "BAG", "S-100", null, null, null),
            Notes: "  kept dry ");

    /// <summary>
    /// One item and its chain, with a clock that moves a minute per act. <see cref="Do"/> records an act and compares the item's
    /// columns with the replayed chain; <see cref="Refused"/> asserts a refusal and that nothing changed.
    /// </summary>
    private sealed class Harness
    {
        public EvidenceItem Item { get; }
        public List<EvidenceCustodyEvent> Chain { get; } = [];
        public DateTime Now { get; private set; }

        public Harness(EvidenceIntake? intake = null, EvidenceDropOff? dropOff = null, EvidencePerson? witness = null)
        {
            Now = Start;
            var (item, submitted) = EvidenceItem.TakeIn(intake ?? Intake(), dropOff ?? EvidenceDropOff.IntoLocation(DropLocker), witness,
                new EvidenceAct(Officer, Now));
            Item = item;
            Chain.Add(submitted);
            AssertReplayMatches();
            Now = Now.AddMinutes(1);
        }

        public EvidenceAct By(EvidencePerson person, string? reason = null, DateTime? occurred = null) => new(person, Now, occurred, reason);

        public EvidenceCustodyEvent Do(Func<EvidenceItem, EvidenceCustodyEvent> act)
        {
            var e = act(Item);
            Chain.Add(e);
            AssertReplayMatches();
            Now = Now.AddMinutes(1);
            return e;
        }

        public DomainException Refused(string code, Func<EvidenceItem, EvidenceCustodyEvent> act)
        {
            var before = Item.State;
            var refusal = Assert.Throws<DomainException>(() => act(Item));
            Assert.Equal(code, refusal.Code);
            Assert.Equal(before, Item.State);
            return refusal;
        }

        public void AssertReplayMatches()
        {
            var replay = EvidenceChainReplay.Replay(Chain);
            Assert.True(replay.Succeeded, $"{replay.Code} at {replay.FailedSequence}: {replay.Message}");
            Assert.Equal(Item.State, replay.State);
            Assert.Equal(Enumerable.Range(1, Chain.Count), Chain.Select(e => e.Sequence));
        }

        public EvidenceCustodyEvent Last => Chain[^1];

        public void Wait(TimeSpan time) => Now = Now.Add(time);

        // Statuses reached the ordinary way.
        public Harness Accepted()
        {
            Do(i => i.Accept(ShelfA, i.Package, sealIntact: true, By(Custodian)));
            return this;
        }

        public Harness InTransitToDetective()
        {
            Accepted();
            Do(i => i.CheckOut(Detective, "COURT", Due, By(Custodian)));
            return this;
        }

        public Harness WithDetective()
        {
            InTransitToDetective();
            var handOff = Last;
            Do(i => i.Receive(handOff, By(Detective)));
            return this;
        }

        public Harness AtLab()
        {
            Accepted();
            Do(i => i.CheckOut(Lab, "LAB", Due, "LAB-26-0042", By(Custodian)));
            return this;
        }

        public Harness Missing()
        {
            Accepted();
            var report = Do(i => i.ReportMissing(By(Custodian, "Not on shelf A at the count.")));
            Do(i => i.ConfirmMissing(report, By(Approver)));
            return this;
        }
    }

    // ------------------------------------------------------------------
    // Intake (D1 to D5)
    // ------------------------------------------------------------------

    [Fact]
    public void Intake_into_a_drop_locker_makes_the_item_and_its_first_event_naming_the_officer_and_the_locker_as_they_were()
    {
        var h = new Harness();
        var item = h.Item;
        var submitted = Assert.Single(h.Chain);

        Assert.Equal((EvidenceStatus.Submitted, DropLocker.Id, (Guid?)null, "EV-2026-000001", "kept dry", 1),
            (item.Status, item.LocationId, item.HolderUserId, item.TagNumber, item.Notes, item.LastSequence));
        Assert.Equal((Officer.UserId, "Officer Ortiz", "ORT-7", Start), (item.SubmittedByUserId, item.SubmittedByName, item.SubmittedByNumber, item.SubmittedAtUtc));
        Assert.Equal("Black backpack", item.IntakeCopy.Description);

        Assert.Equal((EvidenceCustodyKind.Submitted, 1, Start, Start, false), (submitted.Kind, submitted.Sequence, submitted.OccurredAtUtc, submitted.RecordedAtUtc, submitted.IsLateEntry));
        Assert.Equal((Officer.UserId, "Officer Ortiz", "ORT-7"), (submitted.RecordedByUserId, submitted.RecordedByName, submitted.RecordedByNumber));
        Assert.Equal((Officer.UserId, "Officer Ortiz"), (submitted.FromUserId, submitted.FromUserName));
        Assert.Equal((DropLocker.Id, DropLocker.Path), (submitted.ToLocationId, submitted.ToLocationPath));
        Assert.Equal(new EvidencePackage(1, "BAG", "S-100", null, null, null), submitted.NewPackage);
        Assert.Null(submitted.OldPackage);
        Assert.Equal(item.Classification, submitted.NewClassification);
        Assert.Equal((item.Id, Agency, Jurisdiction), (submitted.EvidenceItemId, submitted.AgencyId, submitted.JurisdictionId));
    }

    [Fact]
    public void Intake_raises_the_item_taken_in_then_its_first_custody_event_carrying_ids_and_codes_only()
    {
        var h = new Harness();
        var events = h.Item.DomainEvents.ToList();

        Assert.Collection(events,
            e => Assert.Equal((h.Item.Id, Agency, "EV-2026-000001", "Evidence", "General"),
                Fields(Assert.IsType<EvidenceItemTakenInDomainEvent>(e))),
            e =>
            {
                var recorded = Assert.IsType<EvidenceCustodyEventRecordedDomainEvent>(e);
                Assert.Equal((h.Chain[0].Id, 1, "Submitted", (Guid?)DropLocker.Id), (recorded.CustodyEventId, recorded.Sequence, recorded.Kind, recorded.ToLocationId));
            });
        foreach (var e in events)
        {
            IdentifierLeakAssert.NotInText(e.ToString()!, "Ortiz", "ORT-7", "kept dry", "Drop locker", "S-100");
        }

        static (Guid, Guid, string, string, string) Fields(EvidenceItemTakenInDomainEvent t) =>
            (t.EvidenceItemId, t.AgencyId, t.TagNumber, t.CustodyReason, t.RetentionClass);
    }

    [Fact]
    public void Intake_refuses_a_bad_tag_report_or_storage_location()
    {
        Assert.Equal("evidence.tag", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(tag: "LOC:A1"), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.report", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake() with { OwnerType = "Case" }, EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.submit.storage", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(), EvidenceDropOff.IntoLocation(ShelfA), null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.submit.self", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(), EvidenceDropOff.ToCustodian(Officer), null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.witness.self", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(), EvidenceDropOff.IntoLocation(DropLocker), Officer, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.tag", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(tag: "EV1"), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
    }

    [Fact]
    public void A_pre_printed_tag_is_upper_cased()
    {
        var (item, _) = EvidenceItem.TakeIn(Intake(tag: " ev-77-a "), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start));
        Assert.Equal("EV-77-A", item.TagNumber);
    }

    [Fact]
    public void Handed_to_a_named_custodian_only_that_custodian_accepts_or_rejects_it_and_the_submitter_holds_it_meanwhile()
    {
        var h = new Harness(dropOff: EvidenceDropOff.ToCustodian(Custodian));
        Assert.Equal((EvidenceStatus.Submitted, Officer.UserId, Custodian.UserId, (Guid?)null),
            (h.Item.Status, h.Item.HolderUserId, h.Item.PendingReceiverUserId, h.Item.LocationId));

        h.Refused("evidence.accept.not-named", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian2)));
        h.Refused("evidence.reject.not-named", i => i.Reject(h.By(Custodian2, "Unsealed")));
        var accepted = h.Do(i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));

        Assert.Equal((Officer.UserId, "Officer Ortiz"), (accepted.FromUserId, accepted.FromUserName));
        Assert.Equal((EvidenceStatus.InStorage, ShelfA.Id, (Guid?)null, (Guid?)null), (h.Item.Status, h.Item.LocationId, h.Item.HolderUserId, h.Item.PendingReceiverUserId));
    }

    [Fact]
    public void A_custodian_never_accepts_their_own_submission_and_accepts_only_into_an_active_storage_location()
    {
        var (item, submitted) = EvidenceItem.TakeIn(Intake(), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Custodian, Start));
        Assert.Equal("evidence.accept.own", Assert.Throws<DomainException>(() =>
            item.Accept(ShelfA, item.Package, true, new EvidenceAct(Custodian, Start.AddMinutes(1)))).Code);

        var h = new Harness();
        h.Refused("evidence.location.temporary", i => i.Accept(DropLocker, i.Package, true, h.By(Custodian)));
        h.Refused("evidence.location.inactive", i => i.Accept(OldShelf, i.Package, true, h.By(Custodian)));
        Assert.Equal(EvidenceCustodyKind.Submitted, submitted.Kind);
    }

    [Fact]
    public void An_intake_witness_confirms_in_their_own_session_before_the_item_is_accepted()
    {
        var h = new Harness(witness: Witness);
        Assert.Equal((Witness.UserId, (DateTime?)null), (h.Item.IntakeWitnessUserId, h.Item.IntakeWitnessConfirmedAtUtc));
        Assert.Equal((Witness.UserId, "Officer Wade", "2345"), (h.Chain[0].WitnessUserId, h.Chain[0].WitnessName, h.Chain[0].WitnessNumber));

        h.Refused("evidence.accept.witness", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
        var submitted = h.Chain[0];
        h.Refused("evidence.witness.not-named", i => i.ConfirmWitness(submitted, h.By(Custodian)));

        var confirmed = h.Do(i => i.ConfirmWitness(submitted, h.By(Witness)));
        Assert.Equal((EvidenceCustodyKind.WitnessConfirmed, (Guid?)submitted.Id), (confirmed.Kind, confirmed.RefersToEventId));
        Assert.Equal(confirmed.OccurredAtUtc, h.Item.IntakeWitnessConfirmedAtUtc);

        h.Refused("evidence.answer.nothing", i => i.ConfirmWitness(submitted, h.By(Witness)));
        h.Do(i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
    }

    [Fact]
    public void Acceptance_fixes_the_values_with_the_old_and_new_on_its_event_and_after_that_only_a_witnessed_recount_changes_them()
    {
        var h = new Harness();
        var corrected = new EvidencePackage(2, "BOX", "S-101", null, null, null);
        var accepted = h.Do(i => i.Accept(ShelfA, corrected, sealIntact: false, h.By(Custodian)));

        Assert.Equal((new EvidencePackage(1, "BAG", "S-100", null, null, null), corrected, (bool?)false),
            (accepted.OldPackage, accepted.NewPackage, accepted.SealIntact));
        Assert.Equal(corrected, h.Item.Package);

        var recount = h.Do(i => i.Recount(corrected with { Quantity = 3 }, Witness, h.By(Custodian)));
        Assert.Equal(2, h.Item.Quantity);
        Assert.Equal((Witness.UserId, recount.Id), (h.Item.PendingWitnessUserId, h.Item.PendingWitnessEventId));
        h.Refused("evidence.recount.pending", i => i.Reseal(corrected with { SealNumber = "S-200" }, Witness, h.By(Custodian)));
        h.Refused("evidence.witness.not-named", i => i.ConfirmWitness(recount, h.By(Custodian2)));

        h.Do(i => i.ConfirmWitness(recount, h.By(Witness)));
        Assert.Equal(3, h.Item.Quantity);
        Assert.Null(h.Item.PendingWitnessEventId);
    }

    [Fact]
    public void A_recount_changes_counts_and_a_reseal_the_packaging_and_seal_each_with_a_second_person()
    {
        var h = new Harness().Accepted();
        var package = h.Item.Package;
        h.Refused("evidence.recount.seal", i => i.Recount(package with { SealNumber = "S-9" }, Witness, h.By(Custodian)));
        h.Refused("evidence.reseal.count", i => i.Reseal(package with { Quantity = 5 }, Witness, h.By(Custodian)));
        h.Refused("evidence.recount.same", i => i.Recount(package, Witness, h.By(Custodian)));
        h.Refused("evidence.witness.self", i => i.Recount(package with { Quantity = 5 }, Custodian, h.By(Custodian)));

        var reseal = h.Do(i => i.Reseal(package with { PackagingCode = "BOX", SealNumber = "s-9" }, Witness, h.By(Custodian)));
        Assert.Equal("S-9", reseal.NewSealNumber);
        h.Do(i => i.ConfirmWitness(reseal, h.By(Witness)));
        Assert.Equal(("BOX", "S-9"), (h.Item.PackagingCode, h.Item.SealNumber));
    }

    [Fact]
    public void A_rejection_sends_it_back_to_the_submitter_with_a_reason_and_the_submitter_submits_it_again()
    {
        var h = new Harness(witness: Witness);
        h.Refused("evidence.reason-required", i => i.Reject(h.By(Custodian)));
        h.Refused("evidence.reject.own", i => i.Reject(h.By(Officer, "Mine")));

        var rejected = h.Do(i => i.Reject(h.By(Custodian, "Seal broken")));
        Assert.Equal((EvidenceStatus.Submitted, (Guid?)null, (Guid?)Officer.UserId, "Officer Ortiz"),
            (h.Item.Status, h.Item.LocationId, h.Item.HolderUserId, h.Item.HolderUserName));
        Assert.Equal(("Seal broken", (Guid?)Officer.UserId, (Guid?)DropLocker.Id), (rejected.Reason, rejected.ToUserId, rejected.FromLocationId));
        h.Refused("evidence.reject.status", i => i.Reject(h.By(Custodian, "Again")));

        // The witness never confirmed: it is submitted again, not taken in person.
        h.Refused("evidence.accept.witness", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
        h.Refused("evidence.resubmit.submitter", i => i.Resubmit(EvidenceDropOff.IntoLocation(DropLocker), i.Package, Witness, h.By(Custodian)));
        var again = h.Do(i => i.Resubmit(EvidenceDropOff.IntoLocation(DropLocker), i.Package with { SealNumber = "S-300" }, Witness, h.By(Officer)));
        Assert.Equal(("S-100", "S-300"), (again.OldSealNumber, again.NewSealNumber));
        h.Do(i => i.ConfirmWitness(again, h.By(Witness)));
        h.Do(i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
        Assert.Equal("S-300", h.Item.SealNumber);
    }

    [Fact]
    public void A_rejected_witnessed_submission_is_witnessed_again_before_it_is_accepted()
    {
        var h = new Harness(witness: Witness);
        h.Do(i => i.ConfirmWitness(h.Chain[0], h.By(Witness)));
        h.Do(i => i.Reject(h.By(Custodian, "Recount the cash")));
        Assert.Null(h.Item.IntakeWitnessConfirmedAtUtc);
        h.Refused("evidence.accept.witness", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
    }

    [Fact]
    public void The_submitted_time_is_when_the_server_recorded_it_not_an_entered_time()
    {
        var recorded = Start.AddHours(2);
        var (item, submitted) = EvidenceItem.TakeIn(Intake(), EvidenceDropOff.IntoLocation(DropLocker), null,
            new EvidenceAct(Officer, recorded, OccurredAtUtc: Start, Reason: "Entered after the scene"));
        Assert.Equal((Start, recorded, true), (submitted.OccurredAtUtc, submitted.RecordedAtUtc, submitted.IsLateEntry));
        Assert.Equal(recorded, item.SubmittedAtUtc);
    }

    [Fact]
    public void A_rejected_item_with_no_witness_may_be_accepted_from_the_submitter_in_person()
    {
        var h = new Harness();
        h.Do(i => i.Reject(h.By(Custodian, "Wrong bag")));
        var accepted = h.Do(i => i.Accept(ShelfA, i.Package with { PackagingCode = "BOX" }, true, h.By(Custodian)));
        Assert.Equal((Officer.UserId, "Officer Ortiz"), (accepted.FromUserId, accepted.FromUserName));
        Assert.Equal(EvidenceStatus.InStorage, h.Item.Status);
    }

    // ------------------------------------------------------------------
    // Hand-offs (D7)
    // ------------------------------------------------------------------

    [Fact]
    public void A_checkout_to_an_agency_user_waits_for_their_receipt_with_the_giver_responsible_and_only_they_receive_it()
    {
        var h = new Harness().InTransitToDetective();
        var handOff = h.Last;
        Assert.Equal((EvidenceStatus.InTransit, (Guid?)null, (Guid?)Custodian.UserId, (Guid?)Detective.UserId, (DateOnly?)Due),
            (h.Item.Status, h.Item.LocationId, h.Item.HolderUserId, h.Item.PendingReceiverUserId, h.Item.DueOn));
        Assert.Equal(("COURT", (DateOnly?)Due, (Guid?)ShelfA.Id, ShelfA.Path, (Guid?)Detective.UserId, "Det. Lane", "D-4"),
            (handOff.PurposeCode, handOff.DueOn, handOff.FromLocationId, handOff.FromLocationPath, handOff.ToUserId, handOff.ToUserName, handOff.ToUserNumber));

        h.Refused("evidence.receive.not-named", i => i.Receive(handOff, h.By(Custodian2)));
        h.Refused("evidence.move.status", i => i.Move(ShelfB, h.By(Custodian)));
        var received = h.Do(i => i.Receive(handOff, h.By(Detective)));

        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Detective.UserId, "Det. Lane", (Guid?)null), (h.Item.Status, h.Item.HolderUserId, h.Item.HolderUserName, h.Item.PendingReceiverUserId));
        Assert.Equal(((Guid?)handOff.Id, (Guid?)Custodian.UserId, "Tech Cole"), (received.RefersToEventId, received.FromUserId, received.FromUserName));
    }

    [Fact]
    public void Only_the_giver_withdraws_a_pending_hand_off_and_the_item_is_back_where_it_was()
    {
        var h = new Harness().InTransitToDetective();
        var handOff = h.Last;
        h.Refused("evidence.withdraw.giver", i => i.Withdraw(handOff, h.By(Custodian2)));
        var withdrawn = h.Do(i => i.Withdraw(handOff, h.By(Custodian)));

        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfA.Id, ShelfA.Path, (Guid?)null, (DateOnly?)null),
            (h.Item.Status, h.Item.LocationId, h.Item.LocationPath, h.Item.HolderUserId, h.Item.DueOn));
        Assert.Equal(((Guid?)ShelfA.Id, (Guid?)handOff.Id), (withdrawn.ToLocationId, withdrawn.RefersToEventId));
        h.Refused("evidence.answer.nothing", i => i.Receive(handOff, h.By(Detective)));
    }

    [Fact]
    public void A_holder_hands_over_only_what_they_hold_and_a_withdrawn_hand_over_leaves_it_with_them()
    {
        var h = new Harness().WithDetective();
        h.Refused("evidence.handover.holder", i => i.HandOver(Officer, h.By(Custodian)));
        h.Refused("evidence.handover.self", i => i.HandOver(Detective, h.By(Detective)));

        var handOff = h.Do(i => i.HandOver(Officer, h.By(Detective)));
        Assert.Equal((EvidenceStatus.InTransit, (Guid?)Detective.UserId, (Guid?)Officer.UserId, (DateOnly?)Due),
            (h.Item.Status, h.Item.HolderUserId, h.Item.PendingReceiverUserId, h.Item.DueOn));
        h.Refused("evidence.withdraw.giver", i => i.Withdraw(handOff, h.By(Custodian)));
        h.Do(i => i.Withdraw(handOff, h.By(Detective)));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Detective.UserId, (Guid?)null), (h.Item.Status, h.Item.HolderUserId, h.Item.PendingReceiverUserId));
    }

    [Fact]
    public void A_custodian_taking_it_out_themselves_has_it_at_once()
    {
        var h = new Harness().Accepted();
        h.Do(i => i.CheckOut(Custodian, "COURT", Due, h.By(Custodian)));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Custodian.UserId, (Guid?)null), (h.Item.Status, h.Item.HolderUserId, h.Item.PendingReceiverUserId));
    }

    [Fact]
    public void An_outside_party_has_it_at_once_with_a_due_date_and_its_reference_and_an_agency_user_records_its_return()
    {
        var h = new Harness().AtLab();
        var checkout = h.Last;
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)null, "DPS-LAB", "Analyst Kim", "L-55", (DateOnly?)Due),
            (h.Item.Status, h.Item.HolderUserId, h.Item.HolderPartyCode, h.Item.HolderPartyPersonName, h.Item.HolderPartyPersonNumber, h.Item.DueOn));
        Assert.Equal(("DPS-LAB", "Analyst Kim", "LAB-26-0042"), (checkout.ToPartyCode, checkout.ToPartyPersonName, checkout.ExternalReference));

        h.Refused("evidence.handover.holder", i => i.HandOver(Officer, h.By(Detective)));
        h.Do(i => i.ExtendCheckout(Due.AddDays(10), h.By(Custodian)));
        Assert.Equal(Due.AddDays(10), h.Item.DueOn);

        var back = h.Do(i => i.ReturnFromParty(h.By(Detective)));
        Assert.Equal(("DPS-LAB", (Guid?)Detective.UserId), (back.FromPartyCode, back.ToUserId));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Detective.UserId, (string?)null), (h.Item.Status, h.Item.HolderUserId, h.Item.HolderPartyCode));
    }

    [Fact]
    public void A_holder_hands_it_to_an_outside_party_only_with_a_due_date_and_a_custodian_checks_it_in_from_the_party()
    {
        var h = new Harness().WithDetective();
        h.Do(i => i.HandOver(Lab, null, Due.AddDays(3), "RCV-9", h.By(Detective)));
        Assert.Equal(("DPS-LAB", (DateOnly?)Due.AddDays(3)), (h.Item.HolderPartyCode, h.Item.DueOn));

        var checkedIn = h.Do(i => i.CheckIn(ShelfB, sealIntact: true, h.By(Custodian)));
        Assert.Equal(("DPS-LAB", (Guid?)ShelfB.Id, (bool?)true), (checkedIn.FromPartyCode, checkedIn.ToLocationId, checkedIn.SealIntact));
        Assert.Equal((EvidenceStatus.InStorage, (string?)null, (DateOnly?)null), (h.Item.Status, h.Item.HolderPartyCode, h.Item.DueOn));
    }

    [Fact]
    public void A_checkout_records_its_purpose_and_a_due_date_not_before_the_day_it_went_out()
    {
        var h = new Harness().Accepted();
        h.Refused("evidence.checkout.purpose", i => i.CheckOut(Detective, " ", Due, h.By(Custodian)));
        h.Refused("evidence.due", i => i.CheckOut(Detective, "COURT", new DateOnly(2026, 11, 1), h.By(Custodian)));
        h.Refused("evidence.extend.status", i => i.ExtendCheckout(Due, h.By(Custodian)));
    }

    // ------------------------------------------------------------------
    // Every act from every status
    // ------------------------------------------------------------------

    public enum Place { AwaitingAcceptance, BackWithSubmitter, InStorage, InTransit, WithUser, WithParty, Missing }

    public enum Act { Accept, Reject, Resubmit, Move, CheckOutToUser, CheckOutToParty, HandOverToUser, HandOverToParty, Receive, Withdraw, ReturnFromParty, CheckIn, Extend, Recount, Reseal, RequestReclassification, ReportMissing, Found }

    /// <summary>The acts each status takes (the table under "The evidence item and its chain"); every other is refused.</summary>
    private static readonly Dictionary<Place, Act[]> Allowed = new()
    {
        [Place.AwaitingAcceptance] = [Act.Accept, Act.Reject],
        [Place.BackWithSubmitter] = [Act.Accept, Act.Resubmit],
        [Place.InStorage] = [Act.Move, Act.CheckOutToUser, Act.CheckOutToParty, Act.Recount, Act.Reseal, Act.RequestReclassification, Act.ReportMissing],
        [Place.InTransit] = [Act.Receive, Act.Withdraw, Act.Extend, Act.RequestReclassification, Act.ReportMissing],
        [Place.WithUser] = [Act.HandOverToUser, Act.HandOverToParty, Act.CheckIn, Act.Extend, Act.Recount, Act.Reseal, Act.RequestReclassification, Act.ReportMissing],
        [Place.WithParty] = [Act.ReturnFromParty, Act.CheckIn, Act.Extend, Act.RequestReclassification, Act.ReportMissing],
        [Place.Missing] = [Act.Found],
    };

    public static TheoryData<Place, Act> EveryActFromEveryStatus()
    {
        var data = new TheoryData<Place, Act>();
        foreach (var place in Enum.GetValues<Place>())
            foreach (var act in Enum.GetValues<Act>())
                data.Add(place, act);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryActFromEveryStatus))]
    public void Each_act_is_taken_or_refused_from_each_status_as_the_table_says_and_a_refusal_changes_nothing(Place place, Act act)
    {
        var h = place switch
        {
            Place.AwaitingAcceptance => new Harness(),
            Place.BackWithSubmitter => Reject(new Harness()),
            Place.InStorage => new Harness().Accepted(),
            Place.InTransit => new Harness().InTransitToDetective(),
            Place.WithUser => new Harness().WithDetective(),
            Place.WithParty => new Harness().AtLab(),
            _ => new Harness().Missing(),
        };
        var handOff = h.Chain.LastOrDefault(e => e.Kind == EvidenceCustodyKind.CheckedOut) ?? h.Chain[0];
        var holder = h.Item.HolderUserId == Detective.UserId ? Detective : h.Item.HolderUserId == Officer.UserId ? Officer : Custodian;
        Func<EvidenceItem, EvidenceCustodyEvent> attempt = act switch
        {
            Act.Accept => i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)),
            Act.Reject => i => i.Reject(h.By(Custodian, "Torn")),
            Act.Resubmit => i => i.Resubmit(EvidenceDropOff.IntoLocation(DropLocker), i.Package, null, h.By(Officer)),
            Act.Move => i => i.Move(ShelfB, h.By(Custodian)),
            Act.CheckOutToUser => i => i.CheckOut(Officer, "COURT", Due, h.By(Custodian)),
            Act.CheckOutToParty => i => i.CheckOut(Lab, "LAB", Due, null, h.By(Custodian)),
            Act.HandOverToUser => i => i.HandOver(Officer, h.By(holder)),
            Act.HandOverToParty => i => i.HandOver(Lab, null, Due, null, h.By(holder)),
            Act.Receive => i => i.Receive(handOff, h.By(Detective)),
            Act.Withdraw => i => i.Withdraw(handOff, h.By(Custodian)),
            Act.ReturnFromParty => i => i.ReturnFromParty(h.By(Detective)),
            Act.CheckIn => i => i.CheckIn(ShelfB, true, h.By(Custodian)),
            Act.Extend => i => i.ExtendCheckout(Due.AddDays(7), h.By(Custodian)),
            Act.Recount => i => i.Recount(i.Package with { Quantity = 9 }, Witness, h.By(Custodian)),
            Act.Reseal => i => i.Reseal(i.Package with { SealNumber = "S-9" }, Witness, h.By(Custodian)),
            Act.RequestReclassification => i => i.RequestReclassification(i.Classification with { Reason = EvidenceCustodyReason.Safekeeping },
                NoStateRules, h.By(Custodian, "Not evidence after all")),
            Act.ReportMissing => i => i.ReportMissing(h.By(Custodian, "Not there")),
            _ => i => i.Found(ShelfB, h.By(Custodian)),
        };

        if (Allowed[place].Contains(act))
        {
            h.Do(attempt);
        }
        else
        {
            var before = h.Item.State;
            Assert.Throws<DomainException>(() => attempt(h.Item));
            Assert.Equal(before, h.Item.State);
            h.AssertReplayMatches();
        }

        static Harness Reject(Harness h)
        {
            h.Do(i => i.Reject(h.By(Custodian, "Torn")));
            return h;
        }
    }

    // ------------------------------------------------------------------
    // Reclassification (D2)
    // ------------------------------------------------------------------

    [Fact]
    public void A_reclassification_changes_nothing_until_someone_other_than_the_requester_confirms_it()
    {
        var h = new Harness().Accepted();
        var before = h.Item.Classification;
        var next = before with { Reason = EvidenceCustodyReason.Safekeeping, CategoryCode = "Jewelry" };

        h.Refused("evidence.reason-required", i => i.RequestReclassification(next, NoStateRules, h.By(Custodian)));
        h.Refused("evidence.reclassify.same", i => i.RequestReclassification(before, NoStateRules, h.By(Custodian, "No change")));
        var request = h.Do(i => i.RequestReclassification(next, NoStateRules, h.By(Custodian, "Owner identified")));
        Assert.Equal((before, next), (request.OldClassification, request.NewClassification));
        Assert.Equal(before, h.Item.Classification);
        h.Refused("evidence.reclassify.pending", i => i.RequestReclassification(next, NoStateRules, h.By(Custodian2, "Again")));

        h.Refused("evidence.reclassify.own", i => i.ConfirmReclassification(request, h.By(Custodian)));
        var confirmed = h.Do(i => i.ConfirmReclassification(request, h.By(Approver)));
        Assert.Equal((before, next, (Guid?)request.Id), (confirmed.OldClassification, confirmed.NewClassification, confirmed.RefersToEventId));
        Assert.Equal((EvidenceCustodyReason.Safekeeping, "Jewelry"), (h.Item.CustodyReason, h.Item.CategoryCode));
    }

    [Fact]
    public void A_reclassification_can_be_declined_with_a_reason_and_nothing_changes()
    {
        var h = new Harness().Accepted();
        var request = h.Do(i => i.RequestReclassification(i.Classification with { RetentionClass = EvidenceRetentionClasses.General, CategoryCode = "Other" },
            NoStateRules, h.By(Custodian, "Wrong category")));
        h.Refused("evidence.reason-required", i => i.RefuseReclassification(request, h.By(Approver)));
        h.Refused("evidence.reclassify.own", i => i.RefuseReclassification(request, h.By(Custodian, "Withdrawn")));
        h.Do(i => i.RefuseReclassification(request, h.By(Approver, "Category is right")));
        Assert.Equal(("GeneralEvidence", (Guid?)null), (h.Item.CategoryCode, h.Item.PendingReclassificationEventId));
        h.Refused("evidence.answer.nothing", i => i.ConfirmReclassification(request, h.By(Approver)));
    }

    [Fact]
    public void A_reclassification_that_would_leave_the_values_not_fitting_the_new_class_is_refused()
    {
        var drugs = new Harness(Intake(EvidenceRetentionClasses.Drugs, new EvidencePackage(1, "BAG", "S-1", null, 12.5m, "g"))).Accepted();
        drugs.Refused("evidence.reclassify.values", i => i.RequestReclassification(i.Classification with { RetentionClass = EvidenceRetentionClasses.Contraband },
            NoStateRules, drugs.By(Custodian, "Prohibited item")));

        var general = new Harness().Accepted();
        general.Refused("evidence.reclassify.values", i => i.RequestReclassification(i.Classification with { RetentionClass = EvidenceRetentionClasses.Currency },
            NoStateRules, general.By(Custodian, "It is cash")));
    }

    [Fact]
    public void A_reclassification_carries_the_values_the_new_class_records_and_the_confirmation_applies_them()
    {
        // Becoming Currency: the request carries the counted amount; nothing changes until someone else confirms it.
        var cash = new Harness().Accepted();
        var before = cash.Item.Package;
        var counted = before with { CurrencyAmount = 1250.50m };
        var toCurrency = cash.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Currency", RetentionClass = EvidenceRetentionClasses.Currency },
            NoStateRules, cash.By(Custodian, "It is cash"), counted));
        Assert.Equal((before, counted), (toCurrency.OldPackage, toCurrency.NewPackage));
        Assert.Equal((EvidenceRetentionClasses.General, (decimal?)null), (cash.Item.RetentionClass, cash.Item.CurrencyAmount));
        var confirmed = cash.Do(i => i.ConfirmReclassification(toCurrency, cash.By(Approver)));
        Assert.Equal((before, counted), (confirmed.OldPackage, confirmed.NewPackage));
        Assert.Equal((EvidenceRetentionClasses.Currency, (decimal?)1250.50m), (cash.Item.RetentionClass, cash.Item.CurrencyAmount));

        // Leaving Drugs: the weight is dropped from the item and kept on the events.
        var drugs = new Harness(Intake(EvidenceRetentionClasses.Drugs, new EvidencePackage(1, "BAG", "S-1", null, 12.5m, "g"))).Accepted();
        var weighed = drugs.Item.Package;
        var toGeneral = drugs.Do(i => i.RequestReclassification(i.Classification with { RetentionClass = EvidenceRetentionClasses.General },
            NoStateRules, drugs.By(Custodian, "Not drugs"), weighed with { GrossWeight = null, WeightUnit = null }));
        drugs.Do(i => i.ConfirmReclassification(toGeneral, drugs.By(Approver)));
        Assert.Equal(((decimal?)null, (string?)null), (drugs.Item.GrossWeight, drugs.Item.WeightUnit));
        Assert.Equal((12.5m, "g"), (toGeneral.OldPackage!.GrossWeight, toGeneral.OldPackage.WeightUnit));

        // A refused request leaves the values; values the item already has are recorded as none.
        var refused = new Harness().Accepted();
        var unchanged = refused.Item.Package;
        var request = refused.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Currency", RetentionClass = EvidenceRetentionClasses.Currency },
            NoStateRules, refused.By(Custodian, "It is cash"), unchanged with { CurrencyAmount = 20m }));
        refused.Do(i => i.RefuseReclassification(request, refused.By(Approver, "It is a gift card")));
        Assert.Equal(unchanged, refused.Item.Package);
        var same = refused.Do(i => i.RequestReclassification(i.Classification with { Reason = EvidenceCustodyReason.Safekeeping },
            NoStateRules, refused.By(Custodian, "Owner's"), i.Package));
        Assert.Equal(((EvidencePackage?)null, (EvidencePackage?)null), (same.OldPackage, same.NewPackage));
    }

    [Fact]
    public void A_reclassification_changes_no_value_but_what_the_class_records()
    {
        var h = new Harness().Accepted();
        var toCurrency = h.Item.Classification with { CategoryCode = "Currency", RetentionClass = EvidenceRetentionClasses.Currency };
        // The quantity, packaging and seal change only by a recount or reseal, witnessed.
        h.Refused("evidence.reclassify.values", i => i.RequestReclassification(toCurrency, NoStateRules, h.By(Custodian, "Cash"),
            i.Package with { Quantity = 3, CurrencyAmount = 10m }));
        h.Refused("evidence.reclassify.values", i => i.RequestReclassification(toCurrency, NoStateRules, h.By(Custodian, "Cash"),
            i.Package with { SealNumber = "NEW-SEAL", CurrencyAmount = 10m }));
        // Values that do not fit the new class, given or kept, are refused.
        h.Refused("evidence.reclassify.values", i => i.RequestReclassification(toCurrency, NoStateRules, h.By(Custodian, "Cash")));
        h.Refused("evidence.reclassify.values", i => i.RequestReclassification(toCurrency, NoStateRules, h.By(Custodian, "Cash"),
            i.Package with { CurrencyAmount = 10.005m }));

        // Within the same class a count changes only by a witnessed recount: a new category keeps the amount and the weight.
        var cash = new Harness(Intake(EvidenceRetentionClasses.Currency, new EvidencePackage(1, "BAG", "S-1", 500m, null, null))).Accepted();
        cash.Refused("evidence.reclassify.values", i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules,
            cash.By(Custodian, "Recategorize"), i.Package with { CurrencyAmount = 50m }));
        var drugs = new Harness(Intake(EvidenceRetentionClasses.Drugs, new EvidencePackage(1, "BAG", "S-1", null, 12.5m, "g"))).Accepted();
        drugs.Refused("evidence.reclassify.values", i => i.RequestReclassification(i.Classification with { CategoryCode = "Paraphernalia" },
            NoStateRules, drugs.By(Custodian, "Recategorize"), i.Package with { GrossWeight = 1m }));
    }

    [Fact]
    public void Values_are_counted_under_one_class_a_recount_and_a_reclassification_wait_for_each_other()
    {
        var drugs = new Harness(Intake(EvidenceRetentionClasses.Drugs)).Accepted();
        var recount = drugs.Do(i => i.Recount(i.Package with { GrossWeight = 6m, WeightUnit = "g" }, Witness, drugs.By(Custodian)));
        drugs.Refused("evidence.reclassify.recount", i => i.RequestReclassification(i.Classification with { RetentionClass = EvidenceRetentionClasses.General },
            NoStateRules, drugs.By(Custodian2, "Not drugs")));
        drugs.Do(i => i.ConfirmWitness(recount, drugs.By(Witness)));

        var other = new Harness(Intake(EvidenceRetentionClasses.Drugs)).Accepted();
        var request = other.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Paraphernalia" }, NoStateRules,
            other.By(Custodian, "Recategorize")));
        other.Refused("evidence.recount.reclassification", i => i.Recount(i.Package with { GrossWeight = 6m, WeightUnit = "g" }, Witness, other.By(Custodian)));
        other.Do(i => i.ConfirmReclassification(request, other.By(Approver)));
        other.Do(i => i.Recount(i.Package with { GrossWeight = 6m, WeightUnit = "g" }, Witness, other.By(Custodian)));
    }

    [Fact]
    public void A_missing_item_is_not_reclassified_and_a_request_made_before_waits_until_it_is_found()
    {
        var h = new Harness().Accepted();
        var request = h.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules, h.By(Custodian, "Recategorize")));
        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Gone")));
        h.Do(i => i.ConfirmMissing(report, h.By(Approver)));

        h.Refused("evidence.reclassify.status", i => i.ConfirmReclassification(request, h.By(Approver)));
        h.Refused("evidence.reclassify.status", i => i.RefuseReclassification(request, h.By(Approver, "No")));
        h.Do(i => i.Found(ShelfA, h.By(Custodian)));
        h.Do(i => i.ConfirmReclassification(request, h.By(Approver)));
        Assert.Equal("Other", h.Item.CategoryCode);
    }

    [Fact]
    public void Reclassification_is_asked_for_only_after_acceptance()
    {
        var h = new Harness();
        h.Refused("evidence.reclassify.status", i => i.RequestReclassification(i.Classification with { Reason = EvidenceCustodyReason.Safekeeping },
            NoStateRules, h.By(Custodian, "Early")));
    }

    // ------------------------------------------------------------------
    // Missing and found
    // ------------------------------------------------------------------

    [Fact]
    public void A_missing_report_takes_effect_when_someone_else_confirms_it_and_holds_every_movement_meanwhile()
    {
        var h = new Harness().Accepted();
        h.Refused("evidence.reason-required", i => i.ReportMissing(h.By(Custodian)));
        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Shelf A empty at the count")));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)report.Id), (h.Item.Status, h.Item.PendingMissingEventId));

        h.Refused("evidence.missing.pending", i => i.Move(ShelfB, h.By(Custodian2)));
        h.Refused("evidence.missing.pending", i => i.CheckOut(Detective, "COURT", Due, h.By(Custodian2)));
        h.Refused("evidence.missing.own", i => i.ConfirmMissing(report, h.By(Custodian)));

        var confirmed = h.Do(i => i.ConfirmMissing(report, h.By(Approver)));
        Assert.Equal(((Guid?)ShelfA.Id, (Guid?)report.Id), (confirmed.FromLocationId, confirmed.RefersToEventId));
        Assert.Equal((EvidenceStatus.Missing, (Guid?)null, (Guid?)null), (h.Item.Status, h.Item.LocationId, h.Item.PendingMissingEventId));

        var found = h.Do(i => i.Found(ShelfB, h.By(Custodian2)));
        Assert.Equal(((Guid?)null, (Guid?)ShelfB.Id), (found.FromLocationId, found.ToLocationId));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfB.Id), (h.Item.Status, h.Item.LocationId));
    }

    [Fact]
    public void An_item_found_before_its_missing_report_is_confirmed_ends_the_report()
    {
        var h = new Harness().WithDetective();
        h.Do(i => i.ReportMissing(h.By(Custodian, "Not returned")));
        var found = h.Do(i => i.Found(ShelfA, h.By(Custodian)));
        Assert.Equal((Guid?)Detective.UserId, found.FromUserId);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)null, (Guid?)null), (h.Item.Status, h.Item.HolderUserId, h.Item.PendingMissingEventId));
    }

    // ------------------------------------------------------------------
    // Corrections (D6)
    // ------------------------------------------------------------------

    [Fact]
    public void A_correction_sets_a_wrong_move_aside_with_a_reason_and_the_state_is_recomputed_without_it()
    {
        var h = new Harness().Accepted();
        var move = h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        Assert.Equal(ShelfB.Id, h.Item.LocationId);

        h.Refused("evidence.reason-required", i => i.Correct(h.Chain, move.Id, null, null, h.By(Custodian2)));
        var correction = h.Do(i => i.Correct(h.Chain, move.Id, null, null, h.By(Custodian2, "Scanned the wrong shelf")));

        Assert.Equal((EvidenceCustodyKind.Corrected, (Guid?)move.Id, "Scanned the wrong shelf"), (correction.Kind, correction.CorrectsEventId, correction.Reason));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfA.Id, 4), (h.Item.Status, h.Item.LocationId, h.Item.LastSequence));
        h.Refused("evidence.correct.twice", i => i.Correct(h.Chain, move.Id, null, null, h.By(Custodian2, "Again")));
        h.Refused("evidence.correct.correction", i => i.Correct(h.Chain, correction.Id, null, null, h.By(Custodian2, "Undo")));
    }

    [Fact]
    public void A_correction_may_carry_the_right_to_and_the_item_is_where_it_says()
    {
        var h = new Harness().Accepted();
        var move = h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        var actual = new EvidencePlace(Guid.NewGuid(), "MAIN Main property room / SHELF-C Shelf C", false, true);
        h.Refused("evidence.correct.to", i => i.Correct(h.Chain, move.Id, null, EvidenceEndpoint.At(actual.Ref), h.By(Custodian, "Shelf C")));
        h.Refused("evidence.location.temporary", i => i.Correct(h.Chain, move.Id, null, EvidenceEndpoint.At(DropLocker), h.By(Custodian, "Locker")));
        h.Refused("evidence.location.inactive", i => i.Correct(h.Chain, move.Id, null, EvidenceEndpoint.At(OldShelf), h.By(Custodian, "Old shelf")));
        h.Do(i => i.Correct(h.Chain, move.Id, null, EvidenceEndpoint.At(actual), h.By(Custodian, "It went to shelf C")));
        Assert.Equal((actual.Id, actual.Path), (h.Item.LocationId!.Value, h.Item.LocationPath));
    }

    [Fact]
    public void The_submission_is_corrected_only_in_where_it_went_and_an_acceptance_only_in_its_from_and_to()
    {
        var h = new Harness();
        var submitted = h.Chain[0];
        h.Refused("evidence.correct.endpoints-only", i => i.Correct(h.Chain, submitted.Id, null, null, h.By(Custodian, "Never happened")));
        h.Refused("evidence.correct.endpoints-only", i => i.Correct(h.Chain, submitted.Id, EvidenceEndpoint.With(Witness), EvidenceEndpoint.At(DropLocker),
            h.By(Custodian, "Another officer")));
        var otherLocker = new EvidencePlace(Guid.NewGuid(), "MAIN Main property room / DROP-2 Drop locker 2", true, true);
        h.Do(i => i.Correct(h.Chain, submitted.Id, null, EvidenceEndpoint.At(otherLocker), h.By(Custodian, "Locker 2, not 1")));
        Assert.Equal(otherLocker.Id, h.Item.LocationId);

        var accepted = h.Do(i => i.Accept(ShelfA, i.Package with { Quantity = 4 }, true, h.By(Custodian)));
        h.Refused("evidence.correct.endpoints-only", i => i.Correct(h.Chain, accepted.Id, null, null, h.By(Custodian2, "Undo the count")));
        h.Do(i => i.Correct(h.Chain, accepted.Id, null, EvidenceEndpoint.At(ShelfB), h.By(Custodian2, "Shelved on B")));
        Assert.Equal((ShelfB.Id, 4), (h.Item.LocationId!.Value, h.Item.Quantity));
    }

    [Fact]
    public void What_a_second_person_confirmed_is_never_corrected_away()
    {
        var h = new Harness().Accepted();
        var recount = h.Do(i => i.Recount(i.Package with { Quantity = 2 }, Witness, h.By(Custodian)));
        var confirmation = h.Do(i => i.ConfirmWitness(recount, h.By(Witness)));
        var request = h.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules, h.By(Custodian, "Recategorize")));
        var reclassified = h.Do(i => i.ConfirmReclassification(request, h.By(Approver)));
        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Gone")));
        var missing = h.Do(i => i.ConfirmMissing(report, h.By(Approver)));

        foreach (var e in new[] { recount, confirmation, request, reclassified, report, missing })
            h.Refused("evidence.correct.confirmed", i => i.Correct(h.Chain, e.Id, null, null, h.By(Custodian2, "Undo")));
    }

    [Fact]
    public void A_receipt_or_a_withdrawal_is_that_persons_own_act_and_is_not_corrected_away()
    {
        var h = new Harness().WithDetective();
        var received = h.Last;
        h.Do(i => i.ExtendCheckout(Due.AddDays(3), h.By(Custodian)));
        h.Refused("evidence.correct.confirmed", i => i.Correct(h.Chain, received.Id, null, null, h.By(Custodian2, "Never received")));

        var g = new Harness().InTransitToDetective();
        var handOff = g.Last;
        var withdrawn = g.Do(i => i.Withdraw(handOff, g.By(Custodian)));
        g.Refused("evidence.correct.confirmed", i => i.Correct(g.Chain, withdrawn.Id, null, null, g.By(Custodian2, "Undo the withdrawal")));
    }

    [Fact]
    public void A_hand_off_is_corrected_only_by_the_person_who_recorded_it()
    {
        var party = new Harness().AtLab();
        var back = party.Do(i => i.ReturnFromParty(party.By(Detective)));
        party.Refused("evidence.correct.own-act", i => i.Correct(party.Chain, back.Id, null, null, party.By(Custodian, "Not back yet")));

        var handOver = new Harness().WithDetective();
        var given = handOver.Do(i => i.HandOver(Officer, handOver.By(Detective)));
        handOver.Refused("evidence.correct.own-act", i => i.Correct(handOver.Chain, given.Id, null, null, handOver.By(Custodian, "Never handed")));

        var pending = new Harness().InTransitToDetective();
        var checkout = pending.Last;
        pending.Refused("evidence.correct.own-act", i => i.Correct(pending.Chain, checkout.Id, null, null, pending.By(Custodian2, "Undo")));
        pending.Do(i => i.Correct(pending.Chain, checkout.Id, null, null, pending.By(Custodian, "Checked out the wrong item")));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)null), (pending.Item.Status, pending.Item.PendingReceiverUserId));
    }

    [Fact]
    public void A_correction_gives_a_from_and_to_only_to_an_act_that_moved_the_item_and_only_a_different_one()
    {
        var h = new Harness().Accepted();
        var recount = h.Do(i => i.Recount(i.Package with { Quantity = 2 }, Witness, h.By(Custodian)));
        h.Refused("evidence.correct.no-movement", i => i.Correct(h.Chain, recount.Id, EvidenceEndpoint.At(ShelfA), EvidenceEndpoint.At(ShelfB),
            h.By(Custodian, "Counted on B")));
        h.Refused("evidence.correct.no-movement", i => i.Correct(h.Chain, recount.Id, null, EvidenceEndpoint.With(Detective),
            h.By(Custodian, "To the detective")));
        h.Do(i => i.Correct(h.Chain, recount.Id, null, null, h.By(Custodian, "Miscounted")));

        var move = h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        h.Refused("evidence.correct.same", i => i.Correct(h.Chain, move.Id, EvidenceEndpoint.At(ShelfA), EvidenceEndpoint.At(ShelfB),
            h.By(Custodian2, "Same")));
    }

    [Fact]
    public void A_pending_hand_off_reported_missing_is_not_ended_by_one_custodian_recording_it_found()
    {
        var h = new Harness().InTransitToDetective();
        var handOff = h.Last;
        var report = h.Do(i => i.ReportMissing(h.By(Custodian2, "Not with the detective")));
        h.Refused("evidence.found.in-transit", i => i.Found(ShelfB, h.By(Custodian2)));
        h.Do(i => i.Correct(h.Chain, report.Id, null, null, h.By(Custodian2, "The detective has it")));
        h.Do(i => i.Receive(handOff, h.By(Detective)));
    }

    [Fact]
    public void The_person_who_has_an_item_does_not_confirm_it_missing()
    {
        var h = new Harness().WithDetective();
        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Not returned")));
        h.Refused("evidence.missing.holder", i => i.ConfirmMissing(report, h.By(Detective)));
        h.Do(i => i.ConfirmMissing(report, h.By(Approver)));
    }

    [Fact]
    public void An_unconfirmed_recount_or_missing_report_may_be_corrected_away()
    {
        var h = new Harness().Accepted();
        var recount = h.Do(i => i.Recount(i.Package with { Quantity = 2 }, Witness, h.By(Custodian)));
        h.Do(i => i.Correct(h.Chain, recount.Id, null, null, h.By(Custodian, "Miscounted")));
        Assert.Equal((1, (Guid?)null), (h.Item.Quantity, h.Item.PendingWitnessEventId));
        h.Refused("evidence.answer.nothing", i => i.ConfirmWitness(recount, h.By(Witness)));

        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Gone")));
        h.Do(i => i.Correct(h.Chain, report.Id, null, null, h.By(Custodian, "It was behind a box")));
        Assert.Null(h.Item.PendingMissingEventId);
        h.Do(i => i.Move(ShelfB, h.By(Custodian)));
    }

    [Fact]
    public void A_correction_is_refused_when_the_chain_would_no_longer_replay()
    {
        var h = new Harness().WithDetective();
        var checkout = h.Chain.Single(e => e.Kind == EvidenceCustodyKind.CheckedOut);
        var refusal = h.Refused("evidence.receive.status", i => i.Correct(h.Chain, checkout.Id, null, null, h.By(Custodian, "Never left")));
        Assert.Contains("would not hold", refusal.Message);

        var move = new Harness().Accepted();
        var first = move.Do(i => i.Move(ShelfB, move.By(Custodian)));
        move.Do(i => i.Move(ShelfA, move.By(Custodian)));
        move.Refused("evidence.chain.from", i => i.Correct(move.Chain, first.Id, null, EvidenceEndpoint.At(OldShelf with { IsActive = true }),
            move.By(Custodian, "It went elsewhere")));
    }

    [Fact]
    public void A_correction_needs_the_whole_chain()
    {
        var h = new Harness().Accepted();
        var move = h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        h.Refused("evidence.correct.chain", i => i.Correct(h.Chain.Take(2).ToList(), move.Id, null, null, h.By(Custodian, "Partial")));
    }

    // ------------------------------------------------------------------
    // Times (D8)
    // ------------------------------------------------------------------

    [Fact]
    public void An_omitted_time_is_the_servers_an_entered_one_may_not_be_ahead_of_it_or_before_the_previous_event()
    {
        var h = new Harness();
        h.Refused("evidence.occurred-future", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian, occurred: h.Now.AddMinutes(6))));
        h.Refused("evidence.occurred-order", i => i.Accept(ShelfA, i.Package, true, h.By(Custodian, occurred: Start.AddSeconds(-1))));

        var slightlyAhead = h.Do(i => i.Accept(ShelfA, i.Package, true, h.By(Custodian, occurred: h.Now.AddMinutes(2))));
        Assert.Equal(slightlyAhead.RecordedAtUtc, slightlyAhead.OccurredAtUtc);
    }

    [Fact]
    public void An_event_recorded_more_than_fifteen_minutes_after_it_happened_is_a_late_entry_with_a_reason()
    {
        var h = new Harness();
        h.Do(i => i.Accept(ShelfA, i.Package, true, h.By(Custodian)));
        h.Wait(TimeSpan.FromHours(1));
        var occurred = h.Now.AddMinutes(-16);
        h.Refused("evidence.reason-required", i => i.Move(ShelfB, h.By(Custodian, occurred: occurred)));
        var late = h.Do(i => i.Move(ShelfB, h.By(Custodian, "Paper log entered after the shift", occurred)));
        Assert.Equal((true, occurred), (late.IsLateEntry, late.OccurredAtUtc));

        var onTime = h.Do(i => i.Move(ShelfA, h.By(Custodian, occurred: h.Now.AddMinutes(-15))));
        Assert.False(onTime.IsLateEntry);
    }

    [Fact]
    public void Times_are_kept_to_the_millisecond_so_they_read_back_the_same_from_either_database()
    {
        var now = new DateTime(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc).AddTicks(12_345_678);
        var (_, submitted) = EvidenceItem.TakeIn(Intake(), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, now));
        Assert.Equal(0, submitted.RecordedAtUtc.Ticks % TimeSpan.TicksPerMillisecond);
        Assert.Equal(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond)), submitted.OccurredAtUtc);
        Assert.Equal(DateTimeKind.Utc, submitted.OccurredAtUtc.Kind);
    }

    // ------------------------------------------------------------------
    // Values and classification (D2, D4, D12)
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(0, null, null, null, EvidenceRetentionClasses.General, "evidence.quantity")]
    [InlineData(1_000_000, null, null, null, EvidenceRetentionClasses.General, "evidence.quantity")]
    [InlineData(1, "10.00", null, null, EvidenceRetentionClasses.General, "evidence.amount")]
    [InlineData(1, null, null, null, EvidenceRetentionClasses.Currency, "evidence.amount")]
    [InlineData(1, "10.005", null, null, EvidenceRetentionClasses.Currency, "evidence.amount")]
    [InlineData(1, "100000000.00", null, null, EvidenceRetentionClasses.Currency, "evidence.amount")]
    [InlineData(1, null, "2.5", "g", EvidenceRetentionClasses.General, "evidence.weight")]
    [InlineData(1, null, "0", "g", EvidenceRetentionClasses.Drugs, "evidence.weight")]
    [InlineData(1, null, "1.0001", "g", EvidenceRetentionClasses.Drugs, "evidence.weight")]
    [InlineData(1, null, "2.5", null, EvidenceRetentionClasses.Drugs, "evidence.weight-unit")]
    [InlineData(1, null, "2.5", "ton", EvidenceRetentionClasses.Drugs, "evidence.weight-unit")]
    [InlineData(1, null, null, "g", EvidenceRetentionClasses.Drugs, "evidence.weight-unit")]
    public void Values_outside_their_rules_are_refused(int quantity, string? amount, string? weight, string? unit, string retentionClass, string code)
    {
        var values = new EvidencePackage(quantity, null, null, amount is null ? null : decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture),
            weight is null ? null : decimal.Parse(weight, System.Globalization.CultureInfo.InvariantCulture), unit);
        Assert.Equal(code, Assert.Throws<DomainException>(() => EvidencePackage.Checked(values, retentionClass)).Code);
    }

    [Fact]
    public void Currency_and_drug_values_are_kept_at_their_scale_and_a_trailing_zero_changes_nothing()
    {
        Assert.Equal(new EvidencePackage(1, null, "AB-1", 12.5m, null, null),
            EvidencePackage.Checked(new EvidencePackage(1, " ", " ab-1 ", 12.500m, null, null), EvidenceRetentionClasses.Currency));
        Assert.Equal("12.5", EvidencePackage.Checked(new EvidencePackage(1, null, null, 12.500m, null, null), EvidenceRetentionClasses.Currency).CurrencyAmount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((2.125m, "kg"), (EvidencePackage.Checked(new EvidencePackage(1, null, null, null, 2.125m, "KG"), EvidenceRetentionClasses.Drugs) is var d ? (d.GrossWeight!.Value, d.WeightUnit) : default));
    }

    [Fact]
    public void A_texas_firearm_records_its_seizure_basis_and_nowhere_else_is_one_taken()
    {
        var texas = EvidenceStateRules.For(StateProfile.Texas, recordedStolen: false);
        var elsewhere = EvidenceStateRules.For(StateProfile.FromConfigValue("OK"), recordedStolen: false);

        Assert.Equal("evidence.seizure-basis", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(EvidenceRetentionClasses.Firearm, rules: texas), EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
        var (item, _) = EvidenceItem.TakeIn(Intake(EvidenceRetentionClasses.Firearm, rules: texas, basis: EvidenceSeizureBasis.EmergencyDetention),
            EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start));
        Assert.Equal(EvidenceSeizureBasis.EmergencyDetention, item.SeizureBasis);

        Assert.Equal("evidence.seizure-basis", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(EvidenceRetentionClasses.General, rules: texas, basis: EvidenceSeizureBasis.Other),
                EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.seizure-basis", Assert.Throws<DomainException>(() =>
            EvidenceItem.TakeIn(Intake(EvidenceRetentionClasses.Firearm, rules: elsewhere, basis: EvidenceSeizureBasis.WeaponOffense),
                EvidenceDropOff.IntoLocation(DropLocker), null, new EvidenceAct(Officer, Start))).Code);
        var (other, _) = EvidenceItem.TakeIn(Intake(EvidenceRetentionClasses.Firearm, rules: elsewhere), EvidenceDropOff.IntoLocation(DropLocker), null,
            new EvidenceAct(Officer, Start));
        Assert.Null(other.SeizureBasis);
    }

    [Fact]
    public void A_texas_item_recorded_stolen_records_whether_it_came_from_a_pawnshop_and_no_other_item_does()
    {
        var stolen = EvidenceStateRules.For(StateProfile.Texas, recordedStolen: true);
        var notStolen = EvidenceStateRules.For(StateProfile.Texas, recordedStolen: false);
        var elsewhere = EvidenceStateRules.For(StateProfile.FromConfigValue("OK"), recordedStolen: true);
        var dropOff = EvidenceDropOff.IntoLocation(DropLocker);

        Assert.Equal("evidence.pawnshop", Assert.Throws<DomainException>(() => EvidenceItem.TakeIn(Intake(rules: stolen), dropOff, null, new EvidenceAct(Officer, Start))).Code);
        Assert.True(EvidenceItem.TakeIn(Intake(rules: stolen, pawnshop: true), dropOff, null, new EvidenceAct(Officer, Start)).Item.IsFromPawnshop);
        Assert.Equal("evidence.pawnshop", Assert.Throws<DomainException>(() => EvidenceItem.TakeIn(Intake(rules: notStolen, pawnshop: false), dropOff, null, new EvidenceAct(Officer, Start))).Code);
        Assert.Equal("evidence.pawnshop", Assert.Throws<DomainException>(() => EvidenceItem.TakeIn(Intake(rules: elsewhere, pawnshop: false), dropOff, null, new EvidenceAct(Officer, Start))).Code);
        Assert.Null(EvidenceItem.TakeIn(Intake(rules: elsewhere), dropOff, null, new EvidenceAct(Officer, Start)).Item.IsFromPawnshop);
    }

    [Theory]
    [InlineData(EvidenceRetentionClasses.General, "13", false, false, EvidenceRetentionClasses.Firearm)]
    [InlineData(EvidenceRetentionClasses.Weapon, "07", true, false, EvidenceRetentionClasses.Firearm)]
    [InlineData(EvidenceRetentionClasses.General, "10", false, false, EvidenceRetentionClasses.Drugs)]
    [InlineData(EvidenceRetentionClasses.Currency, "07", false, true, EvidenceRetentionClasses.Drugs)]
    [InlineData(EvidenceRetentionClasses.General, "07", false, false, EvidenceRetentionClasses.General)]
    [InlineData(EvidenceRetentionClasses.Contraband, "13", true, false, EvidenceRetentionClasses.Contraband)]
    [InlineData(EvidenceRetentionClasses.SexualAssaultKit, "10", false, true, EvidenceRetentionClasses.SexualAssaultKit)]
    [InlineData(EvidenceRetentionClasses.Biological, "13", false, false, EvidenceRetentionClasses.Biological)]
    [InlineData("NotAClass", null, false, false, EvidenceRetentionClasses.General)]
    public void The_class_at_intake_is_the_categorys_raised_by_the_items_own_facts(string mapped, string? code, bool firearmFields, bool drugLines, string expected) =>
        Assert.Equal(expected, EvidenceRetentionClasses.AtIntake(mapped, code, firearmFields, drugLines));

    // ------------------------------------------------------------------
    // Never deleted, notes, unit
    // ------------------------------------------------------------------

    [Fact]
    public void An_item_is_never_deleted_and_keeps_its_submitters_unit()
    {
        var h = new Harness();
        Assert.Equal("evidence.never-deleted", Assert.Throws<DomainException>(() => h.Item.SoftDelete(Custodian.UserId)).Code);
        Assert.False(h.Item.IsDeleted);

        var owned = (Abstractions.IUnitOwned)h.Item;
        var unit = Guid.NewGuid();
        owned.StampOwningUnit(unit);
        owned.StampOwningUnit(Guid.NewGuid());
        Assert.Equal(unit, h.Item.OwningUnitId);
        Assert.Equal("evidence.unit-fixed", Assert.Throws<DomainException>(() =>
            owned.ChangeOwningUnit(Guid.NewGuid(), "Patrol", null!, TimeSpan.Zero)).Code);
    }

    [Fact]
    public void Notes_change_without_an_event_in_the_chain_and_their_change_row_never_holds_them()
    {
        var h = new Harness();
        h.Item.ClearDomainEvents();
        h.Item.UpdateNotes("Smells of gasoline");
        h.Item.UpdateNotes(" Smells of gasoline ");

        var updated = Assert.IsType<EvidenceItemNotesUpdatedDomainEvent>(Assert.Single(h.Item.DomainEvents));
        Assert.DoesNotContain("gasoline", updated.ToString());
        Assert.Equal(("Smells of gasoline", 1), (h.Item.Notes, h.Item.LastSequence));
        Assert.Equal("evidence.notes", Assert.Throws<DomainException>(() => h.Item.UpdateNotes(new string('n', EvidenceItem.NotesMaxLength + 1))).Code);
    }

    [Fact]
    public void Each_event_keeps_every_person_it_names_as_they_were_and_names_them_for_separation_checks()
    {
        var h = new Harness(witness: Witness).Also(x => x.Do(i => i.ConfirmWitness(x.Chain[0], x.By(Witness)))).Accepted();
        h.Do(i => i.CheckOut(Detective, "COURT", Due, h.By(Custodian)));

        var named = h.Chain.SelectMany(e => e.NamedUserIds()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { Officer.UserId, Witness.UserId, Custodian.UserId, Detective.UserId }, named);
        Assert.All(h.Chain, e => Assert.False(string.IsNullOrEmpty(e.RecordedByName)));
    }

    [Fact]
    public void A_replay_finds_a_gap_or_an_event_of_another_item()
    {
        var h = new Harness().Accepted();
        h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        var gap = EvidenceChainReplay.Replay([h.Chain[0], h.Chain[2]]);
        Assert.Equal(("evidence.chain.sequence", (int?)3), (gap.Code, gap.FailedSequence));

        var other = new Harness();
        var mixed = EvidenceChainReplay.Replay([h.Chain[0], other.Chain[0] ]);
        Assert.False(mixed.Succeeded);

        var twice = EvidenceChainReplay.Replay([h.Chain[0], h.Chain[1], h.Chain[1]]);
        Assert.Equal("evidence.chain.duplicate", twice.Code);
    }

    // ---- The hand-off a receipt prints (PR 7a, D7) ----

    [Fact]
    public void A_receipt_reads_who_gave_the_item_to_whom_why_until_when_and_what_was_handed_over()
    {
        var h = new Harness().AtLab();
        var checkOut = h.Last;
        // Counted again once it is back: the receipt keeps what changed hands.
        h.Do(i => i.ReturnFromParty(h.By(Custodian)));
        h.Do(i => i.CheckIn(ShelfA, true, h.By(Custodian)));
        h.Do(i => i.Recount(i.Package with { Quantity = 4 }, Witness, h.By(Custodian, "Four, not one")));

        var handOff = EvidenceHandOff.Read(h.Chain, checkOut.Id);

        Assert.Equal((checkOut.Id, Custodian, "LAB", (DateOnly?)Due), (handOff.Event.Id, handOff.GivenBy, handOff.PurposeCode, handOff.DueOn));
        Assert.Equal((Lab, "LAB-26-0042", 1, false), (handOff.To!.Party, handOff.ExternalReference, handOff.Package.Quantity, handOff.IsCorrected));
    }

    [Fact]
    public void A_hand_over_on_keeps_the_purpose_and_due_date_of_the_checkout_the_item_is_out_on()
    {
        var h = new Harness().WithDetective();
        var handOver = h.Do(i => i.HandOver(Officer, h.By(Detective)));

        var handOff = EvidenceHandOff.Read(h.Chain, handOver.Id);

        Assert.Equal((Detective, Officer, "COURT", (DateOnly?)Due), (handOff.GivenBy, handOff.To!.User, handOff.PurposeCode, handOff.DueOn));
    }

    [Fact]
    public void A_withdrawn_or_set_aside_hand_off_and_an_act_that_hands_it_to_nobody_else_have_no_receipt()
    {
        static string? Refusal(Harness h, Guid eventId) => Assert.Throws<DomainException>(() => EvidenceHandOff.Read(h.Chain, eventId)).Code;

        var withdrawn = new Harness().InTransitToDetective();
        var handOff = withdrawn.Last;
        withdrawn.Do(i => i.Withdraw(handOff, withdrawn.By(Custodian, "Court cancelled")));
        Assert.Equal("evidence.receipt.withdrawn", Refusal(withdrawn, handOff.Id));

        var h = new Harness().Accepted();
        Assert.Equal("evidence.receipt.not-a-hand-off", Refusal(h, h.Last.Id));
        var toSelf = h.Do(i => i.CheckOut(Custodian, "COURT", Due, h.By(Custodian)));
        Assert.Equal("evidence.receipt.not-a-hand-off", Refusal(h, toSelf.Id));
        Assert.Equal("evidence.event.unknown", Refusal(h, Guid.NewGuid()));

        var setAside = new Harness().AtLab();
        var checkOut = setAside.Last;
        setAside.Do(i => i.Correct(setAside.Chain, checkOut.Id, null, null, setAside.By(Custodian, "Never left the building")));
        Assert.Equal("evidence.receipt.set-aside", Refusal(setAside, checkOut.Id));
    }

    [Fact]
    public void A_corrected_hand_off_prints_as_the_correction_left_it()
    {
        var h = new Harness().AtLab();
        var checkOut = h.Last;
        var other = new EvidenceOutsideParty("COUNTY-LAB", "Analyst Ruiz", null);
        h.Do(i => i.Correct(h.Chain, checkOut.Id, null, EvidenceEndpoint.With(other), h.By(Custodian, "The county lab took it")));

        var handOff = EvidenceHandOff.Read(h.Chain, checkOut.Id);

        // The checkout's purpose and due date stand; the reference is the first laboratory's, and nobody recorded one of the second's.
        Assert.Equal((other, true, "LAB", (DateOnly?)Due, null),
            (handOff.To!.Party, handOff.IsCorrected, handOff.PurposeCode, handOff.DueOn, handOff.ExternalReference));
    }

    [Fact]
    public void A_correction_of_the_person_at_the_same_party_keeps_the_partys_reference()
    {
        var h = new Harness().AtLab();
        var checkOut = h.Last;
        h.Do(i => i.Correct(h.Chain, checkOut.Id, null, EvidenceEndpoint.With(Lab with { PersonName = "Analyst Ruiz" }), h.By(Custodian, "Another analyst took it")));

        Assert.Equal("LAB-26-0042", EvidenceHandOff.Read(h.Chain, checkOut.Id).ExternalReference);
    }

    [Fact]
    public void A_hand_over_corrected_from_a_party_to_an_agency_user_has_the_checkouts_terms_as_the_item_has()
    {
        var h = new Harness().WithDetective();
        var handOver = h.Do(i => i.HandOver(Lab, "TESTIMONY", Due.AddDays(-15), "CASE-9", h.By(Detective)));
        var toLab = EvidenceHandOff.Read(h.Chain, handOver.Id);
        Assert.Equal(("TESTIMONY", (DateOnly?)Due.AddDays(-15), "CASE-9"), (toLab.PurposeCode, toLab.DueOn, toLab.ExternalReference));

        h.Do(i => i.Correct(h.Chain, handOver.Id, null, EvidenceEndpoint.With(Officer), h.By(Detective, "Given to the officer")));

        var toOfficer = EvidenceHandOff.Read(h.Chain, handOver.Id);
        Assert.Equal((Officer, "COURT", (DateOnly?)Due, null), (toOfficer.To!.User, toOfficer.PurposeCode, toOfficer.DueOn, toOfficer.ExternalReference));
        Assert.Equal(h.Item.DueOn, toOfficer.DueOn);
    }

    [Fact]
    public void An_extension_set_aside_after_the_hand_over_is_not_its_due_date_and_one_made_after_it_is_not_either()
    {
        var h = new Harness().WithDetective();
        var extension = h.Do(i => i.ExtendCheckout(Due.AddDays(10), h.By(Custodian, "Trial moved")));
        var handOver = h.Do(i => i.HandOver(Officer, h.By(Detective)));
        var before = EvidenceHandOff.Read(h.Chain, handOver.Id);
        Assert.Equal(((DateOnly?)Due.AddDays(10), false), (before.DueOn, before.IsCorrected));

        h.Do(i => i.Correct(h.Chain, extension.Id, null, null, h.By(Custodian, "That was another item")));
        var after = EvidenceHandOff.Read(h.Chain, handOver.Id);
        Assert.Equal(((DateOnly?)Due, true, h.Item.DueOn), (after.DueOn, after.IsCorrected, after.DueOn));

        // Given more time once the officer has it: the receipt keeps what they signed for.
        h.Do(i => i.Receive(handOver, h.By(Officer)));
        h.Do(i => i.ExtendCheckout(Due.AddDays(20), h.By(Custodian, "Trial moved")));
        Assert.Equal((DateOnly?)Due, EvidenceHandOff.Read(h.Chain, handOver.Id).DueOn);
    }

    [Fact]
    public void A_party_handed_the_item_without_a_purpose_is_given_none()
    {
        var h = new Harness().WithDetective();
        var handOver = h.Do(i => i.HandOver(Lab, null, Due, null, h.By(Detective)));

        Assert.Null(EvidenceHandOff.Read(h.Chain, handOver.Id).PurposeCode);
    }

    [Fact]
    public void A_checkout_that_was_set_aside_gives_a_later_hand_over_neither_purpose_nor_due_date()
    {
        var h = new Harness().Accepted();
        h.Do(i => i.CheckOut(Custodian, "COURT", Due, h.By(Custodian)));
        // Two acts recorded on the wrong item, the later one taken back first.
        var checkIn = h.Do(i => i.CheckIn(ShelfB, true, h.By(Custodian)));
        var checkOut = h.Do(i => i.CheckOut(Custodian, "LAB", Due.AddDays(5), h.By(Custodian)));
        foreach (var wrong in new[] { checkOut, checkIn })
            h.Do(i => i.Correct(h.Chain, wrong.Id, null, null, h.By(Custodian, "Another item")));
        var handOver = h.Do(i => i.HandOver(Detective, h.By(Custodian)));

        var handOff = EvidenceHandOff.Read(h.Chain, handOver.Id);
        Assert.Equal(("COURT", (DateOnly?)Due), (handOff.PurposeCode, handOff.DueOn));
    }

    [Fact]
    public void Items_handed_over_in_one_act_share_a_receipt_and_any_difference_between_them_does_not()
    {
        static EvidenceHandOff CheckedOut(EvidencePerson to, string purpose, DateOnly due, TimeSpan wait = default)
        {
            var h = new Harness().Accepted();
            h.Wait(wait);
            return EvidenceHandOff.Read(h.Chain.Append(h.Do(i => i.CheckOut(to, purpose, due, h.By(Custodian)))).Distinct().ToList(), h.Last.Id);
        }

        var first = CheckedOut(Detective, "COURT", Due);
        Assert.True(first.IsOneActWith(CheckedOut(Detective, "COURT", Due)));
        Assert.False(first.IsOneActWith(CheckedOut(Officer, "COURT", Due)));
        Assert.False(first.IsOneActWith(CheckedOut(Detective, "LAB", Due)));
        Assert.False(first.IsOneActWith(CheckedOut(Detective, "COURT", Due.AddDays(1))));
        Assert.False(first.IsOneActWith(CheckedOut(Detective, "COURT", Due, TimeSpan.FromMinutes(1))));
        var lab = new Harness().AtLab();
        Assert.False(first.IsOneActWith(EvidenceHandOff.Read(lab.Chain, lab.Last.Id)));
    }

    [Fact]
    public void Items_handed_on_together_but_out_for_different_purposes_take_a_receipt_each()
    {
        static EvidenceHandOff HandedOn(string purpose)
        {
            var h = new Harness().Accepted();
            var toDetective = h.Do(i => i.CheckOut(Detective, purpose, Due, h.By(Custodian)));
            h.Do(i => i.Receive(toDetective, h.By(Detective)));
            h.Do(i => i.HandOver(Officer, h.By(Detective)));
            return EvidenceHandOff.Read(h.Chain, h.Last.Id);
        }

        Assert.True(HandedOn("COURT").IsOneActWith(HandedOn("COURT")));
        Assert.False(HandedOn("COURT").IsOneActWith(HandedOn("LAB")));
    }

    // ------------------------------------------------------------------
    // Who handled it, for its disposition (D15)
    // ------------------------------------------------------------------

    [Fact]
    public void Everyone_a_custody_event_names_handled_the_item_but_the_approver_who_answered_for_it()
    {
        var refuser = new EvidencePerson(Guid.NewGuid(), "Lt. Shaw", null);
        var h = new Harness(witness: Witness);
        var submitted = h.Last;
        h.Do(i => i.ConfirmWitness(submitted, h.By(Witness)));
        h.WithDetective();
        h.Do(i => i.CheckIn(ShelfB, sealIntact: true, h.By(Custodian2)));
        var reclassify = h.Do(i => i.RequestReclassification(i.Classification with { Reason = EvidenceCustodyReason.Safekeeping }, NoStateRules, h.By(Custodian, "Owner identified")));
        h.Do(i => i.RefuseReclassification(reclassify, h.By(refuser, "It is evidence")));
        var again = h.Do(i => i.RequestReclassification(i.Classification with { Reason = EvidenceCustodyReason.Safekeeping }, NoStateRules, h.By(Custodian, "Owner identified")));
        h.Do(i => i.ConfirmReclassification(again, h.By(Approver)));
        var missing = h.Do(i => i.ReportMissing(h.By(Custodian, "Not on shelf B at the count.")));
        h.Do(i => i.ConfirmMissing(missing, h.By(Approver)));

        Assert.Equal(new[] { Officer.UserId, Witness.UserId, Custodian.UserId, Custodian2.UserId, Detective.UserId }.Order(),
            EvidenceSeparation.HandledBy(h.Chain).Order());

        // An approver who once held it is a custodian too, whatever they confirmed besides.
        var held = new Harness().Accepted();
        var toApprover = held.Do(i => i.CheckOut(Approver, "COURT", Due, held.By(Custodian)));
        held.Do(i => i.Receive(toApprover, held.By(Approver)));
        Assert.Contains(Approver.UserId, EvidenceSeparation.HandledBy(held.Chain));
    }

    // ------------------------------------------------------------------
    // Dispositions carried out (D14 to D16)
    // ------------------------------------------------------------------

    private static readonly Guid Request = Guid.NewGuid();
    private static readonly EvidenceDispositionTerms Terms = new("Case is over.");
    private static readonly EvidenceDispositionTerms Burned = Terms with { DestructionMethodCode = "Incineration" };
    private static readonly EvidenceDispositionTerms ToLab = Terms with { PartyCode = "DPS-LAB" };
    private static readonly EvidencePartyReceipt Clerk = new("Clerk Moss", "C-9", "2026-CR-118");

    public static TheoryData<EvidenceDispositionKind, EvidenceCustodyKind> EveryDisposal() => new()
    {
        { EvidenceDispositionKind.ReturnToOwner, EvidenceCustodyKind.ReleasedToOwner },
        { EvidenceDispositionKind.Destroy, EvidenceCustodyKind.Destroyed },
        { EvidenceDispositionKind.Sale, EvidenceCustodyKind.Sold },
        { EvidenceDispositionKind.DeliverForDisposition, EvidenceCustodyKind.Delivered },
        { EvidenceDispositionKind.ConvertToAgencyUse, EvidenceCustodyKind.Converted },
        { EvidenceDispositionKind.TransferPermanently, EvidenceCustodyKind.TransferredPermanently },
        { EvidenceDispositionKind.KeptByParty, EvidenceCustodyKind.KeptByParty },
        { EvidenceDispositionKind.WriteOff, EvidenceCustodyKind.WrittenOff },
    };

    private static EvidenceDispositionTerms TermsOf(EvidenceDispositionKind kind) => kind switch
    {
        EvidenceDispositionKind.Destroy => Burned,
        EvidenceDispositionKind.DeliverForDisposition or EvidenceDispositionKind.TransferPermanently => ToLab,
        EvidenceDispositionKind.KeptByParty => ToLab with { PartyReference = "KEPT-7" },
        EvidenceDispositionKind.Retain => Terms with { ReviewOn = Due },
        _ => Terms,
    };

    private static EvidencePartyReceipt? ReceiptOf(EvidenceDispositionKind kind) =>
        kind is EvidenceDispositionKind.DeliverForDisposition or EvidenceDispositionKind.TransferPermanently ? Clerk : null;

    /// <summary>An item where this kind of disposition is carried out from.</summary>
    private static Harness Ready(EvidenceDispositionKind kind) => kind switch
    {
        EvidenceDispositionKind.KeptByParty => new Harness().AtLab(),
        EvidenceDispositionKind.WriteOff => new Harness().Missing(),
        _ => new Harness().Accepted(),
    };

    private static readonly EvidenceRelease ToOwner = new("Brooks, Hannah", EvidenceIdentification.DriverLicense);

    private static EvidenceRelease? ReleaseOf(EvidenceDispositionKind kind) => kind == EvidenceDispositionKind.ReturnToOwner ? ToOwner : null;

    private static EvidenceCustodyEvent CarryOut(Harness h, EvidenceItem item, EvidenceDispositionKind kind, EvidencePerson? witness = null) =>
        item.CarryOut(Request, kind, TermsOf(kind), ReceiptOf(kind), witness, h.By(Custodian2), release: ReleaseOf(kind));

    [Theory]
    [MemberData(nameof(EveryDisposal))]
    public void Every_disposal_ends_the_items_custody_from_where_it_is_and_names_its_request(EvidenceDispositionKind kind, EvidenceCustodyKind recorded)
    {
        var h = Ready(kind);
        var (location, party) = (h.Item.LocationId, h.Item.HolderPartyCode);
        var e = h.Do(i => CarryOut(h, i, kind));

        Assert.Equal((recorded, (Guid?)Request, Custodian2.UserId, (Guid?)null), (e.Kind, e.DispositionRequestId, e.RecordedByUserId, e.WitnessUserId));
        Assert.Equal((location, party), (e.FromLocationId, e.FromPartyCode));
        Assert.Equal((EvidenceStatus.Disposed, recorded.ToString()), (h.Item.Status, h.Item.DisposedKind));
        Assert.Equal((null, null, null, null, null), (h.Item.LocationId, h.Item.HolderUserId, h.Item.HolderPartyCode, h.Item.DueOn, h.Item.ReviewOn));
        Assert.Equal(kind == EvidenceDispositionKind.Destroy ? "Incineration" : null, e.DestructionMethodCode);
        Assert.Equal(EvidenceDisposals.GoesToAParty(recorded) ? "DPS-LAB" : null, e.ToPartyCode);
        Assert.True(EvidenceDisposals.EndsCustody(recorded));

        // Nothing more happens to it, and the disposal is never set aside: two people decided it.
        h.Refused("evidence.disposed", i => i.Move(ShelfB, h.By(Custodian)));
        h.Refused("evidence.disposed", i => i.CheckOut(Detective, "COURT", Due, h.By(Custodian)));
        h.Refused("evidence.disposed", i => i.ReportMissing(h.By(Custodian, "Gone")));
        h.Refused("evidence.disposed", i => i.CarryOut(Request, kind, TermsOf(kind), Clerk with { Reference = null }, null, h.By(Custodian2), release: ReleaseOf(kind)));
        h.Refused("evidence.disposed", i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules, h.By(Custodian, "Late")));
        h.Refused("evidence.correct.disposal", i => i.Correct(h.Chain, e.Id, null, null, h.By(Custodian, "Not so")));
        if (kind != EvidenceDispositionKind.WriteOff)
            h.Refused("evidence.disposed", i => i.Found(ShelfB, h.By(Custodian)));
    }

    [Theory]
    [MemberData(nameof(EveryDisposal))]
    public void A_disposal_is_refused_from_anywhere_its_kind_does_not_let_it_go_from(EvidenceDispositionKind kind, EvidenceCustodyKind _)
    {
        var stored = new Harness().Accepted();
        if (kind is EvidenceDispositionKind.KeptByParty or EvidenceDispositionKind.WriteOff)
            stored.Refused(EvidenceDispositionCodes.State, i => i.CarryOut(Request, kind, TermsOf(kind), Clerk with { Reference = null }, null, stored.By(Custodian2)));
        foreach (var h in new[] { new Harness(), new Harness().InTransitToDetective(), new Harness().WithDetective() })
            h.Refused(EvidenceDispositionCodes.State, i => i.CarryOut(Request, kind, TermsOf(kind), Clerk with { Reference = null }, null, h.By(Custodian2), release: ReleaseOf(kind)));

        // While something about the item waits for a second person, nothing disposes of it.
        var asked = Ready(kind);
        if (kind != EvidenceDispositionKind.WriteOff)
        {
            asked.Do(i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules, asked.By(Custodian, "Recategorize")));
            asked.Refused(EvidenceDispositionCodes.State, i => CarryOut(asked, i, kind));
            var gone = Ready(kind);
            gone.Do(i => i.ReportMissing(gone.By(Custodian, "Not there")));
            gone.Refused("evidence.missing.pending", i => CarryOut(gone, i, kind));
        }
    }

    /// <summary>What no act of the item records, found in a chain read back.</summary>
    [Fact]
    public void A_replay_refuses_a_disposal_that_names_no_request_or_says_what_its_kind_does_not()
    {
        static string? Tampered(EvidenceDispositionKind kind, string property, object? value)
        {
            var h = Ready(kind);
            var e = h.Do(i => CarryOut(h, i, kind));
            typeof(EvidenceCustodyEvent).GetProperty(property)!.SetValue(e, value);
            var replay = EvidenceChainReplay.Replay(h.Chain);
            Assert.Equal((false, (int?)e.Sequence), (replay.Succeeded, replay.FailedSequence));
            return replay.Code;
        }
        Assert.Equal("evidence.disposition.request", Tampered(EvidenceDispositionKind.Sale, nameof(EvidenceCustodyEvent.DispositionRequestId), null));
        Assert.Equal("evidence.disposition.request", Tampered(EvidenceDispositionKind.Retain, nameof(EvidenceCustodyEvent.DispositionRequestId), null));
        Assert.Equal("evidence.disposition.to", Tampered(EvidenceDispositionKind.DeliverForDisposition, nameof(EvidenceCustodyEvent.Kind), EvidenceCustodyKind.Sold));
        Assert.Equal("evidence.chain.from", Tampered(EvidenceDispositionKind.Sale, nameof(EvidenceCustodyEvent.Kind), EvidenceCustodyKind.Retained));
        Assert.Equal("evidence.disposition.method", Tampered(EvidenceDispositionKind.Destroy, nameof(EvidenceCustodyEvent.Kind), EvidenceCustodyKind.Sold));
        Assert.Equal("evidence.disposition.method", Tampered(EvidenceDispositionKind.Destroy, nameof(EvidenceCustodyEvent.DestructionMethodCode), null));
        const string recipient = "evidence.disposition.recipient";
        Assert.Equal(recipient, Tampered(EvidenceDispositionKind.ReturnToOwner, nameof(EvidenceCustodyEvent.RecipientName), null));
        Assert.Equal(recipient, Tampered(EvidenceDispositionKind.ReturnToOwner, nameof(EvidenceCustodyEvent.IdentificationSeen), null));
        Assert.Equal(recipient, Tampered(EvidenceDispositionKind.ReturnToOwner, nameof(EvidenceCustodyEvent.Kind), EvidenceCustodyKind.Sold));
        Assert.Equal(recipient, Tampered(EvidenceDispositionKind.Sale, nameof(EvidenceCustodyEvent.Kind), EvidenceCustodyKind.ReleasedToOwner));
    }

    /// <summary>
    /// A court order takes a person's name out of a chain where somebody marked it (roadmap 1.20 PR 4d): in every act that has it, or in some, whole or
    /// in part. The chain goes on reading as one, and further acts and corrections are recorded on it.
    /// </summary>
    [Theory]
    [InlineData("[redacted]", "[redacted]", "[redacted]")]
    [InlineData("[redacted]", "[redacted]", "Analyst Kym")]
    [InlineData("Analyst Kim", "[redacted]", "Analyst Kym")]
    [InlineData("Analyst Kim", "Analyst Kym", "Analyst [redacted]")]
    public void A_chain_with_a_name_marked_out_of_it_still_replays_and_is_still_corrected(string given, string corrected, string takenBack)
    {
        var h = new Harness().AtLab();
        var checkOut = h.Last;
        var spelling = h.Do(i => i.Correct(h.Chain, checkOut.Id, null, EvidenceEndpoint.With(Lab with { PersonName = "Analyst Kym" }), h.By(Custodian, "Misspelled")));
        var back = h.Do(i => i.ReturnFromParty(h.By(Custodian)));
        var checkIn = h.Do(i => i.CheckIn(ShelfA, true, h.By(Custodian)));

        Name(checkOut, nameof(EvidenceCustodyEvent.ToPartyPersonName), given);
        Name(spelling, nameof(EvidenceCustodyEvent.ToPartyPersonName), corrected);
        Name(back, nameof(EvidenceCustodyEvent.FromPartyPersonName), takenBack);

        h.AssertReplayMatches();
        h.Do(i => i.Correct(h.Chain, checkIn.Id, null, EvidenceEndpoint.At(ShelfB), h.By(Custodian, "The other shelf")));
    }

    /// <summary>Only the name is not compared: another party, or another person's number, is another place, and so is another name with no mark in it.</summary>
    [Theory]
    [InlineData(nameof(EvidenceCustodyEvent.FromPartyCode), "COUNTY-LAB", "[redacted]")]
    [InlineData(nameof(EvidenceCustodyEvent.FromPartyPersonNumber), "L-56", "[redacted]")]
    [InlineData(nameof(EvidenceCustodyEvent.FromPartyPersonName), "Analyst Ruiz", "Analyst Kim")]
    public void A_name_marked_out_of_a_chain_hides_no_other_break_in_it(string property, string value, string given)
    {
        var h = new Harness().AtLab();
        var checkOut = h.Last;
        var back = h.Do(i => i.ReturnFromParty(h.By(Custodian)));
        Name(checkOut, nameof(EvidenceCustodyEvent.ToPartyPersonName), given);
        Name(back, property, value);

        var replay = EvidenceChainReplay.Replay(h.Chain);

        Assert.Equal((false, "evidence.chain.from", (int?)back.Sequence), (replay.Succeeded, replay.Code, replay.FailedSequence));
    }

    private static void Name(EvidenceCustodyEvent e, string property, string value) => typeof(EvidenceCustodyEvent).GetProperty(property)!.SetValue(e, value);

    [Fact]
    public void A_return_records_whom_the_item_went_back_to_what_they_showed_and_who_took_it_for_them()
    {
        var h = new Harness().Accepted();
        foreach (var missing in new[] { null, ToOwner with { RecipientName = " " } })
            h.Refused("evidence.disposition.recipient", i => i.CarryOut(Request, EvidenceDispositionKind.ReturnToOwner, Terms, null, null, h.By(Custodian2), release: missing));
        h.Refused("evidence.disposition.identification", i => i.CarryOut(Request, EvidenceDispositionKind.ReturnToOwner, Terms, null, null, h.By(Custodian2),
            release: ToOwner with { Identification = (EvidenceIdentification)99 }));
        h.Refused("evidence.party-person", i => i.CarryOut(Request, EvidenceDispositionKind.ReturnToOwner, Terms, null, null, h.By(Custodian2),
            release: ToOwner with { ReceivedByName = new string('x', EvidenceCustodyEvent.NameMaxLength + 1) }));

        var e = h.Do(i => i.CarryOut(Request, EvidenceDispositionKind.ReturnToOwner, Terms, null, null, h.By(Custodian2),
            [EvidenceAttestation.StolenCheckMade], ToOwner with { ReceivedByName = " Lee Brooks " }));
        Assert.Equal(("Brooks, Hannah", "Lee Brooks", (EvidenceIdentification?)EvidenceIdentification.DriverLicense, "StolenCheckMade"),
            (e.RecipientName, e.ReceivedByName, e.IdentificationSeen, e.Attestations));
        Assert.Null(e.To);

        // No other kind says any of it, whatever it is given.
        var sold = new Harness().Accepted();
        var sale = sold.Do(i => i.CarryOut(Request, EvidenceDispositionKind.Sale, Terms, null, null, sold.By(Custodian2), release: ToOwner));
        Assert.Equal((null, null, null), (sale.RecipientName, sale.ReceivedByName, sale.IdentificationSeen));
    }

    [Fact]
    public void Items_returned_together_are_one_receipt_and_not_with_those_of_another_request_recipient_or_taker()
    {
        EvidenceHandOff Returned(Guid request, EvidenceRelease release)
        {
            var h = new Harness().Accepted();
            var e = h.Do(i => i.CarryOut(request, EvidenceDispositionKind.ReturnToOwner, Terms, null, null, h.By(Custodian2), release: release));
            return EvidenceHandOff.Read(h.Chain, e.Id);
        }
        var first = Returned(Request, ToOwner);
        Assert.Equal((Custodian2, null, false), (first.GivenBy, first.To, first.IsCorrected));
        Assert.Equal((1, "GeneralEvidence"), (first.Package.Quantity, first.Classification.CategoryCode));
        Assert.True(first.IsOneActWith(Returned(Request, ToOwner)));
        Assert.False(first.IsOneActWith(Returned(Guid.NewGuid(), ToOwner)));
        Assert.False(first.IsOneActWith(Returned(Request, ToOwner with { RecipientName = "Kim, Jason" })));
        Assert.False(first.IsOneActWith(Returned(Request, ToOwner with { ReceivedByName = "Lee Brooks" })));
        Assert.False(first.IsOneActWith(Returned(Request, ToOwner with { Identification = EvidenceIdentification.Passport })));

        // Nor is it one with an item that went to a person of the agency.
        var lent = new Harness().AtLab();
        Assert.False(first.IsOneActWith(EvidenceHandOff.Read(lent.Chain, lent.Last.Id)));
        Assert.False(EvidenceHandOff.Read(lent.Chain, lent.Last.Id).IsOneActWith(first));
    }

    [Fact]
    public void An_item_that_goes_to_a_party_names_who_took_it_or_who_there_has_it()
    {
        var stored = new Harness().Accepted();
        stored.Refused("evidence.party-person", i => i.CarryOut(Request, EvidenceDispositionKind.TransferPermanently, ToLab, null, null, stored.By(Custodian2)));
        var handed = stored.Do(i => i.CarryOut(Request, EvidenceDispositionKind.TransferPermanently, ToLab, Clerk, null, stored.By(Custodian2)));
        Assert.Equal(("DPS-LAB", "Clerk Moss", "C-9", "2026-CR-118"), (handed.ToPartyCode, handed.ToPartyPersonName, handed.ToPartyPersonNumber, handed.ExternalReference));

        // Out with the party already: it stays with whoever has it there, unless someone else is named.
        var out1 = new Harness().AtLab();
        var kept = out1.Do(i => i.CarryOut(Request, EvidenceDispositionKind.KeptByParty, TermsOf(EvidenceDispositionKind.KeptByParty), null, null, out1.By(Custodian2)));
        Assert.Equal(("Analyst Kim", "L-55", "KEPT-7"), (kept.ToPartyPersonName, kept.ToPartyPersonNumber, kept.ExternalReference));
        var out2 = new Harness().AtLab();
        var other = out2.Do(i => i.CarryOut(Request, EvidenceDispositionKind.TransferPermanently, ToLab, Clerk with { Reference = null }, null, out2.By(Custodian2)));
        Assert.Equal(("Clerk Moss", "C-9", null), (other.ToPartyPersonName, other.ToPartyPersonNumber, other.ExternalReference));

        // Out with another party, it is not that one's to keep.
        var court = new Harness().AtLab();
        court.Refused(EvidenceDispositionCodes.State, i => i.CarryOut(Request, EvidenceDispositionKind.TransferPermanently, ToLab with { PartyCode = "Court" }, Clerk, null, court.By(Custodian2)));
    }

    [Fact]
    public void A_kept_item_stays_where_it_is_and_only_the_day_to_look_again_moves()
    {
        var h = new Harness().Accepted();
        var before = h.Item.State;
        var e = h.Do(i => CarryOut(h, i, EvidenceDispositionKind.Retain));
        Assert.Equal((EvidenceCustodyKind.Retained, (DateOnly?)Due, (Guid?)Request), (e.Kind, e.ReviewOn, e.DispositionRequestId));
        Assert.Equal((null, null), (e.From, e.To));
        Assert.Equal(before with { ReviewOn = Due, LastSequence = h.Item.LastSequence, LastOccurredAtUtc = h.Item.State.LastOccurredAtUtc }, h.Item.State);
        Assert.False(EvidenceDisposals.EndsCustody(e.Kind));

        // It goes on as any stored item does, and what was decided is not set aside.
        h.Refused("evidence.correct.disposal", i => i.Correct(h.Chain, e.Id, null, null, h.By(Custodian, "Not so")));
        h.Do(i => i.Move(ShelfB, h.By(Custodian)));
        Assert.Equal(Due, h.Item.ReviewOn);
        h.Do(i => i.CarryOut(Request, EvidenceDispositionKind.Retain, Terms with { ReviewOn = Due.AddYears(1) }, null, null, h.By(Custodian2)));
        Assert.Equal(Due.AddYears(1), h.Item.ReviewOn);
        h.Do(i => CarryOut(h, i, EvidenceDispositionKind.Sale));
        Assert.Null(h.Item.ReviewOn);
    }

    [Fact]
    public void A_witnessed_destruction_takes_effect_when_the_witness_confirms_it_and_holds_every_other_act_meanwhile()
    {
        var h = new Harness().Accepted();
        h.Refused("evidence.witness.self", i => CarryOut(h, i, EvidenceDispositionKind.Destroy, Custodian2));
        h.Refused("evidence.disposition.witness", i => CarryOut(h, i, EvidenceDispositionKind.Sale, Witness));
        var destroyed = h.Do(i => CarryOut(h, i, EvidenceDispositionKind.Destroy, Witness));
        Assert.True(h.Item.AwaitsDestructionWitness);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfA.Id, "Destroyed", (Guid?)Witness.UserId, (Guid?)destroyed.Id),
            (h.Item.Status, h.Item.LocationId, h.Item.DisposedKind, h.Item.PendingWitnessUserId, h.Item.PendingWitnessEventId));

        h.Refused("evidence.disposal.pending", i => i.Move(ShelfB, h.By(Custodian)));
        h.Refused("evidence.disposal.pending", i => i.ReportMissing(h.By(Custodian, "Gone")));
        h.Refused("evidence.disposal.pending", i => i.Recount(i.Package with { Quantity = 2 }, Officer, h.By(Custodian)));
        h.Refused("evidence.disposal.pending", i => CarryOut(h, i, EvidenceDispositionKind.Sale));
        h.Refused("evidence.disposal.pending", i => i.RequestReclassification(i.Classification with { CategoryCode = "Other" }, NoStateRules, h.By(Custodian, "Late")));
        h.Refused("evidence.witness.not-named", i => i.ConfirmWitness(destroyed, h.By(Approver)));

        h.Do(i => i.ConfirmWitness(destroyed, h.By(Witness)));
        Assert.Equal((EvidenceStatus.Disposed, "Destroyed", (Guid?)null, (Guid?)null), (h.Item.Status, h.Item.DisposedKind, h.Item.LocationId, h.Item.PendingWitnessEventId));
        Assert.False(h.Item.AwaitsDestructionWitness);
        h.Refused("evidence.correct.disposal", i => i.Correct(h.Chain, destroyed.Id, null, null, h.By(Custodian, "Not so")));
        h.Refused("evidence.correct.confirmed", i => i.Correct(h.Chain, h.Last.Id, null, null, h.By(Custodian, "Not so")));
    }

    [Fact]
    public void A_destruction_nobody_confirmed_is_set_aside_by_a_correction_and_the_item_is_as_before()
    {
        var h = new Harness().Accepted();
        var before = h.Item.State;
        var destroyed = h.Do(i => CarryOut(h, i, EvidenceDispositionKind.Destroy, Witness));
        h.Refused("evidence.correct.no-movement", i => i.Correct(h.Chain, destroyed.Id, null, EvidenceEndpoint.At(ShelfB), h.By(Custodian, "Another shelf")));
        h.Do(i => i.Correct(h.Chain, destroyed.Id, null, null, h.By(Custodian, "It was the wrong bag")));
        Assert.Equal(before with { LastSequence = h.Item.LastSequence, LastOccurredAtUtc = h.Item.State.LastOccurredAtUtc }, h.Item.State);
        h.Refused("evidence.answer.nothing", i => i.ConfirmWitness(destroyed, h.By(Witness)));
        h.Do(i => i.Move(ShelfB, h.By(Custodian)));
    }

    [Fact]
    public void An_item_written_off_and_found_is_in_storage_again_as_any_other()
    {
        var h = new Harness().Missing();
        h.Do(i => CarryOut(h, i, EvidenceDispositionKind.WriteOff));
        h.Refused("evidence.location.inactive", i => i.Found(OldShelf, h.By(Custodian)));
        var found = h.Do(i => i.Found(ShelfB, h.By(Custodian)));
        Assert.Null(found.From);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfB.Id, (string?)null), (h.Item.Status, h.Item.LocationId, h.Item.DisposedKind));
        h.Do(i => i.Move(ShelfA, h.By(Custodian)));
        h.Do(i => CarryOut(h, i, EvidenceDispositionKind.Destroy));
        h.Refused("evidence.disposed", i => i.Found(ShelfB, h.By(Custodian)));
    }

    /// <summary>What a count that was open meanwhile says of an item it did not find.</summary>
    [Fact]
    public void An_item_written_off_during_a_count_is_missing_from_it_and_one_destroyed_or_found_elsewhere_is_not()
    {
        bool MovedMeanwhile(Harness h, int opened) => EvidenceInventory.MovedMeanwhile(
            new EvidenceCountedItem(h.Item.Id, h.Item.TagNumber, h.Item.LastSequence, h.Item.Status, h.Item.State.Location, null),
            h.Chain.Where(e => e.Sequence > opened), ShelfA.Id);

        var lost = new Harness().Accepted();
        var opened = lost.Item.LastSequence;
        Assert.Equal(ShelfA.Id, lost.Item.LocationId);
        lost.Do(i => i.CheckOut(Lab, "LAB", Due, null, lost.By(Custodian)));
        var extended = lost.Do(i => i.ExtendCheckout(Due.AddDays(3), lost.By(Custodian)));
        lost.Do(i => i.CheckIn(ShelfB, true, lost.By(Custodian)));
        var report = lost.Do(i => i.ReportMissing(lost.By(Custodian, "Not on the shelf.")));
        lost.Do(i => i.ConfirmMissing(report, lost.By(Approver)));
        lost.Do(i => CarryOut(lost, i, EvidenceDispositionKind.WriteOff));
        Assert.False(MovedMeanwhile(lost, opened));
        lost.Do(i => i.Correct(lost.Chain, extended.Id, null, null, lost.By(Custodian, "It was never extended.")));
        Assert.False(MovedMeanwhile(lost, opened));
        lost.Do(i => i.Found(ShelfB, lost.By(Custodian)));
        Assert.True(MovedMeanwhile(lost, opened));

        var destroyed = new Harness().Accepted();
        opened = destroyed.Item.LastSequence;
        destroyed.Do(i => CarryOut(destroyed, i, EvidenceDispositionKind.Destroy));
        Assert.True(MovedMeanwhile(destroyed, opened));
    }

    /// <summary>One custodian would end its custody again with no request, past any hold it is under since.</summary>
    [Fact]
    public void The_find_of_an_item_written_off_is_not_set_aside_but_where_it_was_put_is_corrected()
    {
        var h = new Harness().Missing();
        h.Do(i => CarryOut(h, i, EvidenceDispositionKind.WriteOff));
        var found = h.Do(i => i.Found(ShelfB, h.By(Custodian)));
        h.Refused("evidence.correct.disposal", i => i.Correct(h.Chain, found.Id, null, null, h.By(Custodian, "Not the item after all.")));
        h.Do(i => i.Correct(h.Chain, found.Id, null, EvidenceEndpoint.At(ShelfA), h.By(Custodian, "On the other shelf.")));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)ShelfA.Id), (h.Item.Status, h.Item.LocationId));

        // Missing again and found, with no write-off in between: that find is a slip like any other.
        var report = h.Do(i => i.ReportMissing(h.By(Custodian, "Not on the shelf.")));
        h.Do(i => i.ConfirmMissing(report, h.By(Approver)));
        var again = h.Do(i => i.Found(ShelfB, h.By(Custodian)));
        h.Do(i => i.Correct(h.Chain, again.Id, null, null, h.By(Custodian, "Another item.")));
        Assert.Equal(EvidenceStatus.Missing, h.Item.Status);
    }

    [Fact]
    public void A_disposition_is_carried_out_only_on_a_request()
    {
        var h = new Harness().Accepted();
        Assert.Throws<ArgumentException>(() => h.Item.CarryOut(Guid.Empty, EvidenceDispositionKind.Sale, Terms, null, null, h.By(Custodian2)));
        Assert.Equal(Enum.GetValues<EvidenceDispositionKind>().Length, Enum.GetValues<EvidenceCustodyKind>().Count(EvidenceDisposals.CarriesOut));
        foreach (var kind in Enum.GetValues<EvidenceDispositionKind>())
            Assert.True(EvidenceDisposals.CarriesOut(EvidenceDisposals.KindOf(kind)));
    }
}

internal static class HarnessExtensions
{
    public static T Also<T>(this T value, Action<T> act)
    {
        act(value);
        return value;
    }
}
