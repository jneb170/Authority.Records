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
    Guid Version) : IAuditSubject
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
    IReadOnlyList<ProtectionOrderNameSummaryDto> ProtectedPersons) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ProtectionOrder, Id);
}

/// <summary>A party's name for a list. <see cref="DisplayName"/> is null (withheld) for a caller who cannot read names.</summary>
public sealed record ProtectionOrderNameSummaryDto(Guid NameId, long? NameRecordNumber, string? DisplayName);

/// <summary>
/// An order on a person's name record (roadmap 1.18, the name section): the person's side of it, its status and what
/// it forbids. Nothing confidential.
/// </summary>
public sealed record ProtectionOrderOnNameDto(
    Guid Id,
    long RecordNumber,
    ProtectionOrderPartyRole Role,
    string? TypeLabel,
    ProtectionOrderStatus Status,
    bool ExpiringSoon,
    bool InForce,
    string StatusSentence,
    ProtectionOrderExpiryKind ExpiryKind,
    DateOnly? ExpiresOn,
    TimeOnly? ExpiresAtTime,
    IReadOnlyList<ProtectionOrderNameSummaryDto> OtherParties,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<ProtectionOrderPlaceDto> Places,
    IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ProtectionOrder, Id);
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
    PostalAddress? RestrainedAddress);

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
