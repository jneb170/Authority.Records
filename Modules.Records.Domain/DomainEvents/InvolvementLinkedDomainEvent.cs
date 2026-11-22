namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An index entry was linked to a report. Carries ids, the role and dates only: never the
/// entry's personal data, which stays on the index entry.
/// </summary>
public sealed record InvolvementLinkedDomainEvent(
    Guid InvolvementId,
    string IndexType,
    Guid IndexEntryId,
    Guid JurisdictionId,
    Guid AgencyId,
    string OwnerType,
    Guid OwnerId,
    Guid RoleId,
    DateTime? InvolvedOn,
    int SequenceNumber,
    DateTime LinkedAtUtc,
    Guid LinkedByUserId) : DomainEvent;
