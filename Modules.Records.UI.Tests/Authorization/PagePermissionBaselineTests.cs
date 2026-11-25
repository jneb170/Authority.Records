using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, migration step 2, for pages: moving every page from a role list or role policy to a permission
/// kept the roles each page admits exactly as they were. <c>PageRolesBaseline.tsv</c> was generated on master
/// before the change, by evaluating each page's <see cref="AuthorizeAttribute"/>s for a user in each role, and
/// this test evaluates them the same way now. Changing who may open a page is then a visible edit to this file.
/// </summary>
public sealed class PagePermissionBaselineTests
{
    private static readonly IReadOnlyDictionary<string, string> Baseline =
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Authorization", "PageRolesBaseline.tsv"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    [Fact]
    public async Task Every_page_admits_the_same_roles_as_the_baseline()
    {
        var current = await CurrentPageRoles();

        var problems = new List<string>();
        foreach (var (page, roles) in current)
        {
            if (!Baseline.TryGetValue(page, out var expected))
                problems.Add($"{page} is not in the baseline; add \"{page}\t{roles}\".");
            else if (expected != roles)
                problems.Add($"{page} admits {roles}; the baseline says {expected}.");
        }
        foreach (var page in Baseline.Keys.Except(current.Keys))
            problems.Add($"{page} is in the baseline but no longer exists; remove its line.");

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Each routable component (by route) and Razor Page model (by type) with the roles its authorization
    /// attributes admit, as a sorted comma-separated list; "(anonymous)" for pages that allow anonymous users.
    /// </summary>
    internal static async Task<SortedDictionary<string, string>> CurrentPageRoles()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        RecordsAuthorizationPolicies.RegisterPolicies(services);
        await using var provider = services.BuildServiceProvider();
        var policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = provider.GetRequiredService<IAuthorizationService>();

        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in typeof(Modules.Records.UI.Shared.NavMenu).Assembly.GetTypes())
        {
            var keys = type.GetCustomAttributes<RouteAttribute>().Select(r => r.Template).ToList();
            if (typeof(PageModel).IsAssignableFrom(type) && !type.IsAbstract)
                keys.Add(type.FullName!);
            if (keys.Count == 0)
                continue;

            string roles;
            if (type.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any())
            {
                roles = "(anonymous)";
            }
            else
            {
                var attributes = type.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
                var policy = attributes.Count == 0 ? null : await AuthorizationPolicy.CombineAsync(policies, attributes);
                var admitted = new List<string>();
                foreach (var role in RoleNames.All.Order(StringComparer.Ordinal))
                {
                    var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
                    if (policy is null || (await authorization.AuthorizeAsync(user, null, policy)).Succeeded)
                        admitted.Add(role);
                }
                roles = admitted.Count == 0 ? "(none)" : string.Join(",", admitted);
            }

            foreach (var key in keys)
                result[key] = roles;
        }

        return result;
    }
}
