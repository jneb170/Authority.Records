using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

/// <summary>
/// Blazor Server-aware tenant provider.
/// IHttpContextAccessor.HttpContext is null after the SignalR handshake,
/// so we fall back to AuthenticationStateProvider which holds the
/// auth state for the entire Blazor circuit.
/// </summary>
public sealed class BlazorTenantProvider : ITenantProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AuthenticationStateProvider _authStateProvider;
    private readonly IActiveAgencyContext _activeAgencyContext;
    private Guid? _backgroundTenantId;

    public BlazorTenantProvider(
        IHttpContextAccessor httpContextAccessor,
        AuthenticationStateProvider authStateProvider,
        IActiveAgencyContext activeAgencyContext)
    {
        _httpContextAccessor = httpContextAccessor;
        _authStateProvider = authStateProvider;
        _activeAgencyContext = activeAgencyContext;
    }

    private ClaimsPrincipal GetUser()
    {
        // During prerender / regular HTTP: use HttpContext
        var httpUser = _httpContextAccessor.HttpContext?.User;
        if (httpUser?.Identity?.IsAuthenticated == true)
            return httpUser;

        // During Blazor Server SignalR phase: use AuthenticationStateProvider.
        // ServerAuthenticationStateProvider returns a completed Task (backed by
        // the initial HTTP request's ClaimsPrincipal), so .GetResult() is safe.
        var state = _authStateProvider.GetAuthenticationStateAsync().GetAwaiter().GetResult();
        return state.User;
    }

    private Guid GetRequiredGuidClaim(ClaimsPrincipal user, string claimType)
    {
        var value = user.FindFirst(claimType)?.Value;
        if (value is null)
            return Guid.Empty;
        return Guid.Parse(value);
    }

    public Guid GetJurisdictionId()
    {
        if (_backgroundTenantId.HasValue) return _backgroundTenantId.Value;
        return GetRequiredGuidClaim(GetUser(), "jurisdiction");
    }

    /// <summary>
    /// The agency the session works in (classic B0, D19): the classic header's, once its context has loaded; before that, a
    /// request's (a page's prerender, a PDF page, a mugshot) is the answer <c>SessionStateMiddleware</c> put on it (D4), and
    /// a circuit's is none until its layout loads the context, which every page waits for. Only work the host runs as a user,
    /// whose principal names no session (the demo seeder), takes the account's own agency from its claims.
    /// </summary>
    public Guid GetAgencyId()
    {
        if (_activeAgencyContext.HasLoaded)
            return _activeAgencyContext.ActiveAgencyId;

        if (_httpContextAccessor.HttpContext is { } http)
            return http.Features.Get<ActiveAgencyFeature>()?.AgencyId ?? Guid.Empty;

        var user = GetUser();
        return user.HasClaim(c => c.Type == AuditClaims.SessionId) ? Guid.Empty : GetRequiredGuidClaim(user, "agency");
    }

    public Guid GetUserId() => GetRequiredGuidClaim(GetUser(), ClaimTypes.NameIdentifier);

    public void SetJurisdictionId(Guid jurisdictionId) => _backgroundTenantId = jurisdictionId;
}
