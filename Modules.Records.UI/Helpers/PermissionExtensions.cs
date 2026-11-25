using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// Code-side counterpart of <c>&lt;AuthorizeView Policy="@Permissions.X"&gt;</c>, for the places markup can't cover
/// (keyboard shortcuts, <c>?autoModify</c>, table column counts). It asks the same <see cref="RolePermissions"/>
/// map as the request's <c>[RequiresPermission]</c>, so the UI offers exactly what the server allows (roadmap 1.3).
/// Hiding is a convenience only; <c>AuthorizationBehavior</c> still enforces every request.
/// </summary>
public static class PermissionExtensions
{
    public static bool HasPermission(this ClaimsPrincipal user, string permission) =>
        user.Identity?.IsAuthenticated == true && RolePermissions.IsGranted(permission, user.IsInRole);

    public static async Task<bool> HasPermissionAsync(this Task<AuthenticationState>? authState, string permission) =>
        authState is not null && (await authState).User.HasPermission(permission);
}
