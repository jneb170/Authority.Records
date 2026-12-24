using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// What intake made (roadmap 1.11, D3): the new item's id and tag, and its first custody event. Names the item it made, so the
/// access row of the intake says which item it is.
/// </summary>
public sealed record EvidenceTakenIn(Guid Id, string TagNumber, Guid EventId, long Version) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.EvidenceItem, Id)];
}

/// <summary>One act a request recorded: the item, its tag, the event and its place in the chain, and the item's new version.</summary>
/// <param name="Sequence">Null, as <paramref name="Version"/> is, of an item the caller is told of by its tag alone (<see cref="EvidenceItemDto.TagOnly"/>): it would count its chain.</param>
public sealed record EvidenceActRecorded(Guid ItemId, string TagNumber, Guid EventId, int? Sequence, EvidenceCustodyKind Kind, long? Version)
    : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.EvidenceItem, ItemId);
}

/// <summary>What a batch of custody acts recorded (D9): one act per item, in the order the items were named.</summary>
public sealed record EvidenceBatchRecorded(IReadOnlyList<EvidenceActRecorded> Items) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Select(i => i.GetAuditSubject());
}

/// <summary>
/// The item as described at intake (D4): the fields of the report's copy of the property item when it was taken in. A copy
/// taken from a vehicle record withholds the VIN, owner-applied number, make, model and colour from a reader who may not read
/// the vehicle index (roadmap 1.9 D24), as the report's property does.
/// </summary>
public sealed record EvidenceIntakeCopyDto(
    string PropertyDescriptionCode,
    bool IsIdentifiable,
    string? ArticleTypeCode,
    string? Make,
    string? Model,
    string SerialNumberState,
    string? SerialNumberAsMarked,
    string? OwnerAppliedNumberAsMarked,
    string? Color,
    string? Size,
    string? Description,
    string? GunTypeCode,
    string? GunMakeCode,
    string? Caliber,
    decimal? BarrelLength,
    long SourceRecordNumber,
    DateTime CopiedAtUtc,
    bool VehicleDetailsWithheld)
{
    /// <summary>
    /// The item is a vehicle that leads back to a victim with a pseudonym on its report (the owner's ruling of 23 December 2026): its serial
    /// (the VIN), its owner-applied number, <see cref="SourceRecordNumber"/> (0) and <see cref="EvidenceItemDto.PropertyItemId"/> are left out.
    /// </summary>
    public bool VictimVehicleWithheld { get; init; }
}

/// <summary>
/// One evidence item (roadmap 1.11): what it is and why it is held (D1, D2, D12), its tag (D3), its copy and values (D4), who
/// submitted it (D5) and where it is now (D25), with what waits on it. The report it came from is named only to a reader who may
/// see that report (its kind, scope and restrictions); the item is named as the view's subject, and the report too when shown.
/// </summary>
/// <param name="TagOnly">
/// The item is under a legal hold, and the reader is told its tag, where it is kept (<paramref name="LocationId"/> and
/// <paramref name="LocationPath"/>, null while it is on no shelf) and that: everything else is null, whether or not there is any of it.
/// Without it, only what may be missing of any item is.
/// </param>
/// <param name="PropertyItemId">Null when the item is withheld (<see cref="EvidenceIntakeCopyDto.VictimVehicleWithheld"/>).</param>
/// <param name="DisposedKind">
/// The kind of the custody event that ended its custody; of an item still in storage, of the destruction that waits for its witness
/// (<paramref name="PendingWitnessEventId"/>).
/// </param>
/// <param name="ReviewOn">Of an item kept by a disposition: the day to look at it again.</param>
/// <param name="Version">The item's version: send it back to change the notes.</param>
public sealed record EvidenceItemDto(
    Guid Id,
    string TagNumber,
    bool TagOnly,
    Guid? PropertyItemId,
    string? OwnerType,
    Guid? OwnerId,
    int? ReportItemNumber,
    EvidenceCustodyReason? CustodyReason,
    string? CategoryCode,
    string? RetentionClass,
    EvidenceSeizureBasis? SeizureBasis,
    bool? IsFromPawnshop,
    EvidenceIntakeCopyDto? IntakeCopy,
    int? Quantity,
    string? PackagingCode,
    string? SealNumber,
    decimal? CurrencyAmount,
    decimal? GrossWeight,
    string? WeightUnit,
    string? Notes,
    Guid? SubmittedByUserId,
    string? SubmittedByName,
    string? SubmittedByNumber,
    DateTime? SubmittedAtUtc,
    Guid? IntakeWitnessUserId,
    DateTime? IntakeWitnessConfirmedAtUtc,
    EvidenceStatus? Status,
    string? DisposedKind,
    DateOnly? ReviewOn,
    Guid? LocationId,
    string? LocationPath,
    Guid? HolderUserId,
    string? HolderUserName,
    string? HolderUserNumber,
    string? HolderPartyCode,
    string? HolderPartyPersonName,
    string? HolderPartyPersonNumber,
    Guid? PendingReceiverUserId,
    Guid? PendingHandOffEventId,
    DateOnly? DueOn,
    Guid? PendingWitnessUserId,
    Guid? PendingWitnessEventId,
    Guid? PendingMissingEventId,
    Guid? PendingReclassificationEventId,
    int? LastSequence,
    long? Version) : IAuditSubjects
{
    /// <summary>An item the reader is told of by its tag alone (<see cref="EvidenceItemRules.TagOnly"/>).</summary>
    public static EvidenceItemDto OfTagOnly(EvidenceItem item) => new(
        item.Id, item.TagNumber, TagOnly: true, PropertyItemId: null, OwnerType: null, OwnerId: null, ReportItemNumber: null, CustodyReason: null,
        CategoryCode: null, RetentionClass: null, SeizureBasis: null, IsFromPawnshop: null, IntakeCopy: null, Quantity: null, PackagingCode: null,
        SealNumber: null, CurrencyAmount: null, GrossWeight: null, WeightUnit: null, Notes: null, SubmittedByUserId: null, SubmittedByName: null,
        SubmittedByNumber: null, SubmittedAtUtc: null, IntakeWitnessUserId: null, IntakeWitnessConfirmedAtUtc: null, Status: null, DisposedKind: null,
        ReviewOn: null, item.LocationId, item.LocationPath, HolderUserId: null, HolderUserName: null, HolderUserNumber: null, HolderPartyCode: null,
        HolderPartyPersonName: null, HolderPartyPersonNumber: null, PendingReceiverUserId: null, PendingHandOffEventId: null, DueOn: null,
        PendingWitnessUserId: null, PendingWitnessEventId: null, PendingMissingEventId: null, PendingReclassificationEventId: null, LastSequence: null,
        Version: null);

    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        yield return AuditSubject.ById(AuditSubjects.EvidenceItem, Id);
        if (OwnerType is not null && OwnerId is { } report)
            yield return AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), report);
    }
}

/// <summary>
/// One event of an item's chain (D6), as it was recorded: who recorded it, when it happened and when it was recorded (a late
/// entry marked, D8), where the item came from and went to, with the paths of locations and the names and numbers of people as
/// they were (owner, 9 December 2026), and what the act carried. An event set aside by a later correction names it
/// (<paramref name="CorrectedByEventId"/>).
/// </summary>
/// <param name="DispositionRequestId">The disposition request the event carries out.</param>
/// <param name="ReviewOn">The day a kept item is looked at again.</param>
/// <param name="Attestations">What whoever carried out the disposition confirmed, where it was asked of them.</param>
/// <param name="RecipientName">For a return, whom the item went back to, by the name approved.</param>
/// <param name="ReceivedByName">Who took it for them, where that was not the recipient.</param>
/// <param name="IdentificationSeen">The kind of identification whoever took it showed.</param>
/// <param name="RecipientNotShown">It went back to someone the reader may not see in the name index, or whom the screens show by a pseudonym.</param>
/// <param name="WordsWithheld">
/// What was typed of a return is left out, as it may name them: the reason, the reference, and who took the item. So it is where the recipient is
/// not shown, and where the request gave the item back to someone else the reader may not see before it was changed. Of any disposal, the reason
/// and the reference are left out where the request has or had an item from a report sealed to the reader.
/// </param>
public sealed record EvidenceCustodyEventDto(
    Guid Id,
    int Sequence,
    EvidenceCustodyKind Kind,
    DateTime OccurredAtUtc,
    DateTime RecordedAtUtc,
    bool IsLateEntry,
    Guid RecordedByUserId,
    string RecordedByName,
    string? RecordedByNumber,
    EvidenceEndpointDto? From,
    EvidenceEndpointDto? To,
    string? PurposeCode,
    DateOnly? DueOn,
    string? ExternalReference,
    bool? SealIntact,
    EvidenceValuesDto? OldValues,
    EvidenceValuesDto? NewValues,
    EvidenceClassificationDto? OldClassification,
    EvidenceClassificationDto? NewClassification,
    Guid? WitnessUserId,
    string? WitnessName,
    string? WitnessNumber,
    Guid? RefersToEventId,
    Guid? CorrectsEventId,
    Guid? CorrectedByEventId,
    string? Reason,
    Guid? DispositionRequestId,
    DateOnly? ReviewOn,
    string? DestructionMethodCode,
    IReadOnlyList<EvidenceAttestation> Attestations,
    string? RecipientName,
    string? ReceivedByName,
    EvidenceIdentification? IdentificationSeen,
    bool RecipientNotShown,
    bool WordsWithheld);

/// <summary>Where an item came from or went to: a location with its path as it was, an agency user, or an outside party; one of them.</summary>
public sealed record EvidenceEndpointDto(
    Guid? LocationId,
    string? LocationPath,
    Guid? UserId,
    string? UserName,
    string? UserNumber,
    string? PartyCode,
    string? PartyPersonName,
    string? PartyPersonNumber)
{
    public static EvidenceEndpointDto? Of(EvidenceEndpoint? endpoint) => endpoint is null
        ? null
        : new(endpoint.Location?.Id, endpoint.Location?.Path, endpoint.User?.UserId, endpoint.User?.Name, endpoint.User?.Number,
            endpoint.Party?.PartyCode, endpoint.Party?.PersonName, endpoint.Party?.PersonNumber);
}

/// <summary>What was sealed in the bag (D4): quantity, packaging, seal number, a counted amount for currency, a gross weight for drugs.</summary>
public sealed record EvidenceValuesDto(int Quantity, string? PackagingCode, string? SealNumber, decimal? CurrencyAmount, decimal? GrossWeight,
    string? WeightUnit)
{
    public static EvidenceValuesDto? Of(EvidencePackage? package) => package is null
        ? null
        : new(package.Quantity, package.PackagingCode, package.SealNumber, package.CurrencyAmount, package.GrossWeight, package.WeightUnit);
}

/// <summary>What decides the item's rules (D2, D12): custody reason, category, retention class, seizure basis and pawnshop flag.</summary>
public sealed record EvidenceClassificationDto(EvidenceCustodyReason CustodyReason, string CategoryCode, string RetentionClass,
    EvidenceSeizureBasis? SeizureBasis, bool? IsFromPawnshop)
{
    public static EvidenceClassificationDto? Of(EvidenceClassification? value) => value is null
        ? null
        : new(value.Reason, value.CategoryCode, value.RetentionClass, value.SeizureBasis, value.IsFromPawnshop);
}

/// <summary>An item's chain of custody, every event in sequence, corrections and late entries marked (D6, D8).</summary>
public sealed record EvidenceChainDto(Guid ItemId, string TagNumber, IReadOnlyList<EvidenceCustodyEventDto> Events) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.EvidenceItem, ItemId)];
}

/// <summary>
/// One item on a list, the tag search or "my evidence": its tag, what it is, where it is and who has it. The report is named
/// only to a reader who may see that report.
/// </summary>
/// <param name="TagOnly">Under a legal hold, and told by its tag and where it is kept alone, as <see cref="EvidenceItemDto.TagOnly"/>: everything else is null.</param>
/// <param name="DisposedKind">
/// The kind of the custody event that ended its custody; of an item still in storage, of the destruction that waits for its witness.
/// </param>
/// <param name="PendingMissingEventId">The report that it is missing which waits for a second person: its status and location are still those before it.</param>
public sealed record EvidenceItemListItemDto(
    Guid Id,
    string TagNumber,
    bool TagOnly,
    EvidenceStatus? Status,
    string? DisposedKind,
    EvidenceCustodyReason? CustodyReason,
    string? CategoryCode,
    string? RetentionClass,
    string? PropertyDescriptionCode,
    Guid? LocationId,
    string? LocationPath,
    Guid? HolderUserId,
    string? HolderUserName,
    string? HolderPartyCode,
    Guid? PendingReceiverUserId,
    Guid? PendingWitnessUserId,
    Guid? PendingMissingEventId,
    DateOnly? DueOn,
    string? OwnerType,
    Guid? OwnerId,
    int? ReportItemNumber,
    Guid? SubmittedByUserId,
    DateTime? SubmittedAtUtc,
    long? Version) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.EvidenceItem, Id);
}

/// <summary>
/// What waits on the signed-in user (D5, D7): the items they hold, the hand-offs on their way to them (received through the
/// confirmations), the submissions handed to them as custodian (accepted or rejected through the custody acts), the submissions
/// and recounts they are named to witness, and their own submissions not yet accepted.
/// </summary>
/// <param name="Holding">An item they have and are told of by its tag alone (<see cref="EvidenceItemListItemDto.TagOnly"/>) is here, and in no other list.</param>
public sealed record MyEvidenceDto(
    IReadOnlyList<EvidenceItemListItemDto> Holding,
    IReadOnlyList<EvidenceItemListItemDto> ToReceive,
    IReadOnlyList<EvidenceItemListItemDto> ToAccept,
    IReadOnlyList<EvidenceItemListItemDto> ToWitness,
    IReadOnlyList<EvidenceItemListItemDto> Submitted) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Holding.Concat(ToReceive).Concat(ToAccept).Concat(ToWitness).Concat(Submitted).Select(i => i.GetAuditSubject()).Distinct();
}
