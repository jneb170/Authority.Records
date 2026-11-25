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

        Assert.Equal(RolePermissions.For(role).Contains(permission), result);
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
    public async Task Dispatcher_reads_but_does_not_write()
    {
        Assert.True(await Authorize(User(RoleNames.Dispatcher), Permissions.IncidentRead));
        Assert.False(await Authorize(User(RoleNames.Dispatcher), Permissions.IncidentWrite));
    }

    private static ClaimsPrincipal User(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));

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
        var services = new ServiceCollection().AddLogging();
        services.AddPagePolicies(roles, agencyId);
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(user, policy)).Succeeded;
    }
}
