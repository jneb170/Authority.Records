using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// The page policies must admit the same roles as the request guards' <see cref="RoleGroups"/>,
/// so a policy-guarded page never lets in a user whose commands the server then refuses.
/// </summary>
public sealed class RecordsAuthorizationPoliciesTests
{
    public static TheoryData<string, string, bool> Cases()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var role in RoleNames.All)
        {
            data.Add(RecordsAuthorizationPolicies.RecordsWrite, role, InGroup(RoleGroups.RecordWriters, role));
            data.Add(RecordsAuthorizationPolicies.RecordsRead, role, InGroup(RoleGroups.AgencyStaff, role));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Policy_AdmitsExactlyItsRoleGroup(string policy, string role, bool expected)
    {
        var services = new ServiceCollection().AddLogging();
        RecordsAuthorizationPolicies.RegisterPolicies(services);
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));

        var result = await authorization.AuthorizeAsync(user, policy);

        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public async Task RecordsWrite_RefusesDispatcher()
    {
        var services = new ServiceCollection().AddLogging();
        RecordsAuthorizationPolicies.RegisterPolicies(services);
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var dispatcher = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, RoleNames.Dispatcher)], "test"));

        Assert.False((await authorization.AuthorizeAsync(dispatcher, RecordsAuthorizationPolicies.RecordsWrite)).Succeeded);
    }

    private static bool InGroup(string roleGroup, string role) =>
        roleGroup.Split(',', StringSplitOptions.TrimEntries).Contains(role);
}
