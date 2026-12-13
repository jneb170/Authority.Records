namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency changed which permissions a role holds, or reset it to the default (roadmap 1.3). Names what was
/// added and removed, so the audit log alone shows who gave whom which powers. From 1.3R it also names the role's name
/// (null on a default role keeping the code's) and the restricted-access permissions whose widening the request confirmed
/// (R10, empty when none needed it).
/// </summary>
public sealed record AgencyRolePermissionsChangedDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string[] Added,
    string[] Removed,
    bool FollowsDefault,
    string? RoleDisplayName = null,
    string[]? Confirmed = null)
    : DomainEvent;
