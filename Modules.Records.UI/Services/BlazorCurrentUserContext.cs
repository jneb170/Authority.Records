using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.UI.Services;

/// <summary>
/// Blazor Server-aware current user. HttpContext is null after the SignalR
/// handshake, so fall back to AuthenticationStateProvider — same pattern as
/// BlazorTenantProvider.
/// </summary>
public sealed class BlazorCurrentUserContext : ICurrentUserContext
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AuthenticationStateProvider _authStateProvider;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _rolePermissions;
    private readonly string _demoEmail;

    public BlazorCurrentUserContext(
        IHttpContextAccessor httpContextAccessor,
        AuthenticationStateProvider authStateProvider,
        ITenantProvider tenantProvider,
        IAgencyRolePermissions rolePermissions,
        IConfiguration configuration)
    {
        _httpContextAccessor = httpContextAccessor;
        _authStateProvider = authStateProvider;
        _tenantProvider = tenantProvider;
        _rolePermissions = rolePermissions;
        _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);
    }

    private ClaimsPrincipal? GetUser()
    {
        var httpUser = _httpContextAccessor.HttpContext?.User;
        if (httpUser?.Identity?.IsAuthenticated == true)
            return httpUser;

        var state = _authStateProvider.GetAuthenticationStateAsync().GetAwaiter().GetResult();
        return state.User;
    }

    public bool IsInRole(string roleName) => GetUser()?.IsInRole(roleName) ?? false;

    /// <summary>
    /// Asks the active agency's roles (roadmap 1.3), so an agency's changes to them apply; a jurisdiction-level permission
    /// follows the user's own roles and home agency instead (<see cref="RolePermissions.IsGrantedInJurisdiction"/>).
    /// </summary>
    public bool HasPermission(string permission)
    {
        var user = GetUser();
        if (user?.Identity?.IsAuthenticated != true)
            return false;
        return Permissions.IsJurisdictionLevel(permission)
            ? RolePermissions.IsGrantedInJurisdiction(permission, HomeAgencyOf(user), user.IsInRole)
            : _rolePermissions.IsGranted(_tenantProvider.GetAgencyId(), UserIdOf(user), permission, user.IsInRole);
    }

    /// <summary>The widest scope among the user's roles in the active agency (roadmap 1.3, PR 5), as <see cref="HasPermission"/> decides.</summary>
    public PermissionScope? ScopeOf(string permission)
    {
        var user = GetUser();
        if (user?.Identity?.IsAuthenticated != true)
            return null;
        return _rolePermissions.ScopeOfForUser(_tenantProvider.GetAgencyId(), HomeAgencyOf(user), UserIdOf(user), permission, user.IsInRole);
    }

    /// <summary>The user's own agency (their <c>agency</c> claim); <see cref="Guid.Empty"/> when they have none.</summary>
    internal static Guid HomeAgencyOf(ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("agency")?.Value, out var agencyId) ? agencyId : Guid.Empty;

    public bool IsDemoUser => DemoUserMatching.IsDemoPrincipal(GetUser(), _demoEmail);

    private static Guid UserIdOf(ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;
}
