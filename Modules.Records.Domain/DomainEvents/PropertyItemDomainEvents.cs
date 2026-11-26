namespace Modules.Records.Domain.DomainEvents;

// Property item events carry ids and field names only: never a serial number, an owner-applied
// number (often a driver licence number) or free text (master indices specification, rule 12).

public sealed record PropertyItemCreatedDomainEvent(
    Guid PropertyItemId,
    Guid JurisdictionId,
    Guid AgencyId) : DomainEvent;

public sealed record PropertyItemDetailsUpdatedDomainEvent(
    Guid PropertyItemId,
    IReadOnlyList<string> ChangedFields,
    Guid UserId) : DomainEvent;

public sealed record PropertyItemSoftDeletedDomainEvent(
    Guid PropertyItemId,
    Guid UserId) : DomainEvent;

public sealed record PropertyItemRestoredDomainEvent(
    Guid PropertyItemId,
    Guid UserId) : DomainEvent;
