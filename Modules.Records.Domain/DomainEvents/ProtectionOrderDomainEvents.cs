namespace Modules.Records.Domain.DomainEvents;

// Protection order events (roadmap 1.18) carry ids, enum values and changed field names only. Names, addresses,
// phone numbers, conditions' details and notes can identify or locate a victim, so they stay in the order's tables
// and out of the outbox and audit payloads (D11).

/// <summary>An order was entered.</summary>
public sealed record ProtectionOrderCreatedDomainEvent(Guid ProtectionOrderId, Guid AgencyId, Guid ChangedByUserId) : DomainEvent;

/// <summary>The order's facts, parties, conditions or places changed; <see cref="ChangedFields"/> names which.</summary>
public sealed record ProtectionOrderDetailsUpdatedDomainEvent(
    Guid ProtectionOrderId,
    IReadOnlyList<string> ChangedFields,
    Guid ChangedByUserId) : DomainEvent;

/// <summary>The confidential details changed; <see cref="ChangedFields"/> names which, never their values.</summary>
public sealed record ProtectionOrderConfidentialDetailsUpdatedDomainEvent(
    Guid ProtectionOrderId,
    IReadOnlyList<string> ChangedFields,
    Guid ChangedByUserId) : DomainEvent;

/// <summary>
/// A name merge, unmerge or relink moved a party from one name to another. <see cref="CollapsedIntoPartyId"/> is the
/// party the moved one was merged into, when both names were protected on the order.
/// </summary>
public sealed record ProtectionOrderPartyNameMovedDomainEvent(
    Guid ProtectionOrderId,
    Guid PartyId,
    Guid FromNameId,
    Guid ToNameId,
    Guid? CollapsedIntoPartyId,
    Guid ChangedByUserId) : DomainEvent;

/// <summary>An order entered in error was deleted. The reason stays on the order.</summary>
public sealed record ProtectionOrderSoftDeletedDomainEvent(Guid ProtectionOrderId, Guid DeletedByUserId) : DomainEvent;

public sealed record ProtectionOrderRestoredDomainEvent(Guid ProtectionOrderId, Guid RestoredByUserId) : DomainEvent;
