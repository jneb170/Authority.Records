using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, migration step 2: moving every request from a role list to a permission kept access exactly as
/// it was. <c>RequestRolesBaseline.tsv</c> records, for each request, the roles its <c>[RequiresRole]</c>
/// admitted before the change; the request's permission must resolve, through <see cref="RolePermissions"/>,
/// to the same roles. Changing who may send a request is then a visible edit to this file, not a side effect.
/// </summary>
public sealed class RequestPermissionBaselineTests
{
    private static readonly IReadOnlyDictionary<string, string> Baseline =
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Authorization", "RequestRolesBaseline.tsv"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    public static TheoryData<string> BaselineRequests()
    {
        var data = new TheoryData<string>();
        foreach (var name in Baseline.Keys)
            data.Add(name);
        return data;
    }

    [Fact]
    public void The_baseline_covers_every_request_that_existed()
    {
        Assert.True(Baseline.Count >= 246);
    }

    [Theory]
    [MemberData(nameof(BaselineRequests))]
    public void A_request_admits_the_same_roles_as_before(string requestName)
    {
        var request = typeof(DependencyInjection).Assembly.GetType(requestName);
        Assert.True(request is not null, $"{requestName} is in the baseline but no longer exists; remove its line.");

        var permission = CommandAuthorizationCoverageTests.PermissionOf(request!);
        Assert.NotNull(permission);
        var roles = string.Join(",", RolePermissions.RolesWith(permission!).Order(StringComparer.Ordinal));
        Assert.Equal(Baseline[requestName], roles);
    }

    [Fact]
    public void A_new_request_is_added_to_the_baseline()
    {
        var missing = CommandAuthorizationCoverageTests.RequestTypes()
            .Select(t => t.FullName!)
            .Where(n => !Baseline.ContainsKey(n))
            .ToList();
        Assert.True(missing.Count == 0,
            "Add these requests to Authorization/RequestRolesBaseline.tsv with the roles their permission admits: " +
            string.Join(", ", missing));
    }
}
