using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, migration step 2: moving every request from a role list to a permission kept access exactly as
/// it was. <c>RequestRolesBaseline.tsv</c> records, for each request, the roles its <c>[RequiresRole]</c>
/// admitted before the change; the request's permission must resolve, through <see cref="RolePermissions"/>,
/// to the same roles. Changing who may send a request is then a visible edit to this file, not a side effect.
/// The third column is the module the request's permission belongs to (<see cref="ModuleCatalog"/>, roadmap 1.3):
/// switching that module off refuses the request for everyone in the agency, so moving a request to another module
/// is a visible edit too. <c>-</c> marks a jurisdiction-level request outside every module. From 1.3 PR 5 a role that
/// holds the permission by default at a scope narrower than agency is named with it (<c>Officer@own</c>), as the default role
/// set (PR 6) holds it.
/// </summary>
public sealed class RequestPermissionBaselineTests
{
    private static readonly IReadOnlyDictionary<string, string[]> Lines =
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Authorization", "RequestRolesBaseline.tsv"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => p, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> Baseline =
        Lines.ToDictionary(l => l.Key, l => l.Value[1], StringComparer.Ordinal);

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
        // A role that holds the permission at a narrower scope than agency by default is named with it: Officer@own (PR 5).
        var roles = string.Join(",", RolePermissions.RolesWith(permission!).Order(StringComparer.Ordinal)
            .Select(role => RolePermissions.ScopeFor(role, permission!) is var scope && scope != PermissionScope.Agency
                ? $"{role}@{PermissionScopes.NameOf(scope)}"
                : role));
        Assert.Equal(Baseline[requestName], roles);
    }

    [Theory]
    [MemberData(nameof(BaselineRequests))]
    public void A_request_belongs_to_the_same_module_as_before(string requestName)
    {
        var request = typeof(DependencyInjection).Assembly.GetType(requestName);
        Assert.True(request is not null, $"{requestName} is in the baseline but no longer exists; remove its line.");

        var permission = CommandAuthorizationCoverageTests.PermissionOf(request!)!;
        var line = Lines[requestName];
        Assert.True(line.Length == 3, $"{requestName}: give the module (or -) as the third column.");
        Assert.Equal(line[2], ModuleCatalog.ForPermission(permission)?.Key ?? "-");
    }

    [Fact]
    public void A_new_request_is_added_to_the_baseline()
    {
        // One that asks for no permission is on the closed list of CommandAuthorizationCoverageTests instead.
        var missing = CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => !CommandAuthorizationCoverageTests.IsOwnAccount(t) && !CommandAuthorizationCoverageTests.IsForSystems(t))
            .Select(t => t.FullName!)
            .Where(n => !Baseline.ContainsKey(n))
            .ToList();
        Assert.True(missing.Count == 0,
            "Add these requests to Authorization/RequestRolesBaseline.tsv with the roles their permission admits and its module: " +
            string.Join(", ", missing));
    }
}
