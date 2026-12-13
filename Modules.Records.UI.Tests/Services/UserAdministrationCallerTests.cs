using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Api;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// The user service's one reading of its caller (classic B1a), with the host's own wiring: the circuit's authentication
/// state off <c>/api</c>, the request's signed-in user on <c>/api</c> (never the circuit's state, which no API request has),
/// and on <c>/api</c> with no signed-in user a caller with no identity, who belongs to no agency and is not Super, so
/// the service lets them manage no one.
/// </summary>
public sealed class UserAdministrationCallerTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static ClaimsPrincipal Signed(string id) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "test"));

    [Fact]
    public async Task Off_the_api_it_is_the_circuits_state()
    {
        using var scope = host.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var circuitUser = Signed("circuit-user");

        // A circuit's event has no HTTP context, and a page's prerender is a request outside /api.
        foreach (var http in new HttpContext?[] { null, Request("/admin/users", Signed("prerender-user")) })
        {
            accessor.HttpContext = http;
            try
            {
                var caller = await new UserAdministrationCaller(new FixedState(circuitUser), accessor,
                    scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()).GetAsync();
                Assert.Same(circuitUser, caller);
            }
            finally
            {
                accessor.HttpContext = null;
            }
        }
    }

    [Fact]
    public async Task On_the_api_it_is_the_requests_user_and_with_none_a_caller_with_no_identity()
    {
        using var scope = host.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var resolver = new UserAdministrationCaller(new ThrowingState(), accessor,
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>());

        var requestUser = Signed("request-user");
        accessor.HttpContext = Request(ApiRoutes.V1 + "/users", requestUser);
        try
        {
            Assert.Same(requestUser, await resolver.GetAsync());

            // Signed out (the routes refuse that first; the resolver must still not invent a caller).
            accessor.HttpContext = Request(ApiRoutes.V1 + "/users", new ClaimsPrincipal(new ClaimsIdentity()));
            var nobody = await resolver.GetAsync();
            Assert.False(nobody.Identity?.IsAuthenticated ?? false);
            Assert.Null(nobody.FindFirst(ClaimTypes.NameIdentifier));
            Assert.False(nobody.IsInRole(AgencyMembership.SuperRole));
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private static DefaultHttpContext Request(string path, ClaimsPrincipal user)
    {
        var http = new DefaultHttpContext { User = user };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("localhost");
        http.Request.Path = path;
        return http;
    }

    private sealed class FixedState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }

    /// <summary>An API request never has a circuit's state: reading it there would be the bug.</summary>
    private sealed class ThrowingState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            throw new InvalidOperationException("No authentication state on /api.");
    }
}
