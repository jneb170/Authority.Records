using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Services;

/// <summary>
/// Who is calling user administration: the one place <see cref="UserManagementService"/> reads its caller from (classic
/// B1a). In a Blazor circuit, and a page's prerender, it is the circuit's authentication state, as the classic pages have
/// always read it. On <c>/api</c> there is no circuit and no authentication state is ever set, so it is the request's
/// signed-in user, as the API's user context gives it (<see cref="ICurrentUserContext.BrowserUser"/>).
/// </summary>
/// <remarks>
/// The user context is looked up in a scope of its own at each call, as the service's role-permission lookups are, never
/// injected: in a circuit the user context's tenant provider depends on the active agency's context, which depends on the
/// user service, so injecting it here would be a dependency cycle. The new scope's user context is the API's on an
/// <c>/api</c> request (<c>RecordsApi.AddPrincipalOnlyTenancy</c> decides by the request's path), and reads the request's
/// user.
/// </remarks>
public sealed class UserAdministrationCaller(
    AuthenticationStateProvider authStateProvider,
    IHttpContextAccessor httpContextAccessor,
    IServiceScopeFactory serviceScopeFactory)
{
    private static ClaimsPrincipal Nobody => new(new ClaimsIdentity());

    /// <summary>The signed-in caller, or a principal with no identity when there is none.</summary>
    public async Task<ClaimsPrincipal> GetAsync()
    {
        if (ApiRoutes.IsApiRequest(httpContextAccessor.HttpContext))
        {
            using var scope = serviceScopeFactory.CreateScope();
            return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().BrowserUser ?? Nobody;
        }

        return (await authStateProvider.GetAuthenticationStateAsync()).User;
    }
}
