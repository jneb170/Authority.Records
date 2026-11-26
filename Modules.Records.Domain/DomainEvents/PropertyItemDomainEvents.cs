namespace Modules.Records.Domain.DomainEvents;

// Property item events carry ids and field names only: never a serial number, an owner-applied
// number (often a driver licence number) or free text (master indices specification, rule 12).

// No agency: a shared item's history is the jurisdiction's, and which agency entered it is not
// something the other agencies are told (roadmap 1.10, D16).
public sealed record PropertyItemCreatedDomainEvent(
    Guid PropertyItemId,
    Guid JurisdictionId) : DomainEvent;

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

/// <summary>What a report says about a property item changed. Field names only, never values or remarks.</summary>
public sealed record PropertyInvolvementDetailsUpdatedDomainEvent(
    Guid InvolvementId,
    Guid PropertyItemId,
    string OwnerType,
    Guid OwnerId,
    IReadOnlyList<string> ChangedFields,
    Guid UserId) : DomainEvent;

/// <summary>The report's copy of a property item was replaced with the item as it is now.</summary>
public sealed record ReportPropertySnapshotRefreshedDomainEvent(
    Guid InvolvementId,
    Guid PropertyItemId,
    string OwnerType,
    Guid OwnerId,
    Guid UserId) : DomainEvent;
