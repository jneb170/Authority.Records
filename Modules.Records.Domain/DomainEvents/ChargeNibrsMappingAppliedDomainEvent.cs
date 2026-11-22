namespace Modules.Records.Domain.DomainEvents;

/// <summary>The Texas UCR Offense Code Table's NIBRS mapping was applied to a DPS offense code row.</summary>
public sealed record ChargeNibrsMappingAppliedDomainEvent(
    Guid ChargeId,
    string DpsOffenseCode,
    string NibrsMappingKind,
    string? NibrsCandidateCodes,
    string UcrCode) : DomainEvent;
