namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency changed which permissions a role holds, or reset it to the default (roadmap 1.3). Names what was
/// added and removed, so the audit log alone shows who gave whom which powers.
/// </summary>
public sealed record AgencyRolePermissionsChangedDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string[] Added,
    string[] Removed,
    bool FollowsDefault)
    : DomainEvent;
