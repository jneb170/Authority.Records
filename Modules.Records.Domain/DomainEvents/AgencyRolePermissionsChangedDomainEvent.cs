namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency changed which permissions a role holds, or reset it to the default (roadmap 1.3). Names what was
/// added and removed, so the audit log alone shows who gave whom which powers. From 1.3R it also names the role's name
/// (null on a default role keeping the code's) and the restricted-access permissions whose widening the request confirmed
/// (R10, empty when none needed it). A reset of a custom role (R8), which never follows a default (R2), is marked by
/// <paramref name="Reset"/> with the default it was given, <paramref name="BasedOn"/> (null for a role made empty).
/// <paramref name="AcceptedFromDefault"/> marks permissions accepted from the role's default, which gained them since the role
/// was last saved (R9); <paramref name="AcceptedWithoutHolding"/> names those the editor accepted, as the code's grant, without
/// holding them at that scope. <paramref name="ChangesEditorsOwnAccess"/> marks a change to a role the editor holds (R24).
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
    string[]? Confirmed = null,
    bool Reset = false,
    string? BasedOn = null,
    bool AcceptedFromDefault = false,
    string[]? AcceptedWithoutHolding = null,
    bool ChangesEditorsOwnAccess = false)
    : DomainEvent;
