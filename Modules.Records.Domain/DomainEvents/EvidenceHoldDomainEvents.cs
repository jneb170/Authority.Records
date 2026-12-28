namespace Modules.Records.Domain.DomainEvents;

// Hold events carry ids, the tag and the reason's code only (roadmap 1.11, "What rows hold"): never the court, an order's or cause
// number, the date a prosecution ended, or the words typed. One on a report names it, so its row is withheld with the report.

/// <summary>A hold was placed (D11) on an item, by its tag, or on a report, which covers every item of the agency on it.</summary>
/// <param name="ReasonCode">An <c>EvidenceHoldReason</c>, a code: a name ending in "Reason" is masked as typed text.</param>
public sealed record EvidenceHoldPlacedDomainEvent(
    Guid EvidenceHoldId,
    Guid JurisdictionId,
    Guid AgencyId,
    string ReasonCode,
    Guid? EvidenceItemId,
    string? TagNumber,
    string? OwnerType,
    Guid? OwnerId) : DomainEvent;

/// <summary>A hold someone placed was lifted (D11).</summary>
/// <param name="ReasonCode">The lifted hold's code, never why it was lifted.</param>
public sealed record EvidenceHoldLiftedDomainEvent(
    Guid EvidenceHoldId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid ReleaseId,
    string ReasonCode,
    Guid? EvidenceItemId,
    string? TagNumber,
    string? OwnerType,
    Guid? OwnerId) : DomainEvent;

/// <summary>
/// A person released a hold the records gave (D11): the evidence of a voided report, of a prosecution that concluded, or that a link
/// between two reports held. It names the report whose hold it was and no item: a reader of the row may see one and not the other.
/// </summary>
/// <param name="Release">What was released: an <c>EvidenceHoldReleaseKind</c>.</param>
public sealed record EvidenceDerivedHoldReleasedDomainEvent(
    Guid ReleaseId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Release,
    string OwnerType,
    Guid OwnerId) : DomainEvent;
