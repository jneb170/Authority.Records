namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// The officers of record of an incident changed (post-MVP item 1): <see cref="Description"/> says who was named and who
/// was taken off, by name and part, for the audit trail.
/// </summary>
public sealed record OfficersOfRecordChangedDomainEvent(
    string RecordType,
    Guid RecordId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Description)
    : DomainEvent;
