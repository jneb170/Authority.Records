namespace Modules.Records.Domain.DomainEvents;

/// <summary>A DPS offense code row was closed because a newer DPS list changed or dropped the code.</summary>
public sealed record ChargeEffectivePeriodEndedDomainEvent(
    Guid ChargeId,
    string DpsOffenseCode,
    DateOnly EffectiveTo) : DomainEvent;
