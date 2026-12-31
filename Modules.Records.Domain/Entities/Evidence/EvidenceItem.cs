using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>Where an evidence item is in its custody (D25). Stored by name.</summary>
public enum EvidenceStatus
{
    /// <summary>Submitted by an officer and not yet accepted into storage (or sent back to them).</summary>
    Submitted = 0,
    InStorage = 1,

    /// <summary>On its way to an agency user, who has not yet recorded receiving it (D7).</summary>
    InTransit = 2,

    /// <summary>Out of storage with an agency user or an outside party.</summary>
    CheckedOut = 3,
    Missing = 4,

    /// <summary>Custody ended by a disposition: only one written off comes back, when it is found.</summary>
    Disposed = 5,
}

/// <summary>Why the agency holds an item (D2). Stored by name.</summary>
public enum EvidenceCustodyReason
{
    Evidence = 0,
    FoundProperty = 1,
    Safekeeping = 2,
    ForDestruction = 3,
}

/// <summary>
/// Why a firearm or weapon was seized, where the agency's state records it (D2, D18; <see cref="StateProfile.EvidenceSeizureBases"/>):
/// Texas, an offense involving a weapon (CCP art. 18.19), an emergency detention (CCP art. 18.191), or another basis (art. 18.17).
/// Stored by name.
/// </summary>
public enum EvidenceSeizureBasis
{
    WeaponOffense = 0,
    EmergencyDetention = 1,
    Other = 2,
}

/// <summary>
/// One item the agency holds as evidence or property (roadmap 1.11, D1): the agency's custody of one shared property item, taken
/// in from one of its reports, with a tag that names it for ever (D3), the item as described at intake (D4), and its chain of
/// custody (<see cref="EvidenceCustodyEvent"/>, D6). Never deleted or soft deleted.
/// </summary>
/// <remarks>
/// <para>
/// The item keeps its current state in columns (D25) and moves them only by recording an event: each method below checks the
/// act's facts, builds the event, and runs it through <see cref="EvidenceChainReplay.Apply"/>, the function that also replays the
/// whole chain, and returns the event for the caller to add in the same save. The event's sequence number and the item's row
/// version (bumped by every event, since <see cref="LastSequence"/> moves) make two acts on one item at once a conflict (D9).
/// </para>
/// <para>
/// Who may record each act is the handler's to check (the permissions of D23 and visibility); the item checks the rules that
/// compare people within its chain: a custodian never accepts their own submission, only the named receiver receives, only the
/// giver withdraws, a second person confirms what needs one.
/// </para>
/// </remarks>
public sealed class EvidenceItem : AggregateRoot, IMultiTenant, IUnitOwned
{
    public const int NotesMaxLength = 2000;
    public const int OwnerTypeMaxLength = 20;

    /// <summary>How far ahead of the server an entered time may be (a scan station's clock runs fast).</summary>
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>An event recorded longer than this after it happened is a late entry, with a reason (D8).</summary>
    public static readonly TimeSpan LateEntryAfter = TimeSpan.FromMinutes(15);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The submitting officer's primary unit, stamped once by the context when the item is first saved (D1).</summary>
    public Guid? OwningUnitId { get; private set; }

    /// <summary>Unique in the agency for ever and never changed (D3).</summary>
    public string TagNumber { get; private set; } = string.Empty;

    public Guid PropertyItemId { get; private set; }

    /// <summary>The report it was taken in from: incident, arrest or citation (<see cref="InvolvementOwnerTypes"/>).</summary>
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }

    /// <summary>The item's number on that report, which survives role moves and unlinking (D1).</summary>
    public int ReportItemNumber { get; private set; }

    public EvidenceCustodyReason CustodyReason { get; private set; }
    public string CategoryCode { get; private set; } = string.Empty;
    public string RetentionClass { get; private set; } = string.Empty;
    public EvidenceSeizureBasis? SeizureBasis { get; private set; }
    public bool? IsFromPawnshop { get; private set; }

    /// <summary>The item as the report described it at intake (D4): another agency's later correction of the shared item changes nothing here.</summary>
    public ReportPropertySnapshot IntakeCopy { get; private set; } = null!;

    public int Quantity { get; private set; }
    public string? PackagingCode { get; private set; }
    public string? SealNumber { get; private set; }
    public decimal? CurrencyAmount { get; private set; }
    public decimal? GrossWeight { get; private set; }
    public string? WeightUnit { get; private set; }

    /// <summary>Editable, up to <see cref="NotesMaxLength"/>; never in an event. An audit entry has them only among its old and new values (roadmap 1.4).</summary>
    public string? Notes { get; private set; }

    public Guid SubmittedByUserId { get; private set; }

    /// <summary>The submitter's name and badge or staff number as the submission recorded them.</summary>
    public string SubmittedByName { get; private set; } = string.Empty;
    public string? SubmittedByNumber { get; private set; }
    /// <summary>When the server recorded the submission (never an entered occurred time): retention clocks count from it (owner, 9 December 2026).</summary>
    public DateTime SubmittedAtUtc { get; private set; }
    public Guid? IntakeWitnessUserId { get; private set; }
    public DateTime? IntakeWitnessConfirmedAtUtc { get; private set; }

    public EvidenceStatus Status { get; private set; }
    public Guid? LocationId { get; private set; }

    /// <summary>The location's path as the event that put the item there recorded it (D10), so the next event's from repeats it.</summary>
    public string? LocationPath { get; private set; }

    public Guid? HolderUserId { get; private set; }

    /// <summary>The holder's name and badge or staff number as the event that gave them the item recorded them (owner, 9 December 2026).</summary>
    public string? HolderUserName { get; private set; }
    public string? HolderUserNumber { get; private set; }

    /// <summary>The outside party holding it, with the person who received it as typed (D7).</summary>
    public string? HolderPartyCode { get; private set; }
    public string? HolderPartyPersonName { get; private set; }
    public string? HolderPartyPersonNumber { get; private set; }

    public Guid? PendingReceiverUserId { get; private set; }
    public Guid? PendingHandOffEventId { get; private set; }
    public DateOnly? DueOn { get; private set; }

    /// <summary>How the item's custody ended, or ends once the witness of its destruction confirms it (<see cref="AwaitsDestructionWitness"/>).</summary>
    public string? DisposedKind { get; private set; }

    /// <summary>When a kept item is looked at again (<see cref="EvidenceCustodyKind.Retained"/>).</summary>
    public DateOnly? ReviewOn { get; private set; }

    public Guid? PendingWitnessUserId { get; private set; }
    public Guid? PendingWitnessEventId { get; private set; }
    public Guid? PendingMissingEventId { get; private set; }
    public Guid? PendingReclassificationEventId { get; private set; }

    /// <summary>The sequence of the item's last event: the next one is one more (D9).</summary>
    public int LastSequence { get; private set; }

    /// <summary>The latest occurred time in its chain: no later event may have happened before it (D8).</summary>
    public DateTime LastOccurredAtUtc { get; private set; }

    private EvidenceItem() { } // EF Core materialization: must not raise events.

    /// <summary>The state the columns hold (D25), to compare with <see cref="EvidenceChainReplay.Replay"/>.</summary>
    public EvidenceCustodyState State => new()
    {
        Status = Status,
        Location = LocationId is { } location ? new EvidenceLocationRef(location, LocationPath ?? string.Empty) : null,
        Holder = HolderUserId is { } holder ? new EvidencePerson(holder, HolderUserName ?? string.Empty, HolderUserNumber) : null,
        HolderParty = HolderPartyCode is null ? null : new EvidenceOutsideParty(HolderPartyCode, HolderPartyPersonName ?? string.Empty, HolderPartyPersonNumber),
        PendingReceiverUserId = PendingReceiverUserId,
        PendingHandOffEventId = PendingHandOffEventId,
        DueOn = DueOn,
        DisposedKind = DisposedKind,
        ReviewOn = ReviewOn,
        Package = Package,
        Classification = Classification,
        SubmittedBy = new EvidencePerson(SubmittedByUserId, SubmittedByName, SubmittedByNumber),
        SubmittedAtUtc = SubmittedAtUtc,
        IntakeWitnessUserId = IntakeWitnessUserId,
        IntakeWitnessConfirmedAtUtc = IntakeWitnessConfirmedAtUtc,
        PendingWitnessUserId = PendingWitnessUserId,
        PendingWitnessEventId = PendingWitnessEventId,
        PendingMissingEventId = PendingMissingEventId,
        PendingReclassificationEventId = PendingReclassificationEventId,
        LastSequence = LastSequence,
        LastOccurredAtUtc = LastOccurredAtUtc,
    };

    /// <summary>Its destruction is recorded and waits for its witness (<see cref="EvidenceCustodyState.AwaitsDestructionWitness"/>).</summary>
    public bool AwaitsDestructionWitness => State.AwaitsDestructionWitness;

    public EvidencePackage Package => new(Quantity, PackagingCode, SealNumber, CurrencyAmount, GrossWeight, WeightUnit);

    public EvidenceClassification Classification => new(CustodyReason, CategoryCode, RetentionClass, SeizureBasis, IsFromPawnshop);

    // ------------------------------------------------------------------
    // Intake (D1 to D5)
    // ------------------------------------------------------------------

    /// <summary>
    /// Takes an item into evidence: the item and its first event, <see cref="EvidenceCustodyKind.Submitted"/>, recorded by the
    /// submitting officer into a temporary location or to a named custodian (D5). The handler has checked the report, the entry's
    /// role (not Stolen or lost, D2), the tag's source and that it is unused (D3), the class from the category raised by the item's
    /// facts (D12), and whether the class needs an intake witness (<c>EvidenceIntakeWitness</c>); a witness, when named, confirms
    /// in their own session before a custodian accepts the item.
    /// </summary>
    public static (EvidenceItem Item, EvidenceCustodyEvent Submitted) TakeIn(
        EvidenceIntake intake, EvidenceDropOff dropOff, EvidencePerson? witness, EvidenceAct act)
    {
        ArgumentNullException.ThrowIfNull(intake);
        ArgumentNullException.ThrowIfNull(dropOff);
        ArgumentNullException.ThrowIfNull(act);

        if (intake.JurisdictionId == Guid.Empty)
            throw new DomainException("evidence.jurisdiction", "An evidence item belongs to a jurisdiction.");
        if (intake.AgencyId == Guid.Empty)
            throw new DomainException("evidence.agency", "An evidence item belongs to an agency.");
        var tag = EvidenceTags.NormalizePrePrinted(intake.TagNumber)
            ?? throw new DomainException("evidence.tag", $"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
        if (intake.PropertyItemId == Guid.Empty)
            throw new DomainException("evidence.property", "Name the property item taken in.");
        if (!InvolvementOwnerTypes.IsSupported(intake.OwnerType) || intake.OwnerId == Guid.Empty || intake.ReportItemNumber < 1)
            throw new DomainException("evidence.report", "Take the item in from an incident, arrest or citation it is on.");
        ArgumentNullException.ThrowIfNull(intake.IntakeCopy);

        var classification = EvidenceClassification.Checked(intake.Classification, intake.StateRules);
        var package = EvidencePackage.Checked(intake.Package, classification.RetentionClass);
        var by = EvidencePerson.Checked(act.By, "officer submitting it");

        var item = new EvidenceItem
        {
            Id = Guid.NewGuid(),
            JurisdictionId = intake.JurisdictionId,
            AgencyId = intake.AgencyId,
            TagNumber = tag,
            PropertyItemId = intake.PropertyItemId,
            OwnerType = intake.OwnerType,
            OwnerId = intake.OwnerId,
            ReportItemNumber = intake.ReportItemNumber,
            IntakeCopy = intake.IntakeCopy.Copy(),
            Notes = CheckedNotes(intake.Notes),
        };

        // The item's creation is told first: its first custody event's change row follows it.
        item.AddDomainEvent(new EvidenceItemTakenInDomainEvent(item.Id, item.JurisdictionId, item.AgencyId, item.TagNumber,
            classification.Reason.ToString(), classification.RetentionClass));
        var submitted = item.Record(EvidenceCustodyKind.Submitted, act with { By = by }, new EvidenceEventDetails
        {
            From = EvidenceEndpoint.With(by),
            To = SubmitTarget(dropOff),
            NewPackage = package,
            NewClassification = classification,
            Witness = witness is null ? null : EvidencePerson.Checked(witness, "witness"),
        });
        return (item, submitted);
    }

    /// <summary>The witness named on a submission, recount, reseal or destruction confirms it, in their own session (D4, D5, D15).</summary>
    public EvidenceCustodyEvent ConfirmWitness(EvidenceCustodyEvent pending, EvidenceAct act) =>
        Record(EvidenceCustodyKind.WitnessConfirmed, act, new EvidenceEventDetails { RefersToEventId = Answering(pending, PendingWitnessEventId) },
            find: Only(pending));

    /// <summary>
    /// A custodian who is not the submitter accepts the item into a storage location, confirming or correcting its values, which
    /// are then fixed (D4, D5).
    /// </summary>
    public EvidenceCustodyEvent Accept(EvidencePlace into, EvidencePackage values, bool sealIntact, EvidenceAct act)
    {
        RequireStorage(into);
        return Record(EvidenceCustodyKind.Accepted, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.At(into),
            OldPackage = Package,
            NewPackage = EvidencePackage.Checked(values, RetentionClass),
            SealIntact = sealIntact,
        });
    }

    /// <summary>A custodian sends a submission back to its submitter; the act's reason says why.</summary>
    public EvidenceCustodyEvent Reject(EvidenceAct act) =>
        Record(EvidenceCustodyKind.Rejected, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(new EvidencePerson(SubmittedByUserId, SubmittedByName, SubmittedByNumber)),
        }, reasonRequired: true);

    /// <summary>The submitter, holding a rejected item, submits it again, with its values and its witness where the class needs one.</summary>
    public EvidenceCustodyEvent Resubmit(EvidenceDropOff dropOff, EvidencePackage values, EvidencePerson? witness, EvidenceAct act)
    {
        ArgumentNullException.ThrowIfNull(dropOff);
        return Record(EvidenceCustodyKind.Resubmitted, act, new EvidenceEventDetails
        {
            From = Here(),
            To = SubmitTarget(dropOff),
            OldPackage = Package,
            NewPackage = EvidencePackage.Checked(values, RetentionClass),
            Witness = witness is null ? null : EvidencePerson.Checked(witness, "witness"),
        });
    }

    // ------------------------------------------------------------------
    // Movement (D7)
    // ------------------------------------------------------------------

    /// <summary>A custodian moves the item to another storage location.</summary>
    public EvidenceCustodyEvent Move(EvidencePlace to, EvidenceAct act)
    {
        RequireStorage(to);
        return Record(EvidenceCustodyKind.Moved, act, new EvidenceEventDetails { From = Here(), To = EvidenceEndpoint.At(to) });
    }

    /// <summary>
    /// A custodian checks the item out of storage to an agency user, who records receiving it in their own session (at once when
    /// the custodian takes it themselves), with its purpose and due date.
    /// </summary>
    public EvidenceCustodyEvent CheckOut(EvidencePerson to, string purposeCode, DateOnly dueOn, EvidenceAct act) =>
        Record(EvidenceCustodyKind.CheckedOut, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidencePerson.Checked(to, "person it goes to")),
            PurposeCode = CheckedCode(purposeCode, "evidence.checkout.purpose", "Choose the purpose of the checkout."),
            DueOn = CheckedDue(dueOn, act),
        });

    /// <summary>
    /// A custodian checks the item out of storage to an outside party (a lab, a court), temporary, with its purpose, due date, the
    /// receiving person and the party's own reference; the receipt is printed for signature (PR 7a).
    /// </summary>
    public EvidenceCustodyEvent CheckOut(EvidenceOutsideParty to, string purposeCode, DateOnly dueOn, string? externalReference, EvidenceAct act) =>
        Record(EvidenceCustodyKind.CheckedOut, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidenceOutsideParty.Checked(to)),
            PurposeCode = CheckedCode(purposeCode, "evidence.checkout.purpose", "Choose the purpose of the checkout."),
            DueOn = CheckedDue(dueOn, act),
            ExternalReference = CheckedReference(externalReference),
        });

    /// <summary>The person who has the item hands it to another agency user, who records receiving it in their own session (D7).</summary>
    public EvidenceCustodyEvent HandOver(EvidencePerson to, EvidenceAct act) =>
        Record(EvidenceCustodyKind.HandedOver, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidencePerson.Checked(to, "person it goes to")),
        });

    /// <summary>The person who has the item hands it to an outside party, temporary, with a due date and the party's reference (D7).</summary>
    public EvidenceCustodyEvent HandOver(EvidenceOutsideParty to, string? purposeCode, DateOnly dueOn, string? externalReference, EvidenceAct act) =>
        Record(EvidenceCustodyKind.HandedOver, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidenceOutsideParty.Checked(to)),
            PurposeCode = string.IsNullOrWhiteSpace(purposeCode) ? null
                : CheckedCode(purposeCode, "evidence.checkout.purpose", "Choose the purpose from the list."),
            DueOn = CheckedDue(dueOn, act),
            ExternalReference = CheckedReference(externalReference),
        });

    /// <summary>The named receiver completes a pending hand-off, in their own session (D7).</summary>
    public EvidenceCustodyEvent Receive(EvidenceCustodyEvent handOff, EvidenceAct act) =>
        Record(EvidenceCustodyKind.Received, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidencePerson.Checked(act.By, "person receiving it")),
            RefersToEventId = Answering(handOff, PendingHandOffEventId),
        });

    /// <summary>The giver cancels a hand-off before it is received: the item is back where it was (D7).</summary>
    public EvidenceCustodyEvent Withdraw(EvidenceCustodyEvent handOff, EvidenceAct act)
    {
        var refersTo = Answering(handOff, PendingHandOffEventId);
        return Record(EvidenceCustodyKind.Withdrawn, act, new EvidenceEventDetails
        {
            From = Here(),
            To = handOff.From,
            RefersToEventId = refersTo,
        }, find: Only(handOff));
    }

    /// <summary>The agency user receiving the item back from an outside party records it.</summary>
    public EvidenceCustodyEvent ReturnFromParty(EvidenceAct act) =>
        Record(EvidenceCustodyKind.ReturnedFromParty, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.With(EvidencePerson.Checked(act.By, "person receiving it")),
        });

    /// <summary>A custodian takes the item back into a storage location from whoever has it.</summary>
    public EvidenceCustodyEvent CheckIn(EvidencePlace into, bool sealIntact, EvidenceAct act)
    {
        RequireStorage(into);
        return Record(EvidenceCustodyKind.CheckedIn, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.At(into),
            SealIntact = sealIntact,
        });
    }

    /// <summary>A custodian sets a new due date on a checkout.</summary>
    public EvidenceCustodyEvent ExtendCheckout(DateOnly dueOn, EvidenceAct act) =>
        Record(EvidenceCustodyKind.CheckoutExtended, act, new EvidenceEventDetails { DueOn = CheckedDue(dueOn, act) });

    // ------------------------------------------------------------------
    // Recounts, reseals and reclassification (D2, D4)
    // ------------------------------------------------------------------

    /// <summary>A custodian recounts the item (quantity, amount, weight); the new counts take effect when the witness confirms.</summary>
    public EvidenceCustodyEvent Recount(EvidencePackage values, EvidencePerson witness, EvidenceAct act) =>
        RecordRecount(EvidenceCustodyKind.Recounted, values, witness, act);

    /// <summary>A custodian repackages or reseals the item; the new packaging and seal take effect when the witness confirms.</summary>
    public EvidenceCustodyEvent Reseal(EvidencePackage values, EvidencePerson witness, EvidenceAct act) =>
        RecordRecount(EvidenceCustodyKind.Resealed, values, witness, act);

    /// <summary>
    /// A custodian asks to change the custody reason, category, class, seizure basis or pawnshop flag (D2); the act's reason says
    /// why. Nothing changes until a holder of <c>evidence.approve-disposition</c> who did not ask confirms it. A change of class
    /// carries the item's values as the new class records them (owner, 9 December 2026, on #648): <paramref name="values"/>, the
    /// item's own but for a counted amount on becoming <c>Currency</c> or a weight dropped on leaving <c>Drugs</c>; null keeps the
    /// item's values, which must then fit the new class. The values before stay on the events.
    /// </summary>
    public EvidenceCustodyEvent RequestReclassification(EvidenceClassification next, EvidenceStateRules rules, EvidenceAct act,
        EvidencePackage? values = null)
    {
        var classification = EvidenceClassification.Checked(next, rules);
        var newValues = values is null ? null : ReclassifiedValues(values, classification.RetentionClass);
        return Record(EvidenceCustodyKind.ReclassifyRequested, act, new EvidenceEventDetails
        {
            OldClassification = Classification,
            NewClassification = classification,
            OldPackage = newValues is null ? null : Package,
            NewPackage = newValues,
        }, reasonRequired: true);
    }

    /// <summary>
    /// Someone other than the requester confirms the change asked for, with the values it carries: it takes effect.
    /// </summary>
    public EvidenceCustodyEvent ConfirmReclassification(EvidenceCustodyEvent request, EvidenceAct act) =>
        Record(EvidenceCustodyKind.ReclassifyConfirmed, act, new EvidenceEventDetails
        {
            RefersToEventId = Answering(request, PendingReclassificationEventId),
            OldClassification = request.OldClassification,
            NewClassification = request.NewClassification,
            OldPackage = request.OldPackage,
            NewPackage = request.NewPackage,
        }, find: Only(request));

    /// <summary>Someone other than the requester declines the change; the act's reason says why. Nothing changes.</summary>
    public EvidenceCustodyEvent RefuseReclassification(EvidenceCustodyEvent request, EvidenceAct act) =>
        Record(EvidenceCustodyKind.ReclassifyRefused, act, new EvidenceEventDetails
        {
            RefersToEventId = Answering(request, PendingReclassificationEventId),
        }, reasonRequired: true, find: Only(request));

    // ------------------------------------------------------------------
    // Missing and found
    // ------------------------------------------------------------------

    /// <summary>A custodian reports the item missing; the act's reason says where it was expected. It takes effect when confirmed.</summary>
    public EvidenceCustodyEvent ReportMissing(EvidenceAct act) =>
        Record(EvidenceCustodyKind.ReportedMissing, act, new EvidenceEventDetails(), reasonRequired: true);

    /// <summary>A holder of <c>evidence.approve-disposition</c> who did not report it confirms the item missing.</summary>
    public EvidenceCustodyEvent ConfirmMissing(EvidenceCustodyEvent report, EvidenceAct act) =>
        Record(EvidenceCustodyKind.MissingConfirmed, act, new EvidenceEventDetails
        {
            From = Here(),
            RefersToEventId = Answering(report, PendingMissingEventId),
        }, find: Only(report));

    /// <summary>
    /// A custodian puts a missing item, one reported missing, or one written off, into a storage location. Of one written off the handler has
    /// checked that the agency did not take the property in again meanwhile (D1).
    /// </summary>
    public EvidenceCustodyEvent Found(EvidencePlace into, EvidenceAct act)
    {
        RequireStorage(into);
        return Record(EvidenceCustodyKind.Found, act, new EvidenceEventDetails
        {
            From = Here(),
            To = EvidenceEndpoint.At(into),
        });
    }

    // ------------------------------------------------------------------
    // Dispositions carried out (D14 to D16)
    // ------------------------------------------------------------------

    /// <summary>
    /// A custodian carries out what was approved on a disposition request: the item's custody ends in the way asked for, or it is kept until
    /// a later day. The request says whether it may (<see cref="EvidenceDispositionRequest.CarryOutProblems"/>) and takes the event
    /// (<see cref="EvidenceDispositionRequest.CarryOut"/>) in the same save.
    /// </summary>
    /// <param name="terms">The terms approved: the party, the method, the day.</param>
    /// <param name="receipt">Who took it for the party, and their reference. Left out for an item already with the party, it is whoever has it there.</param>
    /// <param name="witness">For a destruction: the second person, on whose confirmation it takes effect.</param>
    /// <param name="attested">What the rules have whoever does it say is so, of this item.</param>
    /// <param name="release">For a return: whom it went back to, what they showed, and who took it for them.</param>
    public EvidenceCustodyEvent CarryOut(Guid requestId, EvidenceDispositionKind kind, EvidenceDispositionTerms terms,
        EvidencePartyReceipt? receipt, EvidencePerson? witness, EvidenceAct act, IReadOnlyCollection<EvidenceAttestation>? attested = null,
        EvidenceRelease? release = null)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (requestId == Guid.Empty)
            throw new ArgumentException("A disposition is carried out on its request.", nameof(requestId));
        var custodyKind = EvidenceDisposals.KindOf(kind);
        EvidenceOutsideParty? party = null;
        if (EvidenceDisposals.GoesToAParty(custodyKind))
        {
            var there = HolderPartyCode == terms.PartyCode && string.IsNullOrWhiteSpace(receipt?.PersonName);
            party = EvidenceOutsideParty.Checked(new EvidenceOutsideParty(terms.PartyCode!,
                (there ? HolderPartyPersonName : receipt?.PersonName)!, there ? HolderPartyPersonNumber : receipt?.PersonNumber));
        }
        return Record(custodyKind, act, new EvidenceEventDetails
        {
            From = custodyKind == EvidenceCustodyKind.Retained ? null : Here(),
            To = party is null ? null : EvidenceEndpoint.With(party),
            ExternalReference = party is null ? null : CheckedReference(terms.PartyReference ?? receipt?.Reference),
            Witness = witness is null ? null : EvidencePerson.Checked(witness, "witness"),
            DispositionRequestId = requestId,
            ReviewOn = terms.ReviewOn,
            DestructionMethodCode = terms.DestructionMethodCode,
            Attested = attested ?? [],
            Release = custodyKind == EvidenceCustodyKind.ReleasedToOwner ? EvidenceRelease.Checked(release) : null,
        });
    }

    // ------------------------------------------------------------------
    // Corrections (D6)
    // ------------------------------------------------------------------

    /// <summary>
    /// A custodian sets an earlier event aside, with the act's reason, and where it moved the item, possibly with the right
    /// <paramref name="from"/> and <paramref name="to"/> (D6). <paramref name="chain"/> is every event of the item. Refused for what
    /// may not be corrected (the rules beside the table) and unless the chain replays without a refusal with the correction in the
    /// event's place; the item's state is then the replay's.
    /// </summary>
    public EvidenceCustodyEvent Correct(IReadOnlyCollection<EvidenceCustodyEvent> chain, Guid eventId, EvidenceEndpoint? from,
        EvidenceEndpoint? to, EvidenceAct act)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count != LastSequence || chain.Any(e => e.EvidenceItemId != Id))
            throw new DomainException("evidence.correct.chain", "Read the item's whole chain before correcting it.");

        var target = chain.FirstOrDefault(e => e.Id == eventId)
            ?? throw new DomainException("evidence.correct.target", "The event to correct is not in this item's chain.");
        // Where it really went is a place in use now, of the kind the act puts items in: a drop locker for a submission, a
        // storage location for every other act. Where it came from is history and is checked only by the replay.
        if (to?.Location is not null)
        {
            var place = to.Place ?? throw new DomainException("evidence.correct.to", "Choose the location from the agency's locations.");
            if (target.Kind is EvidenceCustodyKind.Submitted or EvidenceCustodyKind.Resubmitted)
                SubmitTarget(EvidenceDropOff.IntoLocation(place));
            else
                RequireStorage(place);
        }
        var times = Times(act, reasonRequired: true);
        var by = EvidencePerson.Checked(act.By, "custodian");
        var correction = EvidenceCustodyEvent.Create(this, LastSequence + 1, EvidenceCustodyKind.Corrected, times, by,
            new EvidenceEventDetails
            {
                CorrectsEventId = target.Id,
                From = from is null ? null : Checked(from),
                To = to is null ? null : Checked(to),
            });

        var replay = EvidenceChainReplay.Replay(chain.Append(correction));
        if (!replay.Succeeded)
            throw new DomainException(replay.Code ?? "evidence.correct.replay",
                $"The chain would not hold with that correction: {replay.Message}");
        SetState(replay.State!);
        Raise(correction);
        return correction;
    }

    // ------------------------------------------------------------------
    // Notes and deletion
    // ------------------------------------------------------------------

    /// <summary>Changes the notes (D4: never in an event); a change that changes nothing records nothing.</summary>
    public void UpdateNotes(string? notes)
    {
        var next = CheckedNotes(notes);
        if (next == Notes)
            return;
        Notes = next;
        AddDomainEvent(new EvidenceItemNotesUpdatedDomainEvent(Id, JurisdictionId, AgencyId, TagNumber));
    }

    /// <summary>An evidence item is never deleted (D6): its custody ends by a disposition.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("evidence.never-deleted", "An evidence item is never deleted; its custody ends by a disposition.");

    public override void Restore(Guid userId) =>
        throw new DomainException("evidence.never-deleted", "An evidence item is never deleted.");

    void IUnitOwned.StampOwningUnit(Guid unitId) => OwningUnitId ??= unitId;

    /// <summary>The unit is the submitter's, stamped once (D1): an evidence item does not move to another unit.</summary>
    void IUnitOwned.ChangeOwningUnit(Guid unitId, string unitName, IModificationContext context, TimeSpan lockTimeout, string? previousUnitName) =>
        throw new DomainException("evidence.unit-fixed", "An evidence item keeps the unit of the officer who submitted it.");

    // ------------------------------------------------------------------
    // Recording
    // ------------------------------------------------------------------

    /// <summary>
    /// The values a reclassification records: checked against the new class, or a refusal; null when they are the item's own, so a
    /// request that changes no value records none.
    /// </summary>
    private EvidencePackage? ReclassifiedValues(EvidencePackage values, string retentionClass)
    {
        EvidencePackage checkedValues;
        try
        {
            checkedValues = EvidencePackage.Checked(values, retentionClass);
        }
        catch (DomainException refusal)
        {
            throw new DomainException("evidence.reclassify.values", $"The item's values do not fit that class: {refusal.Message}");
        }
        return checkedValues == Package ? null : checkedValues;
    }

    private EvidenceCustodyEvent RecordRecount(EvidenceCustodyKind kind, EvidencePackage values, EvidencePerson witness, EvidenceAct act) =>
        Record(kind, act, new EvidenceEventDetails
        {
            OldPackage = Package,
            NewPackage = EvidencePackage.Checked(values, RetentionClass),
            Witness = EvidencePerson.Checked(witness, "witness"),
        });

    /// <summary>
    /// Builds the next event, applies it through the chain's rules, moves the columns to the state it gives, and raises its change
    /// row's domain event. Nothing changes when a rule refuses it.
    /// </summary>
    private EvidenceCustodyEvent Record(EvidenceCustodyKind kind, EvidenceAct act, EvidenceEventDetails details,
        bool reasonRequired = false, Func<Guid, EvidenceCustodyEvent?>? find = null)
    {
        ArgumentNullException.ThrowIfNull(act);
        var by = EvidencePerson.Checked(act.By, "person recording it");
        var times = Times(act, reasonRequired);
        var row = EvidenceCustodyEvent.Create(this, LastSequence + 1, kind, times, by, details);
        var next = EvidenceChainReplay.Apply(kind == EvidenceCustodyKind.Submitted ? null : State, row, find ?? (_ => null));
        SetState(next);
        Raise(row);
        return row;
    }

    private void Raise(EvidenceCustodyEvent row) =>
        AddDomainEvent(new EvidenceCustodyEventRecordedDomainEvent(Id, JurisdictionId, AgencyId, TagNumber, row.Id, row.Sequence,
            row.Kind.ToString(), row.FromLocationId, row.ToLocationId, row.FromUserId, row.ToUserId, row.RefersToEventId,
            row.CorrectsEventId, row.IsLateEntry));

    /// <summary>
    /// When it happened and was recorded (D8): an omitted time is the server's; an entered one may be ahead of the server by no more
    /// than <see cref="AllowedClockSkew"/>, and is never before the item's previous event. Late by more than
    /// <see cref="LateEntryAfter"/>, it needs a reason. Both to the millisecond, so they read back the same from either database.
    /// </summary>
    private EvidenceEventTimes Times(EvidenceAct act, bool reasonRequired)
    {
        var now = Millisecond(Utc(act.NowUtc));
        var occurred = act.OccurredAtUtc is { } entered ? Millisecond(Utc(entered)) : now;
        if (occurred > now + AllowedClockSkew)
            throw new DomainException("evidence.occurred-future", "It cannot have happened in the future.");
        if (LastSequence > 0 && occurred < LastOccurredAtUtc)
            throw new DomainException("evidence.occurred-order",
                "It cannot have happened before the item's previous event. Record a correction of that event instead.");
        if (occurred > now)
            occurred = now;

        var isLate = now - occurred > LateEntryAfter;
        var reason = string.IsNullOrWhiteSpace(act.Reason) ? null : act.Reason.Trim();
        if (reason is { Length: > EvidenceCustodyEvent.ReasonMaxLength })
            throw new DomainException("evidence.reason-length", $"Keep the reason to {EvidenceCustodyEvent.ReasonMaxLength} characters.");
        if (reason is null && (reasonRequired || isLate))
            throw new DomainException("evidence.reason-required",
                isLate && !reasonRequired ? "It is recorded more than 15 minutes after it happened: say why." : "Give the reason.");
        return new EvidenceEventTimes(occurred, now, isLate, reason);
    }

    private void SetState(EvidenceCustodyState state)
    {
        Status = state.Status;
        LocationId = state.Location?.Id;
        LocationPath = state.Location?.Path;
        HolderUserId = state.Holder?.UserId;
        HolderUserName = state.Holder?.Name;
        HolderUserNumber = state.Holder?.Number;
        HolderPartyCode = state.HolderParty?.PartyCode;
        HolderPartyPersonName = state.HolderParty?.PersonName;
        HolderPartyPersonNumber = state.HolderParty?.PersonNumber;
        PendingReceiverUserId = state.PendingReceiverUserId;
        PendingHandOffEventId = state.PendingHandOffEventId;
        DueOn = state.DueOn;
        DisposedKind = state.DisposedKind;
        ReviewOn = state.ReviewOn;
        Quantity = state.Package.Quantity;
        PackagingCode = state.Package.PackagingCode;
        SealNumber = state.Package.SealNumber;
        CurrencyAmount = state.Package.CurrencyAmount;
        GrossWeight = state.Package.GrossWeight;
        WeightUnit = state.Package.WeightUnit;
        CustodyReason = state.Classification.Reason;
        CategoryCode = state.Classification.CategoryCode;
        RetentionClass = state.Classification.RetentionClass;
        SeizureBasis = state.Classification.SeizureBasis;
        IsFromPawnshop = state.Classification.IsFromPawnshop;
        SubmittedByUserId = state.SubmittedBy.UserId;
        SubmittedByName = state.SubmittedBy.Name;
        SubmittedByNumber = state.SubmittedBy.Number;
        SubmittedAtUtc = state.SubmittedAtUtc;
        IntakeWitnessUserId = state.IntakeWitnessUserId;
        IntakeWitnessConfirmedAtUtc = state.IntakeWitnessConfirmedAtUtc;
        PendingWitnessUserId = state.PendingWitnessUserId;
        PendingWitnessEventId = state.PendingWitnessEventId;
        PendingMissingEventId = state.PendingMissingEventId;
        PendingReclassificationEventId = state.PendingReclassificationEventId;
        LastSequence = state.LastSequence;
        LastOccurredAtUtc = state.LastOccurredAtUtc;
    }

    /// <summary>Where the item is now, as the next event's from: its location, holder or party as recorded when it got there.</summary>
    private EvidenceEndpoint? Here() => State.Whereabouts;

    /// <summary>
    /// Refuses a drop-off a submission could not go to (an inactive or non-temporary location), so intake can check it before it
    /// reserves a tag number.
    /// </summary>
    public static void CheckDropOff(EvidenceDropOff dropOff)
    {
        ArgumentNullException.ThrowIfNull(dropOff);
        SubmitTarget(dropOff);
    }

    private static EvidenceEndpoint SubmitTarget(EvidenceDropOff dropOff)
    {
        if (dropOff.Place is { } place)
        {
            if (!place.IsActive)
                throw new DomainException("evidence.location.inactive", "That location is no longer in use.");
            if (!place.IsTemporary)
                throw new DomainException("evidence.submit.storage", "Officers submit into a temporary location, such as a drop locker.");
            if (string.IsNullOrWhiteSpace(place.Path) || place.Path.Length > EvidenceCustodyEvent.PathMaxLength)
                throw new DomainException("evidence.location.path", "Name the location with its path.");
            return EvidenceEndpoint.At(place);
        }
        if (dropOff.Custodian is { } custodian)
            return EvidenceEndpoint.With(EvidencePerson.Checked(custodian, "custodian"));
        throw new DomainException("evidence.submit.to", "Submit it into a temporary location or to a custodian.");
    }

    private static void RequireStorage(EvidencePlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        if (!place.IsActive)
            throw new DomainException("evidence.location.inactive", "That location is no longer in use.");
        if (place.IsTemporary)
            throw new DomainException("evidence.location.temporary", "Put it in a storage location, not a temporary one.");
        if (string.IsNullOrWhiteSpace(place.Path) || place.Path.Length > EvidenceCustodyEvent.PathMaxLength)
            throw new DomainException("evidence.location.path", "Name the location with its path.");
    }

    private static EvidenceEndpoint Checked(EvidenceEndpoint endpoint) =>
        endpoint.User is { } user ? EvidenceEndpoint.With(EvidencePerson.Checked(user, "person"))
        : endpoint.Party is { } party ? EvidenceEndpoint.With(EvidenceOutsideParty.Checked(party))
        : endpoint.Location is { } location && location.Path.Length <= EvidenceCustodyEvent.PathMaxLength ? endpoint
        : throw new DomainException("evidence.location.path", "Name the location with its path.");

    /// <summary>The id of the pending event <paramref name="answered"/> is, or a refusal when it is not this item's pending one.</summary>
    private Guid Answering(EvidenceCustodyEvent answered, Guid? pending)
    {
        ArgumentNullException.ThrowIfNull(answered);
        if (answered.EvidenceItemId != Id || answered.Id != pending)
            throw new DomainException("evidence.answer.nothing", "That is not what this item is waiting for.");
        return answered.Id;
    }

    private static Func<Guid, EvidenceCustodyEvent?> Only(EvidenceCustodyEvent e) => id => id == e.Id ? e : null;

    private static string CheckedCode(string? code, string errorCode, string message)
    {
        var trimmed = code?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > EvidenceCustodyEvent.CodeMaxLength
            ? throw new DomainException(errorCode, message)
            : trimmed;
    }

    private static string? CheckedReference(string? reference)
    {
        var trimmed = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        return trimmed is { Length: > EvidenceCustodyEvent.ExternalReferenceMaxLength }
            ? throw new DomainException("evidence.reference", $"The party's reference is at most {EvidenceCustodyEvent.ExternalReferenceMaxLength} characters.")
            : trimmed;
    }

    /// <summary>A due date is not before the day it happened (a day's allowance for the agency's time zone; the handler checks the agency's today).</summary>
    private static DateOnly CheckedDue(DateOnly dueOn, EvidenceAct act)
    {
        var occurred = Utc(act.OccurredAtUtc ?? act.NowUtc);
        return dueOn < DateOnly.FromDateTime(occurred).AddDays(-1)
            ? throw new DomainException("evidence.due", "The due date cannot be before the day it went out.")
            : dueOn;
    }

    private static string? CheckedNotes(string? notes)
    {
        var trimmed = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        return trimmed is { Length: > NotesMaxLength }
            ? throw new DomainException("evidence.notes", $"Keep the notes to {NotesMaxLength} characters.")
            : trimmed;
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static DateTime Millisecond(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}

/// <summary>
/// What the handler establishes before an item is taken in (D1 to D4, D12): the agency, the tag, the report entry, the intake
/// copy, the classification with the state's rules, the values entered and the notes.
/// </summary>
public sealed record EvidenceIntake(
    Guid JurisdictionId,
    Guid AgencyId,
    string TagNumber,
    Guid PropertyItemId,
    string OwnerType,
    Guid OwnerId,
    int ReportItemNumber,
    ReportPropertySnapshot IntakeCopy,
    EvidenceClassification Classification,
    EvidenceStateRules StateRules,
    EvidencePackage Package,
    string? Notes);
