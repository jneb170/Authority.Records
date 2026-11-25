namespace Modules.Records.Domain.DomainEvents;

public sealed record ChargeCreatedDomainEvent(
    Guid ChargeId,
    Guid JurisdictionId,
    Guid AgencyId,
    string OffenseName,
    string UcrCode,
    string ChargeLevel,
    bool IsCitationEligible,
    string? OffenseLevel = null,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null,
    DateOnly? EffectiveFrom = null,
    int? DpsListVersion = null,
    string? State = null) : DomainEvent;
