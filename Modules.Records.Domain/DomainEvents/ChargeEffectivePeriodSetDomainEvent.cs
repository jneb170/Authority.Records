namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency-defined or seed row's effective period changed: the offense dates it applies to, as the
/// statute that created or repealed the offense sets them (roadmap 1.2, section 2A). Null means open.
/// </summary>
public sealed record ChargeEffectivePeriodSetDomainEvent(
    Guid ChargeId,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo) : DomainEvent;
