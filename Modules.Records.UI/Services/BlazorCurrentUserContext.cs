using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Identity;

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
    private readonly CircuitClientAddress _circuit;
    private readonly string _demoEmail;

    public BlazorCurrentUserContext(
        IHttpContextAccessor httpContextAccessor,
        AuthenticationStateProvider authStateProvider,
        ITenantProvider tenantProvider,
        IAgencyRolePermissions rolePermissions,
        IConfiguration configuration,
        CircuitClientAddress circuit)
    {
        _httpContextAccessor = httpContextAccessor;
        _authStateProvider = authStateProvider;
        _tenantProvider = tenantProvider;
        _rolePermissions = rolePermissions;
        _circuit = circuit;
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
    /// Asks the active agency's roles (roadmap 1.3; classic B0, D10), so an agency's changes to them apply; a
    /// jurisdiction-level permission follows the user's own roles and home agency instead
    /// (<see cref="RolePermissions.IsGrantedInJurisdiction"/>). A session that works in no agency holds no agency-level
    /// permission unless the account has no home agency either, the rule the API applies (<see cref="ActiveAgencyPermissions"/>).
    /// </summary>
    public bool HasPermission(string permission)
    {
        var user = GetUser();
        return user?.Identity?.IsAuthenticated == true
            && ActiveAgencyPermissions.IsGranted(
                _rolePermissions, _tenantProvider.GetAgencyId(), HomeAgencyOf(user), UserIdOf(user), permission, user.IsInRole);
    }

    /// <summary>The widest scope among the user's roles in the active agency (roadmap 1.3, PR 5), as <see cref="HasPermission"/> decides.</summary>
    public PermissionScope? ScopeOf(string permission)
    {
        var user = GetUser();
        return user?.Identity?.IsAuthenticated == true
            ? ActiveAgencyPermissions.ScopeOf(
                _rolePermissions, _tenantProvider.GetAgencyId(), HomeAgencyOf(user), UserIdOf(user), permission, user.IsInRole)
            : null;
    }

    /// <summary>
    /// The user's own agency (their <c>agency</c> claim); <see cref="Guid.Empty"/> when they have none. It decides a
    /// jurisdiction-level permission, and whether a session in no agency may hold an agency-level one (D10).
    /// </summary>
    internal static Guid HomeAgencyOf(ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("agency")?.Value, out var agencyId) ? agencyId : Guid.Empty;

    public bool IsDemoUser => DemoUserMatching.IsDemoPrincipal(GetUser(), _demoEmail);

    public bool IsSharedDemoAccount => DemoUserMatching.IsSharedDemoPrincipal(GetUser(), _demoEmail);

    /// <summary>
    /// The signed-in user of the HTTP request (a page's prerender), or of the circuit a browser opened (roadmap 1.5 PR 3a,
    /// D1). Null in a scope that is neither: the demo seeder sets a user on a scope of its own, which has no session.
    /// </summary>
    public ClaimsPrincipal? BrowserUser
    {
        get
        {
            if (_httpContextAccessor.HttpContext is { } http)
                return http.User.Identity?.IsAuthenticated == true ? http.User : null;
            if (!_circuit.IsCircuit)
                return null;
            var user = _authStateProvider.GetAuthenticationStateAsync().GetAwaiter().GetResult().User;
            return user.Identity?.IsAuthenticated == true ? user : null;
        }
    }

    private static Guid UserIdOf(ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;
}
