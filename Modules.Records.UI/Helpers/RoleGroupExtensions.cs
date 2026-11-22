using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// Code-side counterpart of <c>&lt;AuthorizeView Roles="@RoleGroups.X"&gt;</c>, for the places markup
/// can't cover (keyboard shortcuts, <c>?autoModify</c>, table column counts). Takes a
/// <see cref="Modules.Records.Application.Abstractions.RoleGroups"/> constant, the same list the
/// command's <c>[RequiresRole]</c> uses, so the UI offers exactly what the server allows.
/// Hiding is a convenience only; <c>AuthorizationBehavior</c> still enforces every command.
/// </summary>
public static class RoleGroupExtensions
{
    public static bool IsInRoleGroup(this ClaimsPrincipal user, string roleGroup) =>
        roleGroup
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(user.IsInRole);

    public static async Task<bool> IsInRoleGroupAsync(this Task<AuthenticationState>? authState, string roleGroup) =>
        authState is not null && (await authState).User.IsInRoleGroup(roleGroup);
}
