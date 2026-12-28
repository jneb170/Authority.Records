using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Each page policy is a permission name and admits exactly the roles that hold it in the user's active agency, the
/// same answer the request guards get, so a policy-guarded page never lets in a user whose requests the server then
/// refuses (roadmap 1.3). With no changes in the agency, that is the default role set.
/// </summary>
public sealed class RecordsAuthorizationPoliciesTests
{
    private static readonly Guid Home = new("0b0a0000-0000-0000-0000-00000000000a");
    private static readonly Guid Other = new("0b0a0000-0000-0000-0000-00000000000b");

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var permission in Permissions.All)
            foreach (var role in RoleNames.All)
                data.Add(permission, role);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_permission_policy_admits_exactly_the_roles_that_hold_it(string permission, string role)
    {
        var result = await Authorize(User(role), permission);

        // The test user has no agency claim, so a jurisdiction admin's power (roadmap 1.26) is held through the Admin role.
        Assert.Equal(RolePermissions.For(role).Contains(permission)
            || RolePermissions.IsGrantedInJurisdiction(permission, Guid.Empty, r => r == role), result);
    }

    [Fact]
    public async Task Agency_setup_is_refused_to_an_admin_with_an_agency_of_their_own()
    {
        var home = Home;
        var agencyAdmin = User(RoleNames.Admin, home);

        Assert.False(await Authorize(agencyAdmin, Permissions.AgencySetUp, agencyId: home));
        Assert.True(await Authorize(User(RoleNames.Admin), Permissions.AgencySetUp));
        Assert.True(await Authorize(agencyAdmin, Permissions.AdminAgencies, agencyId: home));
    }

    [Fact]
    public async Task A_page_policy_admits_nothing_of_the_default_role_set_to_a_session_in_no_agency()
    {
        // An account with a home agency whose agencies are all closed to it works in no agency (classic B0, D4), where no
        // agency has roles: it is refused every agency-level page, as the API refuses it (D10). A jurisdiction-level policy
        // still follows its own roles and home agency.
        var home = Home;
        await using var provider = PagePolicies(agencyId: Guid.Empty);
        foreach (var role in RoleNames.All)
        {
            var user = User(role, home);
            foreach (var permission in Permissions.All)
                Assert.Equal(RolePermissions.IsGrantedInJurisdiction(permission, home, user.IsInRole), await Authorize(provider, user, permission));
        }
        Assert.False(await Authorize(provider, User(RoleNames.Admin, home), PermissionPolicyProvider.AnyOf(Permissions.ChargeSeed, Permissions.AdminCharges)));
    }

    [Fact]
    public async Task Where_the_tenant_cannot_answer_a_page_policy_decides_as_in_no_agency()
    {
        // HttpTenantProvider throws for a request with no agency resolved on it; the handler then decides in no agency:
        // nothing agency-level for an account with a home agency, the default role set for one with none (Super, a
        // jurisdiction administrator).
        var services = new ServiceCollection().AddLogging();
        services.AddScoped<Modules.Records.Domain.Abstractions.ITenantProvider>(_ => new NoAgencyResolved());
        services.AddPagePolicies();
        await using var provider = services.BuildServiceProvider();

        Assert.False(await Authorize(provider, User(RoleNames.Officer, Home), Permissions.IncidentRead));
        Assert.True(await Authorize(provider, User(RoleNames.Officer), Permissions.IncidentRead));
        Assert.True(await Authorize(provider, User(RoleNames.Super), Permissions.SuperJurisdictions));
    }

    /// <summary>A tenant provider that throws, as <c>HttpTenantProvider</c> does for a request with no agency resolved on it.</summary>
    private sealed class NoAgencyResolved : Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public Guid GetJurisdictionId() => throw new InvalidOperationException("No jurisdiction.");
        public Guid GetAgencyId() => throw new InvalidOperationException("No agency.");
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    [Fact]
    public async Task A_page_policy_for_a_session_in_its_agency_is_decided_as_before()
    {
        // Working in its home agency or another: that agency's roles for an agency-level policy, the home agency for a
        // jurisdiction-level one.
        var home = Home;
        var other = Other;
        var roles = new OfficersTailoredIn(other);
        foreach (var agency in new[] { home, other })
        {
            await using var provider = PagePolicies(agency, roles);
            foreach (var role in RoleNames.All)
            {
                var user = User(role, home);
                foreach (var permission in Permissions.All)
                    Assert.Equal(roles.IsGrantedToUser(agency, home, Guid.Empty, permission, user.IsInRole), await Authorize(provider, user, permission));
            }
        }
    }

    [Fact]
    public async Task An_any_of_policy_admits_a_holder_of_either_permission()
    {
        var policy = PermissionPolicyProvider.AnyOf(Permissions.ChargeSeed, Permissions.AdminCharges);

        Assert.True(await Authorize(User(RoleNames.Supervisor), policy));   // charge.seed only
        Assert.True(await Authorize(User(RoleNames.Admin), policy));
        Assert.False(await Authorize(User(RoleNames.Officer), policy));
    }

    [Fact]
    public async Task A_signed_out_user_is_refused_and_an_unknown_policy_is_not_a_permission()
    {
        Assert.False(await Authorize(new ClaimsPrincipal(new ClaimsIdentity()), Permissions.IncidentRead));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Authorize(User(RoleNames.Admin), "incident.raed"));
    }

    [Fact]
    public async Task An_any_of_name_with_an_empty_part_is_not_a_permission()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Authorize(User(RoleNames.Admin), Permissions.IncidentRead + PermissionPolicyProvider.AnySeparator));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Authorize(User(RoleNames.Admin), PermissionPolicyProvider.AnySeparator));
    }

    [Fact]
    public async Task Dispatcher_reads_the_indices_but_no_report_and_writes_nothing()
    {
        // The default role set (1.3 PR 6): a dispatcher looks up names and the like, and reads no incident.
        Assert.True(await Authorize(User(RoleNames.Dispatcher), Permissions.NameRead));
        Assert.False(await Authorize(User(RoleNames.Dispatcher), Permissions.IncidentRead));
        Assert.False(await Authorize(User(RoleNames.Dispatcher), Permissions.IncidentWrite));
        Assert.False(await Authorize(User(RoleNames.Dispatcher), Permissions.NameWrite));
    }

    private static ClaimsPrincipal User(string role) => TestAuthorization.Users.SignIn(home: null, role);

    private static ClaimsPrincipal User(string role, Guid home) => TestAuthorization.Users.SignIn(home, role);

    [Fact]
    public async Task A_page_policy_asks_the_roles_held_now_and_the_sign_in_only_for_a_jurisdiction_level_power()
    {
        // Roadmap 1.3R, R12: the cookie says Officer; the account has been made a supervisor since, or holds nothing any more.
        var promoted = User(RoleNames.Officer, Home);
        TestAuthorization.Users.Give(IdOf(promoted), RoleNames.Supervisor);
        Assert.True(await Authorize(promoted, Permissions.IncidentApprove, agencyId: Home));
        var stripped = User(RoleNames.Officer, Home);
        TestAuthorization.Users.Give(IdOf(stripped));
        Assert.False(await Authorize(stripped, Permissions.IncidentRead, agencyId: Home));

        // A jurisdiction administrator's own power stays with the sign-in, which ends with the security stamp.
        var administrator = User(RoleNames.Admin);
        TestAuthorization.Users.Give(IdOf(administrator));
        Assert.True(await Authorize(administrator, Permissions.AgencySetUp));
        Assert.False(await Authorize(administrator, Permissions.AdminUsers));

        static Guid IdOf(ClaimsPrincipal user) => Guid.Parse(user.FindFirst(ClaimTypes.NameIdentifier)!.Value);
    }

    [Fact]
    public async Task A_page_policy_asks_the_active_agencys_roles_not_the_defaults()
    {
        // The agency gave officers incident.delete and took incident.write from them; another agency did not.
        var tailored = Guid.NewGuid();
        var roles = new OfficersTailoredIn(tailored);

        Assert.True(await Authorize(User(RoleNames.Officer), Permissions.IncidentDelete, roles, tailored));
        Assert.False(await Authorize(User(RoleNames.Officer), Permissions.IncidentWrite, roles, tailored));
        Assert.False(await Authorize(User(RoleNames.Officer), Permissions.IncidentDelete, roles, Guid.NewGuid()));
        Assert.True(await Authorize(User(RoleNames.Officer), Permissions.IncidentWrite, roles, Guid.NewGuid()));
    }

    [Fact]
    public async Task A_page_policy_loads_the_active_agency_before_deciding()
    {
        // The router authorizes before the layout loads the active agency. A user whose primary agency is A but who
        // chose B must be judged by B's roles, as their requests will be.
        var agencyA = Guid.NewGuid();
        var agencyB = Guid.NewGuid();
        var active = new ActiveAgencyNotYetLoaded(primary: agencyA, chosen: agencyB);

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<Modules.Records.UI.Services.IActiveAgencyContext>(active);
        services.AddScoped<Modules.Records.Domain.Abstractions.ITenantProvider>(_ => active);
        services.AddPagePolicies(new OfficersTailoredIn(agencyB));
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();

        Assert.True((await authorization.AuthorizeAsync(User(RoleNames.Officer), Permissions.IncidentDelete)).Succeeded);
        Assert.True(active.HasLoaded);
    }

    /// <summary>An active-agency context whose tenant answers another agency until it is loaded.</summary>
    private sealed class ActiveAgencyNotYetLoaded(Guid primary, Guid chosen)
        : Modules.Records.UI.Services.IActiveAgencyContext, Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<Modules.Records.UI.Services.ActiveAgencyOption> AvailableAgencies => [];
        public Guid ActiveAgencyId => HasLoaded ? chosen : Guid.Empty;
        public string? ActiveAgencyName => null;
        public bool HasLoaded { get; private set; }
        public bool HasAvailableAgencies => true;
        public bool HasSelectedAgency => HasLoaded;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() { HasLoaded = true; return Task.CompletedTask; }
        public Task<Modules.Records.UI.Services.AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(Modules.Records.UI.Services.AgencySelectionResult.Unchanged);
        public Task<bool> MatchesSessionAsync() => Task.FromResult(true);
        public IDisposable AcquireSelectionLock() => new MemoryStream();

        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => HasLoaded ? chosen : primary;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class OfficersTailoredIn(Guid agencyId) : TestAuthorization.DefaultRolesOnly
    {
        public override IReadOnlySet<string> For(Guid agency, string role) =>
            agency == agencyId && role == RoleNames.Officer
                ? new HashSet<string>(RolePermissions.For(role).Append(Permissions.IncidentDelete).Where(p => p != Permissions.IncidentWrite))
                : base.For(agency, role);
    }

    private static async Task<bool> Authorize(
        ClaimsPrincipal user, string policy, IAgencyRolePermissions? roles = null, Guid agencyId = default)
    {
        await using var provider = PagePolicies(agencyId, roles);
        return await Authorize(provider, user, policy);
    }

    private static ServiceProvider PagePolicies(Guid agencyId, IAgencyRolePermissions? roles = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddPagePolicies(roles, agencyId);
        return services.BuildServiceProvider();
    }

    private static async Task<bool> Authorize(ServiceProvider provider, ClaimsPrincipal user, string policy)
    {
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(user, policy)).Succeeded;
    }
}
