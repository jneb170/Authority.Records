namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency retired one of its roles (roadmap 1.3R, R5): it grants nothing and is offered nowhere until reinstated, and
/// keeps its grants and history. Names the key and the name (null on a default role keeping the code's name).
/// </summary>
public sealed record AgencyRoleRetiredDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string? RoleDisplayName)
    : DomainEvent;
