namespace Modules.Records.Domain.DomainEvents;

/// <summary>An agency switched a module on or off (roadmap 1.3). The audit log names the module and its new state.</summary>
public sealed record AgencyModuleChangedDomainEvent(
    Guid AgencyModuleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string ModuleKey,
    bool IsEnabled)
    : DomainEvent;
