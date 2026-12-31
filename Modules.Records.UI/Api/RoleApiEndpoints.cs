using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.ByRole;
using Modules.Records.Application.Roles.Commands.AcceptDefaultPermissions;
using Modules.Records.Application.Roles.Commands.CreateAgencyRole;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.ResetAgencyRoleAsSuper;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Commands.UpdateAgencyRole;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Application.Roles.Queries.GetRoleHolders;
using Modules.Records.Application.Roles.Queries.PreviewRoleGrants;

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
    /// <summary>How a route refuses a change that takes an agency's last administrator on a day (1.3R, R14).</summary>
    private const string LastAdministrator = "409, last-administrator, with date, the first such day";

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
                + "heldForGood is whether you hold the role today and on every later day: what you hold only until a date you can't put into a role. "
                + "Send version back as expectedVersion when you change a role. defaultGrants is what a reset would give the role, with "
                + "scopes, to compare it with. pending is what that default gained since the role was last saved: each with the scope it "
                + "comes at, what it needs that the role does not hold, whether you may accept it (canAccept, and refusal in words when "
                + "not) and whether that is without holding it yourself (withoutHolding). POST /roles/{role}/accept-defaults accepts them; "
                + "a save that changes the role's grants, or a reset, leaves nothing pending. notice, on the custodian of records, says what stops "
                + "while nobody holds the role, or that an order one person prepared waits while only that person does; null otherwise.");

        roles.MapPost("/preview", (PreviewRoleGrantsRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new PreviewRoleGrantsQuery(
                    request.Role, request.Grants?.Select(g => new RoleGrantInput(g?.Permission ?? "", g?.Scope ?? "")).ToList()), ct))
            .WithSummary("What somebody with a role can see and do, in plain words")
            .WithDescription("Changes nothing. role alone previews the role as it is saved; grants alone a set that belongs to no role yet; "
                + "both, a set not yet saved for that role. Each line is a permission in words with how far it reaches (scopeText), "
                + "under its module: state is on, off or limited (to the units limits names), with note saying why. notHeldBecause is why "
                + "nobody holds the permission through this role in this agency; null when somebody with the role does (in a limited module, "
                + "somebody in its units); a line's note, what stops it short of its scope. restricted is the restricted access among the "
                + "grants and why it is kept apart; requirementsMissing what a save would refuse until it is added; separation the "
                + "agency's separation rules the grants conflict with (mode Warn or Enforce); cannotGrant what you could not save, "
                + "with the narrower scope you hold it at (youHold): of a set for a role, only what it widens. organizationScope is "
                + "AgencyWide or Units: until Units, unit and division scope reach the whole agency. 404 for a key the "
                + "agency does not have; 400 for a permission, or a scope it does not take, that is not one.");

        roles.MapPost("/", async (CreateAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                {
                    var created = await sender.Send(new CreateAgencyRoleCommand(
                        request.Name ?? "", request.Description, request.CopyFrom,
                        request.Grants?.Select(g => new RoleGrantInput(g?.Permission ?? "", g?.Scope ?? "")).ToList(),
                        request.ConfirmRestrictedAccess), ct);
                    return TypedResults.Created((string?)null, new AgencyRoleVersionResponse(created.Role, created.Version));
                })
            .Produces<AgencyRoleVersionResponse>(StatusCodes.Status201Created)
            .WithSummary("Make one of the agency's own roles, empty or as a copy of another")
            .WithDescription("Answers 201 with the new role's key (custom- and twelve letters and digits, made by the server and never "
                + "reused) and its version. With copyFrom (a role's key, not retired) the role copies that role's grants and scopes as "
                + "held now, unless grants is given, and is basedOn the default the source is or is based on; without it the role "
                + "holds grants, or nothing. A copy is a grant: you may give only permissions you hold, at a scope no wider than yours "
                + "(403, forbidden, naming them), and restricted access, or a permission of a module limited to units, needs "
                + "confirmRestrictedAccess: true (422, confirmation-required). name is 2 to 60 characters, unique among the agency's "
                + "roles (retired ones included, case ignored), never a default role's key or name nor Super, and holds no double "
                + "quote nor control character (400 for its form, 422 for another role's name); description is up to 400 characters. "
                + "At most 50 roles of the agency's own, retired ones included (422). Nobody holds the new role yet.");

        roles.MapPut("/{role}", async (string role, UpdateAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(
                    new UpdateAgencyRoleCommand(role, request.Name, request.Description, request.ExpectedVersion), ct)))
            .WithSummary("Name and describe a role")
            .WithDescription("The key and the grants never change, and a retired role may be renamed. On a default role a null or "
                + "empty name or description puts back the code's; a role of the agency's own always has a name. The name follows "
                + "the create's rules (another role's name: 422). Answers the role's new version; a change based on an old version is "
                + "refused (422, refused). 404 for a key the agency does not have.");

        roles.MapGet("/{role}/holders", (string role, DateOnly? on, ISender sender, CancellationToken ct) =>
                sender.Send(new GetRoleHoldersQuery(role, on), ct))
            .WithSummary("Who holds a role in the agency on a day")
            .WithDescription("on is today in the agency when left out, and never an earlier day (400): the roles people hold for good keep no "
                + "history. Each entry is one way somebody holds the role: for good (assignmentId null), or by a role given for dates, "
                + "with its days (endsOn null for good); somebody with both is there twice. isActive false is a deactivated account, which "
                + "signs in to nothing. A retired role lists who would hold it again once reinstated. By name; no email. 404 for a key the "
                + "agency does not have.");

        roles.MapPost("/{role}/retire", async (string role, RetireAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new RetireAgencyRoleCommand(role, request.ExpectedVersion), ct)))
            .WithSummary("Retire a role")
            .WithDescription("A retired role grants nothing, is offered nowhere, and keeps its grants and history until reinstated. "
                + "Refused for Admin (422, refused), for a role already retired (422, role-retired), and while anyone holds it, from a later day too, or a "
                + "setting names it, the setting's default included (422, role-in-use, with holders and holderCount, or settings). "
                + "Answers the role's new version. 404 for a key the agency does not have.");

        roles.MapPost("/{role}/reinstate", async (string role, ReinstateAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(
                    new ReinstateAgencyRoleCommand(role, request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Reinstate a retired role")
            .WithDescription("The role grants again what it kept. When anyone holds it, that is a grant to them: you must hold "
                + "everything it grants, at a scope at least as wide (403, forbidden), and restricted access, or a permission of a "
                + "module limited to units, needs confirmRestrictedAccess: true (422, confirmation-required). Refused when it would add "
                + "to a conflict the agency enforces (403, separation-of-duties, naming the rule), and for a role that is not retired (422, refused). Answers the role's new "
                + "version. 404 for a key the agency does not have.");

        roles.MapPut("/{role}/grants", async (string role, SetAgencyRoleGrantsRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new SetAgencyRoleGrantsCommand(
                    role, (request.Grants ?? []).Select(g => new RoleGrantInput(g?.Permission ?? "", g?.Scope ?? "")).ToList(),
                    request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Give a role exactly these grants")
            .WithDescription("Each grant is a permission and a scope. You may give a role only permissions you hold, at a scope no "
                + "wider than you hold them (403, forbidden, naming them); removing a permission or narrowing its scope is always allowed, "
                + "except when it would leave the agency with no administrator on a day (" + LastAdministrator + "). "
                + "A scope a permission does not take is refused (400). On a default role, grants equal to the default reset it (a custom "
                + "role always keeps its own list). Answers the role's new "
                + "version; a change based on an old version is refused (422, refused): reload and try again. Giving or widening a "
                + "restricted-access permission, or one of a module limited to units, needs confirmRestrictedAccess: true (otherwise "
                + "422, confirmation-required, naming them in permissions). 404 for a key the agency does not have; 422, role-retired, "
                + "for a retired role.");

        roles.MapPost("/{role}/accept-defaults", async (string role, AcceptDefaultPermissionsRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new AcceptDefaultPermissionsCommand(
                    role, request.Permissions ?? [], request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Give a role permissions its default gained since the role was last saved")
            .WithDescription("permissions names some of the role's pending (GET /roles); each is given at the default's scope, beside what the "
                + "role holds, and the others stay pending. You may accept one you hold at least at that scope. One you don't hold you may accept "
                + "too, as the recommended default's own grant, which the change's audit row then says, unless it is restricted access, of the "
                + "Administration or Audit module, or for a role you hold. In no case may it switch on a permission that the "
                + "role keeps without what it needs and you don't hold (403, forbidden, naming each and why). One that is not pending, or "
                + "that needs a permission the role neither holds nor accepts with it, is refused (422, refused). One that adds to a "
                + "conflict the agency enforces, which canAccept does not look at, is refused too (403, separation-of-duties, naming the rule). Restricted access, or a permission of a "
                + "module limited to units, needs confirmRestrictedAccess: true (422, confirmation-required). 404 for a key the agency "
                + "does not have; 422, role-retired, for a retired role. Answers the role's new version.");

        roles.MapPost("/{role}/reset", async (string role, ResetAgencyRoleRequest request, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(
                    new ResetAgencyRoleCommand(role, request.ExpectedVersion, request.ConfirmRestrictedAccess), ct)))
            .WithSummary("Put a role back to its recommended default")
            .WithDescription("A default role then follows the default, scopes included, and gets permissions later added to it; a "
                + "custom role is given its basedOn default's grants as they are now, and still does not follow it. A reset "
                + "grants whatever it adds or widens, so you must hold that yourself (403, forbidden), and restricted access it "
                + "gives needs confirmRestrictedAccess: true (422, confirmation-required). Refused when it would leave the agency "
                + "with no administrator on a day (" + LastAdministrator + "). 404 for a key the agency does not "
                + "have; 422, role-retired, for a retired role. Answers the role's new version.");

        roles.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetRoleSettingsQuery(), ct))
            .WithSummary("The role order, and the settings the agency gave each role")
            .WithDescription("Settings that say how the product starts for the people of a role (the starting screen), never what they may "
                + "do. order is every role from the highest-ranked down, a retired one marked and keeping its place: somebody who holds "
                + "several active roles gets the settings of the first alone, and where it has none the agency's. For each role, ownValue "
                + "is what the agency gave it, locked says people can't choose their own over it, and value with source is what somebody "
                + "has who holds this role and no other, with nothing of their own. canOpen is false where ownValue names a screen the role "
                + "alone does not open: it is passed over for anyone whose other roles do not open it. lockedAbove (Agency or Region) stops "
                + "a value of the role's own. agencyValue is what the agency's people have where their role has none, and agencyOwnValue and "
                + "agencyLocked what the agency itself set for everyone, which PUT and DELETE /configuration/settings/{key} change (admin.config).");

        roles.MapPut("/order", async (SetRoleOrderRequest request, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new SetRoleOrderCommand(request.Roles!), ct);
                    return Results.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Rank the agency's roles")
            .WithDescription("roles lists role keys from the highest-ranked down; roles left out rank after them, and so are those at the end of a list too long to keep whole. It decides whose settings "
                + "somebody with several roles gets and changes nobody's access. A key that is not a role of the agency's, or one named "
                + "twice, is a 400 under errors.Roles. Audited in the agency's trail.");

        roles.MapDelete("/order", async (ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new ResetRoleOrderCommand(), ct);
                    return Results.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Go back to the standard order of the roles")
            .WithDescription("The default roles in the order the list gives them, then the agency's own as they were made.");

        roles.MapPut("/{role}/settings/{key}", async (string role, string key, SetRoleSettingRequest request, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new SetRoleSettingCommand(role, key, request.Value!, request.Locked), ct);
                    return Results.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Give the people of a role a value of a setting")
            .WithDescription("Only a setting GET /roles/settings lists. locked is asked for each time: true stops the own value of a person "
                + "whose highest-ranked role this is. A value the agency's or the region's lock would keep out of use is a 400 under "
                + "errors.Value. 404 for a key the agency does not have; 422, role-retired, for a retired role. Audited in the agency's trail.");

        roles.MapDelete("/{role}/settings/{key}", async (string role, string key, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new ResetRoleSettingCommand(role, key), ct);
                    return Results.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a role's value of a setting away")
            .WithDescription("Its people have the agency's again, and the lock goes with the value. 404 for a key the agency does not have; "
                + "422, role-retired, for a retired role.");

        // Super's reset of any agency's role (roadmap 1.3 PR 7b): outside every agency, so the agency is the route's.
        api.MapPost("/agencies/{agencyId:guid}/roles/{role}/reset", async (Guid agencyId, string role, ISender sender, CancellationToken ct) =>
                new AgencyRoleVersionResponse(role, await sender.Send(new ResetAgencyRoleAsSuperCommand(agencyId, role), ct)))
            .WithTags("Roles")
            .WithSummary("Super: put one of an agency's roles back to its recommended default")
            .WithDescription("For a permission no role of the agency still holds, which nobody in the agency can give back (D37). "
                + "The role then follows the default, scopes included, and gets permissions later added to it. No body: whatever "
                + "the role holds now is replaced, unless that would leave the agency with no administrator on a day ("
                + LastAdministrator + "). Needs super.jurisdictions (the Super role), which no agency role holds. 404 for an "
                + "agency that is not there; 400 for a role that is not one of the agency roles; 422, role-retired, for a role the "
                + "agency retired (it grants nothing; the agency reinstates it). Answers the role's new version.");

        return roles;
    }

    private static IReadOnlyList<PermissionScopeChoices> ScopeChoices()
        => Permissions.Agency
            .Select(p => new PermissionScopeChoices(p, PermissionScopes.AllowedFor(p).Select(PermissionScopes.NameOf).ToList()))
            .ToList();
}

/// <summary>Answer of <c>GET /api/v1/roles</c>: the roles, and the scopes each permission may be held at.</summary>
public sealed record AgencyRolesResponse(IReadOnlyList<AgencyRoleDto> Roles, IReadOnlyList<PermissionScopeChoices> Scopes);

/// <summary>Body of <c>PUT /api/v1/roles/order</c> (roadmap 3.11, D21): the roles' keys, highest-ranked first.</summary>
public sealed record SetRoleOrderRequest(IReadOnlyList<string>? Roles);

/// <summary>
/// Body of <c>PUT /api/v1/roles/{role}/settings/{key}</c> (roadmap 3.11, D22): the role's value and whether it is locked. Both are
/// asked for: a missing <c>locked</c> is refused, never taken as unlocked.
/// </summary>
public sealed record SetRoleSettingRequest(string? Value, bool? Locked);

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

/// <summary>
/// Body of <c>POST /api/v1/roles</c> (roadmap 1.3R, R3): the name and description, the role to copy (null for none), the grants
/// (null to copy the source's, or for none), and the confirmation that restricted access the role holds was meant (R10).
/// </summary>
public sealed record CreateAgencyRoleRequest(
    string? Name, string? Description = null, string? CopyFrom = null, IReadOnlyList<RoleGrantRequest>? Grants = null,
    bool ConfirmRestrictedAccess = false);

/// <summary>Body of <c>PUT /api/v1/roles/{role}</c> (roadmap 1.3R, R4): the name and description, and the version the list returned.</summary>
public sealed record UpdateAgencyRoleRequest(long ExpectedVersion, string? Name = null, string? Description = null);

/// <summary>Body of <c>POST /api/v1/roles/{role}/retire</c> (roadmap 1.3R, R5): the version the list returned.</summary>
public sealed record RetireAgencyRoleRequest(long ExpectedVersion);

/// <summary>
/// Body of <c>POST /api/v1/roles/{role}/reinstate</c> (roadmap 1.3R, R5): the version the list returned, and the confirmation
/// that restricted access the role gives back to whoever holds it was meant (R10).
/// </summary>
public sealed record ReinstateAgencyRoleRequest(long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>
/// Body of <c>POST /api/v1/roles/preview</c> (roadmap 1.3R, R7): a role's key, a set of grants not saved yet, or both for a set
/// that is to be that role's.
/// </summary>
public sealed record PreviewRoleGrantsRequest(string? Role = null, IReadOnlyList<RoleGrantRequest>? Grants = null);

/// <summary>
/// Body of <c>POST /api/v1/roles/{role}/accept-defaults</c> (roadmap 1.3R, R9): the pending permissions to accept, the version the
/// list returned, and the confirmation that restricted access among them was meant (R10).
/// </summary>
public sealed record AcceptDefaultPermissionsRequest(
    IReadOnlyList<string>? Permissions, long ExpectedVersion, bool ConfirmRestrictedAccess = false);

/// <summary>The role's version after the change, for the next change.</summary>
public sealed record AgencyRoleVersionResponse(string Role, long Version);
