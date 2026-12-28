using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Roles.Queries.GetPermissionCatalog;
using Modules.Records.Application.Roles.Queries.GetPermissionHolders;

namespace Modules.Records.UI.Api;

/// <summary>
/// The permission catalogue and who holds each permission in the agency (roadmap 1.3, PR 7a), for the role editor of 1.3R and
/// the CJIS account review. Both need <c>admin.roles</c>, which belongs to a core module that cannot be switched off. The
/// requests decide what each answer holds, through the checks every request makes; these routes add no rule of their own.
/// </summary>
public static class PermissionApiEndpoints
{
    public static RouteGroupBuilder MapPermissionApi(this RouteGroupBuilder api)
    {
        var permissions = api.MapGroup("/permissions").WithTags("Permissions");

        permissions.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetPermissionCatalogQuery(), ct))
            .WithSummary("The permissions an agency's roles may hold, each with its module, description and the scopes it takes")
            .WithDescription("In catalogue order, the same in every agency. module is the key of the module it belongs to (GET "
                + "/api/v1/modules says which the agency uses); scopable is true when a role may hold it narrower than agency now, "
                + "and scopes lists the scopes it may be held at, narrowest first; requires are the permissions it is held only "
                + "together with; restrictedAccess marks a permission the agency administrator does not hold by default (D27).");

        permissions.MapGet("/{permission}/holders", HoldersAsync)
            .WithSummary("The roles and users that hold a permission in the agency you work in")
            .WithDescription("roles are the agency's roles that hold it, with their scope. users are a page of the agency's users whose "
                + "roles hold it (by name, then id), each with the roles it comes from (a role given for dates with its first and last day), its widest scope, and inEffect, what the "
                + "server's own check answers for them today by their roles, the modules and their units (isActive false: the account "
                + "signs in to nothing); notInEffect says why not (requirement-missing, module-switched-off, module-limited-to-units, not-started, or refused when the "
                + "agency's roles or modules changed during the read). laterRoles are the roles given to them from a later day that hold it: "
                + "somebody only these give it is listed too, not-started, with no fromRoles. "
                + "moduleEnabled and limitedToUnits are the module's state in the agency, a module it needs included. 400 for a "
                + "permission that is not one an agency's roles hold.");

        return permissions;
    }

    private static Task<PermissionHoldersDto> HoldersAsync(
        string permission, [AsParameters] PermissionHoldersParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetPermissionHoldersQuery(permission, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);
}

/// <summary>A page of a permission's users, as query string values. Every one is optional.</summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Users per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record PermissionHoldersParameters(int? Page = null, int? PageSize = null);
