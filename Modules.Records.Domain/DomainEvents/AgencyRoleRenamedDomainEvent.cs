namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency renamed or described one of its roles (roadmap 1.3R, R4): the key, which never changes, and the name and
/// description before and after, typed text the audit row scrubs. A null name on a default role is the code's name.
/// </summary>
public sealed record AgencyRoleRenamedDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string? PreviousRoleDisplayName,
    string? RoleDisplayName,
    string? PreviousRoleDescription,
    string? RoleDescription)
    : DomainEvent;
