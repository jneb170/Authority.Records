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

    /// <summary>
    /// Asks the active agency's version of the user's roles (roadmap 1.3; classic B0, D10), so an agency's changes to them
    /// apply and a role held in one agency is not held in another; a jurisdiction-level permission follows the user's own
    /// roles and home agency instead (<see cref="RolePermissions.IsGrantedInJurisdiction"/>), as on the pages. A session that
    /// works in no agency holds no agency-level permission unless the account has no home agency either
    /// (<see cref="ActiveAgencyPermissions"/>).
    /// </summary>
    public bool HasPermission(string permission)
    {
        var http = _httpContextAccessor.HttpContext;
        var user = http?.User;
        return user?.Identity?.IsAuthenticated == true
            && ActiveAgencyPermissions.IsGranted(_rolePermissions, ActiveAgencyOf(http!), HomeAgencyOf(user), UserIdOf(user), permission, user.IsInRole);
    }

    /// <summary>The widest scope among the user's roles in the active agency (roadmap 1.3, PR 5), as <see cref="HasPermission"/> decides.</summary>
    public PermissionScope? ScopeOf(string permission)
    {
        var http = _httpContextAccessor.HttpContext;
        var user = http?.User;
        return user?.Identity?.IsAuthenticated == true
            ? ActiveAgencyPermissions.ScopeOf(_rolePermissions, ActiveAgencyOf(http!), HomeAgencyOf(user), UserIdOf(user), permission, user.IsInRole)
            : null;
    }

    /// <summary>
    /// The agency the request works in (<see cref="ActiveAgencyFeature"/>, classic B0, D4); <see cref="Guid.Empty"/>, which
    /// holds no agency's roles, for a request with none (Super). Not <see cref="HttpTenantProvider"/>, which throws then.
    /// </summary>
    private static Guid ActiveAgencyOf(HttpContext http) => http.Features.Get<ActiveAgencyFeature>()?.AgencyId ?? Guid.Empty;

    /// <summary>The user's own agency (their <c>agency</c> claim), for a jurisdiction-level permission; empty when none.</summary>
    private static Guid HomeAgencyOf(System.Security.Claims.ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("agency")?.Value, out var agencyId) ? agencyId : Guid.Empty;

    private static Guid UserIdOf(System.Security.Claims.ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

    public bool IsDemoUser =>
        DemoUserMatching.IsDemoPrincipal(_httpContextAccessor.HttpContext?.User, _demoEmail);

    public bool IsSharedDemoAccount =>
        DemoUserMatching.IsSharedDemoPrincipal(_httpContextAccessor.HttpContext?.User, _demoEmail);

    /// <summary>The request's signed-in user: an HTTP request always comes from a browser or another client (roadmap 1.5 PR 3a, D1).</summary>
    public System.Security.Claims.ClaimsPrincipal? BrowserUser =>
        _httpContextAccessor.HttpContext?.User is { Identity.IsAuthenticated: true } user ? user : null;
}
