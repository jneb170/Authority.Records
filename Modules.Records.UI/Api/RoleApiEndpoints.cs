using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.ResetAgencyRoleAsSuper;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's roles with the scope of each grant (roadmap 1.3, PR 5), for the roles screens of 1.3R. Every route needs
/// <c>admin.roles</c>, which belongs to a core module that cannot be switched off, but Super's reset of an agency's role
/// (<c>/agencies/{agencyId}/roles/{role}/reset</c>, roadmap 1.3 PR 7b), which needs <c>super.jurisdictions</c>. A change gives a role only what the editor
/// holds, at a scope no wider than theirs (D37), and a scope narrower than agency only where it is enforced; the requests
/// decide all of it, and these routes add no rule of their own.
/// </summary>
public static class RoleApiEndpoints
{
    public static RouteGroupBuilder MapRoleApi(this RouteGroupBuilder api)
    {
        var roles = api.MapGroup("/roles").WithTags("Roles");

        roles.MapGet("/", async (bool? includeRetired, ISender sender, CancellationToken ct) =>
                new AgencyRolesResponse(await sender.Send(new GetAgencyRolesQuery(includeRetired == true), ct), ScopeChoices()))
            .WithSummary("The agency's roles, each with its grants and their scopes")
            .WithDescription("grants is each permission the role holds with its scope (own, assigned, unit, division or agency); "
                + "defaultPermissions are the default role's, some at a narrower scope (the default role set, roadmap 1.3 PR 6); "
                + "displayName is what people read for the role, and basis is Legacy for a role an agency with data before the "
                + "default role set keeps on what it held then together with its default (shown as changed until reset). "
                + "name is the role's key, which never changes: a default role's code name, or custom- and twelve letters and digits "
                + "for a role the agency made (kind Custom, with the default it is basedOn, whose grants are its defaultPermissions; "
                + "it never follows them). displayName and description are the agency's where it gave them. The default roles come "
                + "first, then the custom roles by name; a retired role (isRetired: it grants nothing) only with includeRetired=true. "
                + "scopes lists, for every permission, the scopes a role may hold "
                + "it at now: agency alone for most. Unit and division reach agency-wide until the agency sets OrganizationScope to Units. "
                + "Send version back as expectedVersion when you change a role.");

        roles.MapPut("/{role}/grants", async (string role, SetAgencyRoleGrantsRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new SetAgencyRoleGrantsCommand(
                    role, (request.Grants ?? []).Select(g => new RoleGrantInput(g?.Permission ?? "", g?.Scope ?? "")).ToList(),
                    request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Give a role exactly these grants")
            .WithDescription("Each grant is a permission and a scope. You may give a role only permissions you hold, at a scope no "
                + "wider than you hold them (403, forbidden, naming them); removing a permission or narrowing its scope is always allowed. "
                + "A scope a permission does not take is refused (400). On a default role, grants equal to the default reset it (a custom "
                + "role always keeps its own list). Answers the role's new "
                + "version; a change based on an old version is refused (422, refused): reload and try again. Giving or widening a "
                + "restricted-access permission, or one of a module limited to units, needs confirmRestrictedAccess: true (otherwise "
                + "422, confirmation-required, naming them in permissions). 404 for a key the agency does not have; 422, role-retired, "
                + "for a retired role.");

        roles.MapPost("/{role}/reset", async (string role, ResetAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(
                    new ResetAgencyRoleCommand(role, request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Put a role back to its recommended default")
            .WithDescription("A default role then follows the default, scopes included, and gets permissions later added to it; a "
                + "custom role is given its basedOn default's grants as they are now, and still does not follow it. A reset "
                + "grants whatever it adds or widens, so you must hold that yourself (403, forbidden), and restricted access it "
                + "gives needs confirmRestrictedAccess: true (422, confirmation-required). 404 for a key the agency does not "
                + "have; 422, role-retired, for a retired role. Answers the role's new version.");

        // Super's reset of any agency's role (roadmap 1.3 PR 7b): outside every agency, so the agency is the route's.
        api.MapPost("/agencies/{agencyId:guid}/roles/{role}/reset", async (Guid agencyId, string role, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new ResetAgencyRoleAsSuperCommand(agencyId, role), ct)))
            .WithTags("Roles")
            .WithSummary("Super: put one of an agency's roles back to its recommended default")
            .WithDescription("For a permission no role of the agency still holds, which nobody in the agency can give back (D37). "
                + "The role then follows the default, scopes included, and gets permissions later added to it. No body: whatever "
                + "the role holds now is replaced. Needs super.jurisdictions (the Super role), which no agency role holds. 404 for an "
                + "agency that is not there; 400 for a role that is not one of the agency roles. Answers the role's new version.");

        return roles;
    }

    private static IReadOnlyList<PermissionScopeChoices> ScopeChoices()
        => Permissions.Agency
            .Select(p => new PermissionScopeChoices(p, PermissionScopes.AllowedFor(p).Select(PermissionScopes.NameOf).ToList()))
            .ToList();
}

/// <summary>Answer of <c>GET /api/v1/roles</c>: the roles, and the scopes each permission may be held at.</summary>
public sealed record AgencyRolesResponse(IReadOnlyList<AgencyRoleDto> Roles, IReadOnlyList<PermissionScopeChoices> Scopes);

/// <summary>The scopes a role may hold <paramref name="Permission"/> at now, narrowest first.</summary>
public sealed record PermissionScopeChoices(string Permission, IReadOnlyList<string> Scopes);

/// <summary>
/// Body of <c>PUT /api/v1/roles/{role}/grants</c>: every grant the role is to hold, the version the list returned, and the
/// confirmation that restricted access it gives was meant (roadmap 1.3R, R10).
/// </summary>
public sealed record SetAgencyRoleGrantsRequest(IReadOnlyList<RoleGrantRequest>? Grants, long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>One grant: a permission and its scope (<c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>).</summary>
public sealed record RoleGrantRequest(string? Permission, string? Scope);

/// <summary>
/// Body of <c>POST /api/v1/roles/{role}/reset</c>: the version the list returned, and the confirmation that restricted access
/// the reset gives was meant (roadmap 1.3R, R10).
/// </summary>
public sealed record ResetAgencyRoleRequest(long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>The role's version after the change, for the next change.</summary>
public sealed record AgencyRoleVersionResponse(string Role, long Version);
