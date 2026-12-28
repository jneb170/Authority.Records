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
    private static readonly Guid Primary = new("0b0a0000-0000-0000-0000-00000000000a");
    private static readonly Guid Active = new("0b0a0000-0000-0000-0000-00000000000b");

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
        Assert.Empty(user.Roles);
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public void A_session_in_no_agency_holds_nothing_of_the_default_role_set(string role)
    {
        // An account with a home agency whose agencies are all closed to it works in no agency (classic B0, D4): no agency
        // has roles there, so it holds no agency-level permission, as on the API (D10); a jurisdiction-level one is still
        // its own roles' and home agency's.
        var principal = InRole(role, home: Primary);
        var user = Context(principal, activeAgency: Guid.Empty, new TestAuthorization.DefaultRolesOnly());

        foreach (var permission in Permissions.All)
        {
            var expected = RolePermissions.IsGrantedInJurisdiction(permission, Primary, principal.IsInRole);
            Assert.Equal(expected, user.HasPermission(permission));
            Assert.Equal(expected ? PermissionScope.Agency : null, user.ScopeOf(permission));
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public void A_session_in_an_agency_is_judged_as_before(string role)
    {
        // Working in its home agency or another: the agency's roles for an agency-level permission, the home agency for a
        // jurisdiction-level one, exactly as before the no-agency rule.
        var roles = new OfficersWithoutIncidentWriteIn(Active);
        var principal = InRole(role, home: Primary);
        foreach (var agency in new[] { Primary, Active })
        {
            var user = Context(principal, agency, roles);
            foreach (var permission in Permissions.All)
            {
                Assert.Equal(roles.IsGrantedToUser(agency, Primary, Guid.Empty, permission, principal.IsInRole), user.HasPermission(permission));
                Assert.Equal(roles.ScopeOfForUser(agency, Primary, Guid.Empty, permission, principal.IsInRole), user.ScopeOf(permission));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public void An_account_with_no_home_agency_keeps_the_default_role_set_in_no_agency(string role)
    {
        // A jurisdiction administrator (no agency of its own) and a Super user hold at no agency what they held before B0.
        var principal = InRole(role, home: null);
        var roles = new TestAuthorization.DefaultRolesOnly();
        var user = Context(principal, activeAgency: Guid.Empty, roles);

        foreach (var permission in Permissions.All)
        {
            Assert.Equal(roles.IsGrantedToUser(Guid.Empty, Guid.Empty, Guid.Empty, permission, principal.IsInRole), user.HasPermission(permission));
            Assert.Equal(roles.ScopeOfForUser(Guid.Empty, Guid.Empty, Guid.Empty, permission, principal.IsInRole), user.ScopeOf(permission));
        }
        if (role == RoleNames.Admin)
            Assert.True(user.HasPermission(Permissions.AdminUsers));
    }

    public static TheoryData<string> Roles() => new(RoleNames.All);

    [Fact]
    public void A_circuit_goes_by_the_roles_held_now_not_the_ones_it_was_opened_with()
    {
        // Roadmap 1.3R, R12: the role was exchanged for another while the tab stayed open.
        var principal = Officer();
        var user = Context(principal, activeAgency: Primary, new TestAuthorization.DefaultRolesOnly());
        Assert.Equal([RoleNames.Officer], user.Roles);

        TestAuthorization.Users.Give(Guid.Parse(principal.FindFirst(ClaimTypes.NameIdentifier)!.Value), RoleNames.Dispatcher);

        Assert.Equal([RoleNames.Dispatcher], user.Roles);
        Assert.False(user.IsInRole(RoleNames.Officer));
        Assert.True(user.IsInRole(RoleNames.Dispatcher));
        Assert.False(user.HasPermission(Permissions.IncidentWrite));
        Assert.Null(user.ScopeOf(Permissions.IncidentWrite));
    }

    [Fact]
    public void A_role_held_until_a_date_is_held_today_and_not_for_good()
    {
        // Roadmap 1.3R PR 5b (R13): what somebody puts into a role by way of a page lasts, so they must hold it for good.
        var principal = Officer();
        TestAuthorization.Users.GiveUntilADate(Guid.Parse(principal.FindFirst(ClaimTypes.NameIdentifier)!.Value), RoleNames.Admin);
        var user = Context(principal, activeAgency: Primary, new TestAuthorization.DefaultRolesOnly());

        Assert.True(user.IsInRole(RoleNames.Admin));
        Assert.True(user.HoldsRoleNowOrLater(RoleNames.Admin));
        Assert.Equal(PermissionScope.Agency, user.ScopeOf(Permissions.AdminRoles));
        Assert.False(user.HoldsRoleForGood(RoleNames.Admin));
        Assert.Null(user.ScopeForGood(Permissions.AdminRoles));
        Assert.True(user.HoldsRoleForGood(RoleNames.Officer));
        Assert.Equal(PermissionScope.Agency, user.ScopeForGood(Permissions.IncidentWrite));
    }

    private static ClaimsPrincipal InRole(string role, Guid? home) => TestAuthorization.Users.SignIn(home, role);

    private static ClaimsPrincipal Officer() => InRole(RoleNames.Officer, Primary);

    private static BlazorCurrentUserContext Context(ClaimsPrincipal user, Guid activeAgency, IAgencyRolePermissions roles)
        => new(new NoHttpContext(), new FixedAuthState(user), new FixedAgency(activeAgency), roles, TestAuthorization.Users,
            new ConfigurationBuilder().Build(), new CircuitClientAddress());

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
