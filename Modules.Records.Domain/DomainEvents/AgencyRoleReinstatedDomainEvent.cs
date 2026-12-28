namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency reinstated a retired role (roadmap 1.3R, R5): it grants again what it kept. Names the key and the name, and the
/// restricted-access permissions the request confirmed (R10), since reinstating a role someone holds is a grant to them.
/// <paramref name="ChangesEditorsOwnAccess"/> marks a role the editor holds (R24).
/// </summary>
public sealed record AgencyRoleReinstatedDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string? RoleDisplayName,
    string[] Confirmed,
    bool ChangesEditorsOwnAccess = false)
    : DomainEvent;
