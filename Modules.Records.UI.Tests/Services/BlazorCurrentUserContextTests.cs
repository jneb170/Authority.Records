using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Authorization;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// Inside a circuit the request guard and the page buttons ask <see cref="BlazorCurrentUserContext"/>; it must judge
/// the user by the roles of their active agency, which the tenant provider names (roadmap 1.3).
/// </summary>
public sealed class BlazorCurrentUserContextTests
{
    private static readonly Guid Primary = Guid.NewGuid();
    private static readonly Guid Active = Guid.NewGuid();

    [Fact]
    public void Asks_the_active_agencys_roles()
    {
        // The active agency took incident.write from officers; the primary agency did not.
        var user = Context(Officer(), activeAgency: Active, new OfficersWithoutIncidentWriteIn(Active));

        Assert.False(user.HasPermission(Permissions.IncidentWrite));
        Assert.True(user.HasPermission(Permissions.IncidentRead));
    }

    [Fact]
    public void Another_agencys_change_does_not_apply()
    {
        var user = Context(Officer(), activeAgency: Primary, new OfficersWithoutIncidentWriteIn(Active));

        Assert.True(user.HasPermission(Permissions.IncidentWrite));
    }

    [Fact]
    public void A_signed_out_user_holds_nothing()
    {
        var user = Context(new ClaimsPrincipal(new ClaimsIdentity()), activeAgency: Active, new TestAuthorization.DefaultRolesOnly());

        Assert.False(user.HasPermission(Permissions.IncidentRead));
    }

    private static ClaimsPrincipal Officer() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", Primary.ToString())], "test"));

    private static BlazorCurrentUserContext Context(ClaimsPrincipal user, Guid activeAgency, IAgencyRolePermissions roles)
        => new(new NoHttpContext(), new FixedAuthState(user), new FixedAgency(activeAgency), roles, new ConfigurationBuilder().Build());

    private sealed class OfficersWithoutIncidentWriteIn(Guid agencyId) : TestAuthorization.DefaultRolesOnly
    {
        public override IReadOnlySet<string> For(Guid agency, string role) =>
            agency == agencyId && role == RoleNames.Officer
                ? RolePermissions.For(role).Where(p => p != Permissions.IncidentWrite).ToHashSet()
                : base.For(agency, role);
    }

    /// <summary>A circuit: no HTTP context after the SignalR handshake.</summary>
    private sealed class NoHttpContext : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => null; set { } }
    }

    private sealed class FixedAuthState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }

    private sealed class FixedAgency(Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
