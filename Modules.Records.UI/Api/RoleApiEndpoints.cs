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

        roles.MapGet("/", async (ISender sender, CancellationToken ct) =>
                new AgencyRolesResponse(await sender.Send(new GetAgencyRolesQuery(), ct), ScopeChoices()))
            .WithSummary("The agency's roles, each with its grants and their scopes")
            .WithDescription("grants is each permission the role holds with its scope (own, assigned, unit, division or agency); "
                + "defaultPermissions are the default role's, some at a narrower scope (the default role set, roadmap 1.3 PR 6); "
                + "displayName is what people read for the role, and basis is Legacy for a role an agency with data before the "
                + "default role set keeps on what it held then together with its default (shown as changed until reset). "
                + "scopes lists, for every permission, the scopes a role may hold "
                + "it at now: agency alone for most. Unit and division reach agency-wide until the agency sets OrganizationScope to Units. "
                + "Send version back as expectedVersion when you change a role.");

        roles.MapPut("/{role}/grants", async (string role, SetAgencyRoleGrantsRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new SetAgencyRoleGrantsCommand(
                    role, (request.Grants ?? []).Select(g => new RoleGrantInput(g?.Permission ?? "", g?.Scope ?? "")).ToList(),
                    request.ExpectedVersion), ct)))
            .WithSummary("Give a role exactly these grants")
            .WithDescription("Each grant is a permission and a scope. You may give a role only permissions you hold, at a scope no "
                + "wider than you hold them (403, forbidden, naming them); removing a permission or narrowing its scope is always allowed. "
                + "A scope a permission does not take is refused (400). Grants equal to the default reset the role. Answers the role's new "
                + "version; a change based on an old version is refused (422, refused): reload and try again.");

        roles.MapPost("/{role}/reset", async (string role, ResetAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new ResetAgencyRoleCommand(role, request.ExpectedVersion), ct)))
            .WithSummary("Put a role back to its recommended default")
            .WithDescription("The role then follows the default, scopes included, and gets permissions later added to it. A reset "
                + "grants whatever it adds or widens, so you must hold that yourself (403, forbidden). Answers the role's new version.");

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

/// <summary>Body of <c>PUT /api/v1/roles/{role}/grants</c>: every grant the role is to hold, and the version the list returned.</summary>
public sealed record SetAgencyRoleGrantsRequest(IReadOnlyList<RoleGrantRequest>? Grants, long ExpectedVersion);

/// <summary>One grant: a permission and its scope (<c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>).</summary>
public sealed record RoleGrantRequest(string? Permission, string? Scope);

/// <summary>Body of <c>POST /api/v1/roles/{role}/reset</c>: the version the list returned.</summary>
public sealed record ResetAgencyRoleRequest(long ExpectedVersion);

/// <summary>The role's version after the change, for the next change.</summary>
public sealed record AgencyRoleVersionResponse(string Role, long Version);
