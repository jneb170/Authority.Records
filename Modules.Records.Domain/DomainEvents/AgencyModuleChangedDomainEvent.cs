namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency switched a module on or off (roadmap 1.3). The audit log names the module and its new state, and
/// <see cref="Confirmed"/>, the permissions whose opening the request confirmed (roadmap 1.3R, R10; null when none needed it).
/// </summary>
public sealed record AgencyModuleChangedDomainEvent(
    Guid AgencyModuleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string ModuleKey,
    bool IsEnabled,
    string[]? Confirmed = null)
    : DomainEvent;
