using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>
/// What a custody event records (roadmap 1.11, the table under "The evidence item and its chain"). Every act on an item is one
/// event in the item's one sequence: the moves, the hand-offs, and also the second person's confirmations and the
/// reclassification requests and their answers (owner, 9 December 2026, on #641: no separate confirmation or reclassification
/// table, so the item's state moves only with an event, D25). The last nine carry out a disposition request
/// (<see cref="EvidenceDisposals"/>). Stored by name, so a kind added later changes no column.
/// </summary>
public enum EvidenceCustodyKind
{
    /// <summary>The officer takes the item in: into a temporary location (a drop locker) or handed to a named custodian.</summary>
    Submitted = 0,

    /// <summary>The intake witness, or the witness of a recount, a reseal or a destruction, confirms in their own session (D5, D4, D15).</summary>
    WitnessConfirmed = 1,

    /// <summary>A custodian who is not the submitter takes the item into a storage location and fixes its values (D4, D5).</summary>
    Accepted = 2,

    /// <summary>A custodian sends the item back to the submitter, with the reason.</summary>
    Rejected = 3,

    /// <summary>The submitter, holding a rejected item, submits it again.</summary>
    Resubmitted = 4,

    /// <summary>A custodian moves the item from one storage location to another.</summary>
    Moved = 5,

    /// <summary>A custodian takes the item out of storage to an agency user (pending their receipt) or an outside party.</summary>
    CheckedOut = 6,

    /// <summary>The holder hands the item to another agency user (pending their receipt) or an outside party.</summary>
    HandedOver = 7,

    /// <summary>The named receiver completes a pending hand-off in their own session (D7).</summary>
    Received = 8,

    /// <summary>The giver cancels a pending hand-off before it is received (D7).</summary>
    Withdrawn = 9,

    /// <summary>An agency user receives the item back from an outside party.</summary>
    ReturnedFromParty = 10,

    /// <summary>A custodian takes the item back into a storage location.</summary>
    CheckedIn = 11,

    /// <summary>A custodian sets a new due date on a checkout, with no movement.</summary>
    CheckoutExtended = 12,

    /// <summary>A custodian recounts the item (quantity, amount, weight), with a witness who confirms; takes effect on the confirmation.</summary>
    Recounted = 13,

    /// <summary>A custodian repackages or reseals the item, with a witness who confirms; takes effect on the confirmation.</summary>
    Resealed = 14,

    /// <summary>A custodian asks to change the custody reason, category, class, seizure basis or pawnshop flag (D2).</summary>
    ReclassifyRequested = 15,

    /// <summary>A holder of <c>evidence.approve-disposition</c> who did not ask confirms the change (D2).</summary>
    ReclassifyConfirmed = 16,

    /// <summary>A holder of <c>evidence.approve-disposition</c> who did not ask declines the change; nothing changes.</summary>
    ReclassifyRefused = 17,

    /// <summary>A custodian reports the item missing; it takes effect when someone else confirms it.</summary>
    ReportedMissing = 18,

    /// <summary>A holder of <c>evidence.approve-disposition</c> who did not report it confirms the item missing.</summary>
    MissingConfirmed = 19,

    /// <summary>A custodian puts a missing item, one reported missing, or one written off, into a storage location.</summary>
    Found = 20,

    /// <summary>A custodian sets an earlier event aside, with a reason, possibly with the right from and to (D6).</summary>
    Corrected = 21,

    /// <summary>Custody ends: given back to its owner, or to whoever the request names (D17). It records who they were and what they showed.</summary>
    ReleasedToOwner = 22,

    /// <summary>Custody ends: destroyed, in the way it records. With a witness named it takes effect on their confirmation (D15).</summary>
    Destroyed = 23,

    /// <summary>Custody ends: sold, auctioned or donated by the agency.</summary>
    Sold = 24,

    /// <summary>Custody ends: delivered to the city's or county's designee, who disposes of it.</summary>
    Delivered = 25,

    /// <summary>Custody ends: forfeited or converted to the agency's use.</summary>
    Converted = 26,

    /// <summary>Custody ends: to another agency, a court or a laboratory, for good; from storage, or where it already is.</summary>
    TransferredPermanently = 27,

    /// <summary>Custody ends: the court it was out to kept it, or the laboratory used it up.</summary>
    KeptByParty = 28,

    /// <summary>Custody ends: a missing item is written off. It can still be <see cref="Found"/>.</summary>
    WrittenOff = 29,

    /// <summary>The item is kept, with a day to look at it again: no custody ends and nothing moves.</summary>
    Retained = 30,
}

/// <summary>
/// One entry in an evidence item's chain of custody (roadmap 1.11, D6). Inserted once and never updated or deleted: the context
/// refuses a change or a delete of one (<c>EvidenceAppendOnlyGuard</c>). A wrong entry is set aside by a later
/// <see cref="EvidenceCustodyKind.Corrected"/> entry naming it. Each entry keeps, as they were when it was recorded, the path of
/// every location it names (codes and names, D10) and the name and badge or staff number of every agency user it names (owner,
/// 9 December 2026), so a renamed location or a renamed or deleted account changes no printed history.
/// </summary>
/// <remarks>
/// Not an aggregate: it is made only by <see cref="EvidenceItem"/>, whose row moves in the same save (D25), and gets the
/// jurisdiction and agency query filters by hand. Its columns are flat (no owned types), so a row read back has exactly the
/// values written on SQLite and on PostgreSQL. Amounts and weights are kept at their column's scale and times to the
/// millisecond, which the aggregate enforces.
/// </remarks>
public sealed class EvidenceCustodyEvent : IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 150;
    public const int NumberMaxLength = 30;
    public const int CodeMaxLength = 100;
    public const int PathMaxLength = 800;
    public const int ExternalReferenceMaxLength = 50;
    public const int ReasonMaxLength = 500;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceItemId { get; private set; }

    /// <summary>1 for the <see cref="EvidenceCustodyKind.Submitted"/> that made the item, then one more for each event; unique per item.</summary>
    public int Sequence { get; private set; }

    public EvidenceCustodyKind Kind { get; private set; }

    /// <summary>When it happened: entered, or the server's time (D8). To the millisecond.</summary>
    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>When the server recorded it. To the millisecond.</summary>
    public DateTime RecordedAtUtc { get; private set; }

    /// <summary>Recorded more than <see cref="EvidenceItem.LateEntryAfter"/> after it happened: it carries a reason and prints as late (D8).</summary>
    public bool IsLateEntry { get; private set; }

    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;
    public string? RecordedByNumber { get; private set; }

    public Guid? FromLocationId { get; private set; }
    public string? FromLocationPath { get; private set; }
    public Guid? FromUserId { get; private set; }
    public string? FromUserName { get; private set; }
    public string? FromUserNumber { get; private set; }

    /// <summary>The outside party (a value of the agency's <c>EvidenceExternalParty</c> picklist).</summary>
    public string? FromPartyCode { get; private set; }
    public string? FromPartyPersonName { get; private set; }
    public string? FromPartyPersonNumber { get; private set; }

    public Guid? ToLocationId { get; private set; }
    public string? ToLocationPath { get; private set; }
    public Guid? ToUserId { get; private set; }
    public string? ToUserName { get; private set; }
    public string? ToUserNumber { get; private set; }
    public string? ToPartyCode { get; private set; }

    /// <summary>The outside party's receiving person, as typed; with <see cref="ToPartyPersonNumber"/>, their organisation's staff or badge number, never a government identity document's (D7).</summary>
    public string? ToPartyPersonName { get; private set; }
    public string? ToPartyPersonNumber { get; private set; }

    /// <summary>Why it was checked out (a value of the agency's <c>EvidenceCheckoutPurpose</c> picklist).</summary>
    public string? PurposeCode { get; private set; }

    /// <summary>When a checkout is due back: a calendar date of the agency.</summary>
    public DateOnly? DueOn { get; private set; }

    /// <summary>The outside party's own reference, such as a lab case number.</summary>
    public string? ExternalReference { get; private set; }

    /// <summary>Whether the seal was intact, on acceptance and check-in.</summary>
    public bool? SealIntact { get; private set; }

    // The item's values before and after, on Submitted (after only), Resubmitted, Accepted, Recounted and Resealed (D4).
    public int? OldQuantity { get; private set; }
    public int? NewQuantity { get; private set; }
    public string? OldPackagingCode { get; private set; }
    public string? NewPackagingCode { get; private set; }
    public string? OldSealNumber { get; private set; }
    public string? NewSealNumber { get; private set; }
    public decimal? OldCurrencyAmount { get; private set; }
    public decimal? NewCurrencyAmount { get; private set; }
    public decimal? OldGrossWeight { get; private set; }
    public decimal? NewGrossWeight { get; private set; }
    public string? OldWeightUnit { get; private set; }
    public string? NewWeightUnit { get; private set; }

    // What a reclassification may change, before and after: the values at intake on Submitted (after only), the change asked for
    // on ReclassifyRequested and the change made on ReclassifyConfirmed (D2; attack of 9 December 2026).
    public EvidenceCustodyReason? OldCustodyReason { get; private set; }
    public EvidenceCustodyReason? NewCustodyReason { get; private set; }
    public string? OldCategoryCode { get; private set; }
    public string? NewCategoryCode { get; private set; }
    public string? OldRetentionClass { get; private set; }
    public string? NewRetentionClass { get; private set; }
    public EvidenceSeizureBasis? OldSeizureBasis { get; private set; }
    public EvidenceSeizureBasis? NewSeizureBasis { get; private set; }
    public bool? OldIsFromPawnshop { get; private set; }
    public bool? NewIsFromPawnshop { get; private set; }

    /// <summary>The second person present who confirms in their own session: at intake (D5), at a recount or reseal (D4), at a destruction (D15).</summary>
    public Guid? WitnessUserId { get; private set; }
    public string? WitnessName { get; private set; }
    public string? WitnessNumber { get; private set; }

    /// <summary>
    /// The earlier event this one answers: the hand-off a <see cref="EvidenceCustodyKind.Received"/> or
    /// <see cref="EvidenceCustodyKind.Withdrawn"/> completes or cancels, the act a confirmation or a refusal answers.
    /// </summary>
    public Guid? RefersToEventId { get; private set; }

    /// <summary>For <see cref="EvidenceCustodyKind.Corrected"/>, the event it sets aside.</summary>
    public Guid? CorrectsEventId { get; private set; }

    /// <summary>Why: a rejection, a correction, a reclassification, a refusal, a missing report, a late entry. Never in an audit row.</summary>
    public string? Reason { get; private set; }

    /// <summary>The disposition request this act carries out, on every kind of <see cref="EvidenceDisposals"/> and no other.</summary>
    public Guid? DispositionRequestId { get; private set; }

    /// <summary>For <see cref="EvidenceCustodyKind.Retained"/>, when the kept item is looked at again: a calendar date of the agency.</summary>
    public DateOnly? ReviewOn { get; private set; }

    /// <summary>For <see cref="EvidenceCustodyKind.Destroyed"/>, how (a value of the agency's <c>EvidenceDestructionMethod</c> picklist).</summary>
    public string? DestructionMethodCode { get; private set; }

    /// <summary>
    /// What whoever carried a disposition out said was so, where the state's law asks it of them (<see cref="EvidenceAttestations.Write"/>);
    /// null where it asks nothing.
    /// </summary>
    public string? Attestations { get; private set; }

    /// <summary>
    /// For <see cref="EvidenceCustodyKind.ReleasedToOwner"/>, whom the item went back to, by the name approved. Never their name record: this
    /// row never changes, so it could not follow a merge. The request it carries out has the record.
    /// </summary>
    public string? RecipientName { get; private set; }

    /// <summary>Who took it, where that was not the recipient: an organization's person, or someone sent for it.</summary>
    public string? ReceivedByName { get; private set; }

    /// <summary>The kind of identification whoever took it showed, never its number (D7).</summary>
    public EvidenceIdentification? IdentificationSeen { get; private set; }

    private EvidenceCustodyEvent() { } // EF Core materialization

    /// <summary><see cref="Attestations"/>, each.</summary>
    public IReadOnlyList<EvidenceAttestation> Attested => EvidenceAttestations.Read(Attestations);

    /// <summary>Where the item came from, as this event records it.</summary>
    public EvidenceEndpoint? From => EvidenceEndpoint.Read(FromLocationId, FromLocationPath, FromUserId, FromUserName, FromUserNumber,
        FromPartyCode, FromPartyPersonName, FromPartyPersonNumber);

    /// <summary>Where the item went, as this event records it.</summary>
    public EvidenceEndpoint? To => EvidenceEndpoint.Read(ToLocationId, ToLocationPath, ToUserId, ToUserName, ToUserNumber,
        ToPartyCode, ToPartyPersonName, ToPartyPersonNumber);

    /// <summary>The values before, where the event carries them.</summary>
    public EvidencePackage? OldPackage => OldQuantity is { } quantity
        ? new EvidencePackage(quantity, OldPackagingCode, OldSealNumber, OldCurrencyAmount, OldGrossWeight, OldWeightUnit)
        : null;

    /// <summary>The values after, where the event carries them.</summary>
    public EvidencePackage? NewPackage => NewQuantity is { } quantity
        ? new EvidencePackage(quantity, NewPackagingCode, NewSealNumber, NewCurrencyAmount, NewGrossWeight, NewWeightUnit)
        : null;

    /// <summary>The classification before, where the event carries it.</summary>
    public EvidenceClassification? OldClassification => OldCustodyReason is { } reason
        ? new EvidenceClassification(reason, OldCategoryCode ?? string.Empty, OldRetentionClass ?? string.Empty, OldSeizureBasis, OldIsFromPawnshop)
        : null;

    /// <summary>The classification after, where the event carries it.</summary>
    public EvidenceClassification? NewClassification => NewCustodyReason is { } reason
        ? new EvidenceClassification(reason, NewCategoryCode ?? string.Empty, NewRetentionClass ?? string.Empty, NewSeizureBasis, NewIsFromPawnshop)
        : null;

    /// <summary>The person this event names as witness.</summary>
    public EvidencePerson? Witness => WitnessUserId is { } id ? new EvidencePerson(id, WitnessName ?? string.Empty, WitnessNumber) : null;

    /// <summary>Who recorded it.</summary>
    public EvidencePerson RecordedBy => new(RecordedByUserId, RecordedByName, RecordedByNumber);

    /// <summary>Every agency user this event names: who recorded it, its from and to users, its witness (D15 reads them in PR 5a).</summary>
    public IEnumerable<Guid> NamedUserIds()
    {
        yield return RecordedByUserId;
        if (FromUserId is { } from) yield return from;
        if (ToUserId is { } to) yield return to;
        if (WitnessUserId is { } witness) yield return witness;
    }

    /// <summary>Made by <see cref="EvidenceItem"/> only: every rule is checked before this runs.</summary>
    internal static EvidenceCustodyEvent Create(EvidenceItem item, int sequence, EvidenceCustodyKind kind, EvidenceEventTimes times,
        EvidencePerson by, EvidenceEventDetails details)
    {
        var row = new EvidenceCustodyEvent
        {
            Id = Guid.NewGuid(),
            JurisdictionId = item.JurisdictionId,
            AgencyId = item.AgencyId,
            EvidenceItemId = item.Id,
            Sequence = sequence,
            Kind = kind,
            OccurredAtUtc = times.OccurredAtUtc,
            RecordedAtUtc = times.RecordedAtUtc,
            IsLateEntry = times.IsLate,
            RecordedByUserId = by.UserId,
            RecordedByName = by.Name,
            RecordedByNumber = by.Number,
            PurposeCode = details.PurposeCode,
            DueOn = details.DueOn,
            ExternalReference = details.ExternalReference,
            SealIntact = details.SealIntact,
            RefersToEventId = details.RefersToEventId,
            CorrectsEventId = details.CorrectsEventId,
            Reason = times.Reason,
            DispositionRequestId = details.DispositionRequestId,
            ReviewOn = details.ReviewOn,
            DestructionMethodCode = details.DestructionMethodCode,
            Attestations = EvidenceAttestations.Write(details.Attested),
            RecipientName = details.Release?.RecipientName,
            ReceivedByName = details.Release?.ReceivedByName,
            IdentificationSeen = details.Release?.Identification,
        };
        row.SetFrom(details.From);
        row.SetTo(details.To);
        row.SetPackages(details.OldPackage, details.NewPackage);
        row.SetClassifications(details.OldClassification, details.NewClassification);
        if (details.Witness is { } witness)
        {
            row.WitnessUserId = witness.UserId;
            row.WitnessName = witness.Name;
            row.WitnessNumber = witness.Number;
        }
        return row;
    }

    /// <summary>
    /// This event as a correction says it should have been: the same event with the correction's from and to where the correction
    /// gives them. Used only by the replay; never saved.
    /// </summary>
    internal EvidenceCustodyEvent WithEndpoints(EvidenceEndpoint? from, EvidenceEndpoint? to)
    {
        var copy = (EvidenceCustodyEvent)MemberwiseClone();
        if (from is not null)
            copy.SetFrom(from);
        if (to is not null)
            copy.SetTo(to);
        return copy;
    }

    private void SetFrom(EvidenceEndpoint? endpoint)
    {
        FromLocationId = endpoint?.Location?.Id;
        FromLocationPath = endpoint?.Location?.Path;
        FromUserId = endpoint?.User?.UserId;
        FromUserName = endpoint?.User?.Name;
        FromUserNumber = endpoint?.User?.Number;
        FromPartyCode = endpoint?.Party?.PartyCode;
        FromPartyPersonName = endpoint?.Party?.PersonName;
        FromPartyPersonNumber = endpoint?.Party?.PersonNumber;
    }

    private void SetTo(EvidenceEndpoint? endpoint)
    {
        ToLocationId = endpoint?.Location?.Id;
        ToLocationPath = endpoint?.Location?.Path;
        ToUserId = endpoint?.User?.UserId;
        ToUserName = endpoint?.User?.Name;
        ToUserNumber = endpoint?.User?.Number;
        ToPartyCode = endpoint?.Party?.PartyCode;
        ToPartyPersonName = endpoint?.Party?.PersonName;
        ToPartyPersonNumber = endpoint?.Party?.PersonNumber;
    }

    private void SetPackages(EvidencePackage? before, EvidencePackage? after)
    {
        OldQuantity = before?.Quantity;
        OldPackagingCode = before?.PackagingCode;
        OldSealNumber = before?.SealNumber;
        OldCurrencyAmount = before?.CurrencyAmount;
        OldGrossWeight = before?.GrossWeight;
        OldWeightUnit = before?.WeightUnit;
        NewQuantity = after?.Quantity;
        NewPackagingCode = after?.PackagingCode;
        NewSealNumber = after?.SealNumber;
        NewCurrencyAmount = after?.CurrencyAmount;
        NewGrossWeight = after?.GrossWeight;
        NewWeightUnit = after?.WeightUnit;
    }

    private void SetClassifications(EvidenceClassification? before, EvidenceClassification? after)
    {
        OldCustodyReason = before?.Reason;
        OldCategoryCode = before?.CategoryCode;
        OldRetentionClass = before?.RetentionClass;
        OldSeizureBasis = before?.SeizureBasis;
        OldIsFromPawnshop = before?.IsFromPawnshop;
        NewCustodyReason = after?.Reason;
        NewCategoryCode = after?.CategoryCode;
        NewRetentionClass = after?.RetentionClass;
        NewSeizureBasis = after?.SeizureBasis;
        NewIsFromPawnshop = after?.IsFromPawnshop;
    }
}

/// <summary>The fields of one event besides its kind, times and recorder; what each kind carries is the aggregate's to decide.</summary>
internal sealed record EvidenceEventDetails
{
    public EvidenceEndpoint? From { get; init; }
    public EvidenceEndpoint? To { get; init; }
    public string? PurposeCode { get; init; }
    public DateOnly? DueOn { get; init; }
    public string? ExternalReference { get; init; }
    public bool? SealIntact { get; init; }
    public EvidencePackage? OldPackage { get; init; }
    public EvidencePackage? NewPackage { get; init; }
    public EvidenceClassification? OldClassification { get; init; }
    public EvidenceClassification? NewClassification { get; init; }
    public EvidencePerson? Witness { get; init; }
    public Guid? RefersToEventId { get; init; }
    public Guid? CorrectsEventId { get; init; }
    public Guid? DispositionRequestId { get; init; }
    public DateOnly? ReviewOn { get; init; }
    public string? DestructionMethodCode { get; init; }
    public IReadOnlyCollection<EvidenceAttestation> Attested { get; init; } = [];
    public EvidenceRelease? Release { get; init; }
}

/// <summary>When an event happened and was recorded, whether that makes it late, and the reason it carries.</summary>
internal sealed record EvidenceEventTimes(DateTime OccurredAtUtc, DateTime RecordedAtUtc, bool IsLate, string? Reason);
