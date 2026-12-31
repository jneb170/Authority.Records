using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetAgencyRoles;

/// <summary>
/// The active agency's roles, each with what it holds now and by default (roadmap 1.3), and from PR 5 the scope of each
/// grant: <c>GET /api/v1/roles</c>, which the roles screens read. From 1.3R PR 3a the default roles in <see cref="RoleNames.Agency"/>
/// order, then the agency's custom roles by name; a retired role only with <paramref name="IncludeRetired"/>.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencyRolesQuery(bool IncludeRetired = false) : IRequest<IReadOnlyList<AgencyRoleDto>>;

/// <summary>
/// One of the agency's roles. <see cref="Name"/> is its key, which never changes (roadmap 1.3R, R1): a default role's code
/// name, or a custom role's <c>custom-</c> key. <see cref="Version"/> is what every change of the role
/// (<c>SetAgencyRoleGrantsCommand</c>, <c>ResetAgencyRoleCommand</c> and the rest) expects back, so a save does not overwrite a change
/// someone else made in the meantime; 0 for a role never changed. <see cref="Grants"/> is <see cref="Permissions"/> with the
/// scope each is held at (roadmap 1.3, PR 5); the default role set holds some narrower than agency (PR 6).
/// <see cref="DisplayName"/> and <see cref="Description"/> are what people read for the role: the agency's own where it gave
/// them, else the code's (PR 6; 1.3R, R4). A role kept on its legacy basis (<see cref="Basis"/> <c>Legacy</c>, D26) holds
/// more than its default, so it shows as changed (<see cref="IsCustomized"/>), and a reset puts it on the default.
/// <see cref="Kind"/> is <c>Default</c> or <c>Custom</c> (1.3R, R2); a custom role's <see cref="DefaultPermissions"/> are those
/// of the default it is <see cref="BasedOn"/> (none when made empty), which it never follows, and it is always shown as
/// changed. A retired role (<see cref="IsRetired"/>, R5) keeps its grants and grants none of them.
/// <see cref="DefaultGrants"/> is <see cref="DefaultPermissions"/> with the scope of each (1.3R, R8): what the role is compared
/// with and a reset gives it. <see cref="Pending"/> is what that default gained since the role was last saved (R9), and what
/// the caller may do with each; empty for a role that follows its default, was made empty or is retired. <see cref="Notice"/> is
/// what an administrator should know about who holds the role: on the custodian of records, what stops while nobody does and the
/// agency holds a sealed record, or that an order one person prepared waits while only that person does (3.3, B1 and B2); null otherwise.
/// <see cref="HeldForGood"/> is whether the caller holds the role today and on every later day (<c>ICurrentUserContext.HoldsRoleForGood</c>):
/// what they hold through one given until a date they can't put into a role (1.3R, R13).
/// </summary>
public sealed record AgencyRoleDto(
    string Name,
    string Description,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> DefaultPermissions,
    IReadOnlyList<string> LockedPermissions,
    bool IsCustomized,
    long Version,
    IReadOnlyList<RoleGrantDto> Grants,
    string DisplayName,
    string? Basis,
    string Kind,
    string? BasedOn,
    bool IsRetired,
    IReadOnlyList<RoleGrantDto> DefaultGrants,
    IReadOnlyList<PendingDefaultDto> Pending,
    string? Notice,
    bool HeldForGood);

/// <summary>
/// A permission a role's default gained since the role was last saved (roadmap 1.3R, R9), which
/// <c>AcceptDefaultPermissionsCommand</c> gives the role at <see cref="Scope"/>. <see cref="Needs"/> names what it requires that
/// the role does not hold, to be accepted with it. <see cref="CanAccept"/> is whether the caller may accept it, and
/// <see cref="Refusal"/> why not; <see cref="WithoutHolding"/> that they may though they don't hold it at that scope (the owner's
/// exception to D37), which the change's audit row then says.
/// </summary>
public sealed record PendingDefaultDto(
    string Permission,
    string Scope,
    IReadOnlyList<string> Needs,
    bool CanAccept,
    bool WithoutHolding,
    string? Refusal);

/// <summary>A permission a role holds and the scope it holds it at: <c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>.</summary>
public sealed record RoleGrantDto(string Permission, string Scope);
