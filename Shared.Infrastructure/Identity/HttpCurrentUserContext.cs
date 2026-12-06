using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

public sealed class HttpCurrentUserContext : ICurrentUserContext
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IAgencyRolePermissions _rolePermissions;
    private readonly string _demoEmail;

    public HttpCurrentUserContext(
        IHttpContextAccessor httpContextAccessor,
        IAgencyRolePermissions rolePermissions,
        IConfiguration configuration)
    {
        _httpContextAccessor = httpContextAccessor;
        _rolePermissions = rolePermissions;
        _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);
    }

    public bool IsInRole(string roleName)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.IsInRole(roleName) ?? false;
    }

    /// <summary>Asks the user's agency's roles (roadmap 1.3), so an agency's changes to them apply.</summary>
    public bool HasPermission(string permission)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.Identity?.IsAuthenticated == true
            && _rolePermissions.IsGrantedToUser(AgencyOf(user), AgencyOf(user), UserIdOf(user), permission, user.IsInRole);
    }

    /// <summary>The widest scope among the user's roles in their agency (roadmap 1.3, PR 5), as <see cref="HasPermission"/> decides.</summary>
    public PermissionScope? ScopeOf(string permission)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.Identity?.IsAuthenticated == true
            ? _rolePermissions.ScopeOfForUser(AgencyOf(user), AgencyOf(user), UserIdOf(user), permission, user.IsInRole)
            : null;
    }

    // The agency claim, not HttpTenantProvider, which throws for a user without one (Super).
    private static Guid AgencyOf(System.Security.Claims.ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("agency")?.Value, out var agencyId) ? agencyId : Guid.Empty;

    private static Guid UserIdOf(System.Security.Claims.ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    public bool IsDemoUser =>
        DemoUserMatching.IsDemoPrincipal(_httpContextAccessor.HttpContext?.User, _demoEmail);
}
