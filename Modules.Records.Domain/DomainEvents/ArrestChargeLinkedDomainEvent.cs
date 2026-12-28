namespace Modules.Records.Domain.DomainEvents;

/// <param name="Counts">Null on an event from before charges had counts.</param>
public sealed record ArrestChargeLinkedDomainEvent(
    Guid LinkId,
    Guid ArrestId,
    Guid ChargeId,
    Guid JurisdictionId,
    Guid LinkedByUserId,
    int? Counts = null,
    DateOnly? OffenseDate = null,
    bool? FamilyViolence = null) : DomainEvent;

/// <summary>What the arrest says of one of its charges changed: its counts, its offense date or its family violence answer.</summary>
public sealed record ArrestChargeChangedDomainEvent(
    Guid LinkId,
    Guid ArrestId,
    Guid ChargeId,
    Guid JurisdictionId,
    int Counts,
    DateOnly? OffenseDate,
    bool? FamilyViolence,
    Guid UserId) : DomainEvent;
