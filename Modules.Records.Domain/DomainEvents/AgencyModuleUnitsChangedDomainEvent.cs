namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency limited a module to some of its units, or lifted the limit (roadmap 1.3). <see cref="UnitIds"/> is null
/// when the module is no longer limited, and empty when it is limited to nobody. <see cref="Confirmed"/> are the permissions
/// whose opening the request confirmed (roadmap 1.3R, R10); null when none needed it.
/// </summary>
public sealed record AgencyModuleUnitsChangedDomainEvent(
    Guid AgencyModuleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string ModuleKey,
    Guid[]? UnitIds,
    string[]? Confirmed = null)
    : DomainEvent;
