using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>
/// A protection order as this agency's records hold it (roadmap 1.18), without its confidential details: those come
/// only from <c>GetProtectionOrderConfidentialDetailsQuery</c> (D11). <see cref="Status"/> and
/// <see cref="StatusSentence"/> are worked out from the facts and today's date in the agency's calendar (D2, D3).
/// </summary>
/// <param name="HasConfidentialDetails">True when a protected person's contact details or a place's description are recorded.</param>
public sealed record ProtectionOrderDto(
    Guid Id,
    long RecordNumber,
    Guid TypeId,
    string? TypeLabel,
    string IssuingCourtName,
    string? IssuingCourtOri,
    string? IssuingState,
    string? JudgeName,
    string? CourtCaseNumber,
    DateOnly IssuedOn,
    DateOnly EffectiveOn,
    ProtectionOrderExpiryKind ExpiryKind,
    DateOnly? ExpiresOn,
    TimeOnly? ExpiresAtTime,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    BradyIndicator BradyIndicator,
    PostalAddress? RestrainedAddress,
    // True when the restrained person's address is a protected person's (a shared home): it is withheld here and read
    // with the confidential details (D11).
    bool RestrainedAddressWithheld,
    // True when the restrained person was a juvenile on the issue date and the reader does not hold restricted.juvenile
    // (roadmap 1.3; Texas Family Code 58.008): their date of birth and address are withheld here and from the confidential
    // details. The order, its terms and their name stay, since officers must have the order (Family Code 86.001).
    bool RestrainedJuvenileDetailsWithheld,
    string? OtherTerms,
    ProtectionOrderStatus Status,
    bool ExpiringSoon,
    bool InForce,
    string StatusSentence,
    IReadOnlyList<ProtectionOrderPartyDto> Parties,
    IReadOnlyList<ProtectionOrderConditionDto> Conditions,
    IReadOnlyList<ProtectionOrderPlaceDto> Places,
    IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories,
    bool HasConfidentialDetails,
    bool IsLocked,
    Guid? LockedByUserId,
    DateTime? CreatedAtUtc,
    Guid Version,
    ProtectionOrderServiceState ServiceState,
    ProtectionOrderHistoryDto History,
    // The incident and the arrest the order arose from: null when none is recorded or the caller cannot read that type.
    ProtectionOrderLinkedRecordDto? LinkedIncident,
    ProtectionOrderLinkedRecordDto? LinkedArrest) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ProtectionOrder, Id);
}

/// <summary>
/// A party on the order. The name fields come from the shared name index and are null (withheld) for a caller who
/// cannot read names; <see cref="NameAsOnOrder"/> is what the order itself says.
/// </summary>
public sealed record ProtectionOrderPartyDto(
    Guid Id,
    ProtectionOrderPartyRole Role,
    Guid NameId,
    long? NameRecordNumber,
    string? DisplayName,
    DateTime? DateOfBirth,
    string? NameAsOnOrder,
    Guid? RelationshipId,
    string? RelationshipLabel,
    bool CourtExcludedDetails,
    bool ApplicantAddressProtected,
    bool PseudonymOnFile,
    bool AddressConfidentialityParticipant);

/// <summary>A condition: the agency's item, its NCIC PCO code (08 for a condition no code covers), whom it binds, its details.</summary>
public sealed record ProtectionOrderConditionDto(
    Guid ConditionId,
    string? Label,
    string? Value,
    string NcicCode,
    ConditionAppliesTo AppliesTo,
    string? Details);

/// <summary>A protected place without its description, which is confidential (D11); <see cref="HasDescription"/> says one exists.</summary>
public sealed record ProtectionOrderPlaceDto(
    Guid Id,
    ProtectionOrderPlaceKind Kind,
    decimal? MinimumDistance,
    DistanceUnit? DistanceUnit,
    bool DescriptionOmittedByCourt,
    bool HasDescription);

/// <summary>
/// Something the reader should check, from the type's state rule (D7): an expiry outside the statute's range at issue,
/// the rule when no period is stated, an expiry the law can move, an unserved order the law treats differently. Never a
/// refusal.
/// </summary>
public sealed record ProtectionOrderAdvisoryDto(string Code, string Message);

/// <summary>A row of the protection order list.</summary>
public sealed record ProtectionOrderListItemDto(
    Guid Id,
    long RecordNumber,
    Guid TypeId,
    string? TypeLabel,
    string IssuingCourtName,
    string? CourtCaseNumber,
    DateOnly IssuedOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    ProtectionOrderExpiryKind ExpiryKind,
    DateOnly? ExpiresOn,
    ProtectionOrderStatus Status,
    bool ExpiringSoon,
    bool InForce,
    ProtectionOrderNameSummaryDto? RestrainedPerson,
    IReadOnlyList<ProtectionOrderNameSummaryDto> ProtectedPersons,
    ProtectionOrderServiceState ServiceState) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ProtectionOrder, Id);
}

/// <summary>A party's name for a list. <see cref="DisplayName"/> is null (withheld) for a caller who cannot read names.</summary>
public sealed record ProtectionOrderNameSummaryDto(Guid NameId, long? NameRecordNumber, string? DisplayName);

/// <summary>
/// An order on a person's name record (roadmap 1.18, the name section): the person's side of it, its status and what
/// it forbids. Nothing confidential.
/// <para>
/// A restricted item (<see cref="Restricted"/>; roadmap 1.3, decision 6c) stands for the orders in force that name a person
/// hidden from the reader by D15 whose name matches this one as the duplicate check on create would stop on: only that at
/// least one such order is on file, in <see cref="StatusSentence"/>. It carries no id, number, side, type, status, date,
/// party, condition, place or service (those are null or empty), never how many orders stand behind it, and says
/// <see cref="InForce"/>, which is all it counts. The section sends one at most, first.
/// </para>
/// </summary>
public sealed record ProtectionOrderOnNameDto(
    Guid? Id,
    long? RecordNumber,
    bool Restricted,
    ProtectionOrderPartyRole? Role,
    string? TypeLabel,
    ProtectionOrderStatus? Status,
    bool ExpiringSoon,
    bool InForce,
    string StatusSentence,
    ProtectionOrderExpiryKind? ExpiryKind,
    DateOnly? ExpiresOn,
    TimeOnly? ExpiresAtTime,
    IReadOnlyList<ProtectionOrderNameSummaryDto> OtherParties,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<ProtectionOrderPlaceDto> Places,
    IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories,
    ProtectionOrderServiceState? ServiceState,
    // The latest custody notice still standing (D20): "recorded as confined since ...".
    ProtectionOrderCustodyNoticeDto? Custody) : IAuditSubject
{
    /// <summary>
    /// One of the orders a restricted item stands for, for the audit trail only: its id is never sent to the reader. The
    /// answer that holds the item (<see cref="ProtectionOrdersOnName"/>) names every one of them on the access row. Not
    /// public, so it is never serialized.
    /// </summary>
    internal Guid AuditOrderId { get; init; }

    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ProtectionOrder, Id ?? AuditOrderId);
}

/// <summary>
/// The name section's answer (roadmap 1.18): the orders on the person the reader may read, after at most one restricted item
/// (roadmap 1.3, decision 6c). Serialized as the list it is. The access row names every order the answer stands for, each
/// behind the restricted item by its id, which never reaches the reader.
/// </summary>
internal sealed class ProtectionOrdersOnName(IList<ProtectionOrderOnNameDto> items, IReadOnlyList<Guid> restrictedOrderIds)
    : System.Collections.ObjectModel.ReadOnlyCollection<ProtectionOrderOnNameDto>(items), IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        restrictedOrderIds.Select(id => AuditSubject.ById(AuditSubjects.ProtectionOrder, id))
            .Concat(this.Where(o => !o.Restricted).Select(o => o.GetAuditSubject()));
}

/// <summary>
/// The confidential details of an order (D11): each protected person's contact details and each place's
/// description, with the advisory when the restrained person's address is a protected person's.
/// </summary>
public sealed record ProtectionOrderConfidentialDetailsDto(
    Guid ProtectionOrderId,
    IReadOnlyList<ProtectedContactDto> Contacts,
    IReadOnlyList<ProtectedPlaceDescriptionDto> Places,
    IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories,
    // The restrained person's address as on the order, here too, since the order's own view withholds it when it is a
    // protected person's (RestrainedAddressWithheld).
    PostalAddress? RestrainedAddress,
    // The places of service the order's view withholds because they name a protected person's address (PR 3).
    IReadOnlyList<ProtectedServicePlaceDto> ServicePlaces);

/// <summary>A place of service withheld from the order's view (D11).</summary>
public sealed record ProtectedServicePlaceDto(Guid ServiceEntryId, string Place);

public sealed record ProtectedContactDto(
    Guid PartyId,
    PostalAddress? Address,
    string? Phone,
    string? WorkplaceName,
    PostalAddress? WorkplaceAddress,
    string? ChildCareOrSchool);

public sealed record ProtectedPlaceDescriptionDto(Guid PlaceId, string? Description);

/// <summary>The lists an order form offers the caller's agency, filtered by its state (D8), and the expiring-soon window.</summary>
public sealed record ProtectionOrderOptionsDto(
    IReadOnlyList<ProtectionOrderOptionDto> Types,
    IReadOnlyList<ProtectionOrderOptionDto> Conditions,
    IReadOnlyList<ProtectionOrderOptionDto> Relationships,
    IReadOnlyList<ProtectionOrderOptionDto> ServiceMethods,
    int ExpiringSoonDays);

/// <summary>An active picklist item an order may use. <see cref="NcicCode"/> is set for conditions only.</summary>
public sealed record ProtectionOrderOptionDto(Guid Id, string Value, string Label, string? NcicCode);

/// <summary>An order's history (roadmap 1.18, PR 3), withdrawn entries included and marked, oldest first.</summary>
public sealed record ProtectionOrderHistoryDto(
    IReadOnlyList<ProtectionOrderServiceEntryDto> Service,
    IReadOnlyList<ProtectionOrderModificationDto> Modifications,
    IReadOnlyList<ProtectionOrderExpiryChangeDto> ExpiryChanges,
    IReadOnlyList<ProtectionOrderCustodyNoticeDto> CustodyNotices,
    IReadOnlyList<ProtectionOrderTerminationDto> Terminations,
    IReadOnlyList<ProtectionOrderRelatedOrderDto> RelatedOrders);

/// <summary>Who withdrew an entry, when and why; null while it stands.</summary>
public sealed record ProtectionOrderWithdrawalDto(Guid ByUserId, DateTime AtUtc, string Reason);

public sealed record ProtectionOrderServiceEntryDto(
    Guid Id,
    Guid? ModificationId,
    ProtectionOrderServiceOutcome Outcome,
    DateOnly ServedOn,
    TimeOnly? ServedAtTime,
    Guid? MethodId,
    string? MethodLabel,
    Guid? ServedByUserId,
    string? ServedByText,
    // Null and PlaceWithheld when the place names a protected person's address (D11); read with the confidential details.
    string? Place,
    bool PlaceWithheld,
    string? Notes,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc,
    ProtectionOrderWithdrawalDto? Withdrawal);

public sealed record ProtectionOrderModificationDto(
    Guid Id,
    DateOnly ModifiedOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? CourtText,
    string? Summary,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc,
    ProtectionOrderWithdrawalDto? Withdrawal);

public sealed record ProtectionOrderExpiryChangeDto(
    Guid Id,
    ProtectionOrderExpiryKind PreviousKind,
    DateOnly? PreviousExpiresOn,
    TimeOnly? PreviousExpiresAtTime,
    ProtectionOrderExpiryKind NewKind,
    DateOnly? NewExpiresOn,
    TimeOnly? NewExpiresAtTime,
    ProtectionOrderExpiryChangeReason Reason,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? Note,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc);

public sealed record ProtectionOrderCustodyNoticeDto(
    Guid Id,
    ProtectionOrderCustodyKind Kind,
    DateOnly OccurredOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? Note,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc,
    ProtectionOrderWithdrawalDto? Withdrawal);

public sealed record ProtectionOrderTerminationDto(
    Guid Id,
    ProtectionOrderTerminationKind Kind,
    DateOnly EffectiveOn,
    DateOnly ReceivedOn,
    ProtectionOrderSource ReceivedFrom,
    string? CourtText,
    Guid? SupersedingOrderId,
    // Null when the superseding order is not one the caller can see.
    long? SupersedingOrderRecordNumber,
    string? Note,
    Guid RecordedByUserId,
    DateTime RecordedAtUtc,
    ProtectionOrderWithdrawalDto? Withdrawal);

/// <summary>
/// A link between this order and another of the agency (D18). <paramref name="Incoming"/>: recorded on the other order
/// (its kind reads from the other order's side). The other order's number is null when the caller cannot see it.
/// </summary>
public sealed record ProtectionOrderRelatedOrderDto(
    Guid LinkId,
    Guid OtherOrderId,
    long? OtherRecordNumber,
    ProtectionOrderRelationKind Kind,
    bool Incoming,
    string? Note);

/// <summary>A record of another type an order arose from, shown only to a caller who may read that type.</summary>
public sealed record ProtectionOrderLinkedRecordDto(Guid Id, long RecordNumber);
