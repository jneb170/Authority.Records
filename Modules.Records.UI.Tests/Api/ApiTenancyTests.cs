using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Api;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// For a request under /api the tenant and user come from the signed-in session alone (the HTTP providers: the
/// jurisdiction claim and the session's agency, classic B0); pages and
/// the Blazor circuit keep the providers that follow the agency picked in the header.
/// </summary>
public sealed class ApiTenancyTests
{
    [Theory]
    [InlineData("/api/v1/incidents", typeof(HttpTenantProvider), typeof(HttpCurrentUserContext))]
    [InlineData("/API/v1/charges", typeof(HttpTenantProvider), typeof(HttpCurrentUserContext))]
    [InlineData("/admin/configurations", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    [InlineData("/_blazor", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    [InlineData("/apiary", typeof(BlazorTenantProvider), typeof(BlazorCurrentUserContext))]
    public void ApiRequests_GetThePrincipalOnlyTenant_EverythingElseTheBlazorOne(string path, Type tenantType, Type userType)
    {
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddRecordsApi();

        // Only the registrations are under test; resolving the concrete providers would need the whole host.
        var tenant = services.Last(d => d.ServiceType == typeof(ITenantProvider));
        var user = services.Last(d => d.ServiceType == typeof(Modules.Records.Application.Abstractions.ICurrentUserContext));
        Assert.Equal(ServiceLifetime.Scoped, tenant.Lifetime);

        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { Request = { Path = path } } };
        var chosen = new List<Type>();
        var probe = new ProbeProvider(accessor, chosen);
        tenant.ImplementationFactory!(probe);
        user.ImplementationFactory!(probe);

        Assert.Equal([tenantType, userType], chosen);
    }

    /// <summary>Answers the accessor, and records which concrete provider the factory asked for instead of building it.</summary>
    private sealed class ProbeProvider(IHttpContextAccessor accessor, List<Type> chosen) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IHttpContextAccessor))
                return accessor;
            chosen.Add(serviceType);
            return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(serviceType);
        }
    }
}

/// <summary>
/// Classic B0, case 12: every signed-in request, under /api or not, has its agency resolved and checked against the
/// account's agencies by <see cref="Modules.Records.UI.Middleware.SessionStateMiddleware"/> in the host's own pipeline, the
/// one place that answers it; a Super user's and an anonymous request get none, so the providers that need one throw
/// rather than guess.
/// </summary>
public sealed class SessionAgencyOnEveryRequestTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Theory]
    [InlineData("/api/v1/incidents?pageSize=1")]
    [InlineData("/admin/configurations")]
    [InlineData("/")]
    public async Task Every_signed_in_request_has_its_agency_resolved_and_checked(string path)
    {
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        await host.EnsureAgencyAsync(home, name: "Harbor Police", code: "HAR");
        await host.EnsureAgencyAsync(other, name: "Orchard Police", code: "ORC");
        var account = await host.CreateUserAsync(Modules.Records.Application.Abstractions.RoleNames.Officer, home);
        await host.AddMembershipAsync(account.UserId, other);
        using var client = await host.SignedInAsync(account);
        await ApiRecords.JsonAsync(await client.PutAsync("/api/v1/auth/active-agency", new { agencyId = other }));
        var session = Assert.Single(await host.SessionsOfAsync(account.UserId));

        // The account leaves the agency the session works in behind its back; the next request, of whatever kind, notices.
        await host.RemoveMembershipAsync(account.UserId, other);
        await host.ForgetCachedSessionAsync(session.Id);
        await client.Http.GetAsync(path);

        Assert.Null(Assert.Single(await host.SessionsOfAsync(account.UserId)).ActiveAgencyId);
        var reset = Assert.Single(await host.AuditRowsOfAsync(account.UserId),
            r => r.ActionType == Modules.Records.Application.Abstractions.Audit.AuthenticationActions.ActiveAgencyReset);
        Assert.Equal(home, reset.AgencyId);
    }

    [Fact]
    public async Task The_answer_is_the_sessions_agency_whatever_the_path()
    {
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        await host.EnsureAgencyAsync(home, name: "Harbor Police", code: "HAR");
        await host.EnsureAgencyAsync(other, name: "Orchard Police", code: "ORC");
        var account = await host.CreateUserAsync(Modules.Records.Application.Abstractions.RoleNames.Officer, home);
        await host.AddMembershipAsync(account.UserId, other);
        using var client = await host.SignedInAsync(account);
        await ApiRecords.JsonAsync(await client.PutAsync("/api/v1/auth/active-agency", new { agencyId = other }));

        foreach (var path in new[] { "/api/v1/incidents", "/incidents/10000", "/_blazor", "/cases/filings/packet.pdf" })
        {
            var seen = await FeatureSeenAsync(account, path);
            Assert.NotNull(seen);
            Assert.Equal(other, seen.AgencyId);
            Assert.Equal(new[] { home, other }.Order(), seen.Agencies.Select(a => a.Id).Order());
        }
    }

    [Fact]
    public async Task A_super_users_request_and_an_anonymous_one_carry_none()
    {
        var super = await host.CreateUserAsync(Modules.Records.Application.Abstractions.RoleNames.Super, Guid.Empty);
        using var client = await host.SignedInAsync(super);

        Assert.Null(await FeatureSeenAsync(super, "/api/v1/auth/me"));
        Assert.Null(await FeatureSeenAsync(null, "/api/v1/auth/me"));
    }

    /// <summary>
    /// Runs the host's own session middleware on a request of <paramref name="account"/>'s latest session (its principal as
    /// the cookie carries it), and answers the agency the rest of the pipeline would see.
    /// </summary>
    private async Task<ActiveAgencyFeature?> FeatureSeenAsync(TestAccount? account, string path)
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Path = path;
        if (account is not null)
        {
            var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
            var principal = await services.GetRequiredService<Microsoft.AspNetCore.Identity.IUserClaimsPrincipalFactory<ApplicationUser>>()
                .CreateAsync(user);
            var sessionId = (await host.SessionsOfAsync(account.UserId)).Last().Id;
            ((System.Security.Claims.ClaimsIdentity)principal.Identity!).AddClaim(
                new System.Security.Claims.Claim(Modules.Records.Application.Abstractions.Audit.AuditClaims.SessionId, sessionId));
            http.User = principal;
        }

        ActiveAgencyFeature? seen = null;
        var middleware = new Modules.Records.UI.Middleware.SessionStateMiddleware(context =>
        {
            seen = context.Features.Get<ActiveAgencyFeature>();
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(http, services.GetRequiredService<SessionValidator>(), services.GetRequiredService<ActiveAgencySwitcher>(),
            services.GetRequiredService<ISessionStore>(), services.GetRequiredService<TimeProvider>());
        return seen;
    }
}
