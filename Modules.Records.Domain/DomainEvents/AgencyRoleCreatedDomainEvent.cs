namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency made a role of its own (roadmap 1.3R, R1 to R3): its key and name (typed text, scrubbed in the audit row), the default it is based on, the role it was
/// copied from (null when made empty or from grants given), the grants it holds as stored, and the restricted-access
/// permissions whose widening the request confirmed (R10), so the audit log alone shows what the role was given.
/// </summary>
public sealed record AgencyRoleCreatedDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string RoleDisplayName,
    string? BasedOn,
    string? CopiedFrom,
    string[] Grants,
    string[] Confirmed)
    : DomainEvent;
