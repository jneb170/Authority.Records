using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Endpoints;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, migration step 2, for pages: moving every page from a role list or role policy to a permission
/// kept the roles each page admits exactly as they were. <c>PageRolesBaseline.tsv</c> was generated on master
/// before the change, by evaluating each page's <see cref="AuthorizeAttribute"/>s for a user in each role, and
/// this test evaluates them the same way now. Changing who may open a page is then a visible edit to this file.
/// </summary>
public sealed class PagePermissionBaselineTests
{
    private static readonly IReadOnlyDictionary<string, string> Baseline = Read("PageRolesBaseline.tsv");

    /// <summary>
    /// The removed pages' rows, moved unchanged from <c>PageRolesBaseline.tsv</c> (classic retirement A1, the home page's in
    /// A1b): who may follow a classic address's redirect is who could open the page (<see cref="ClassicRedirects"/>).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> RedirectBaseline = Read("ClassicRedirectRolesBaseline.tsv");

    [Fact]
    public async Task Every_page_admits_the_same_roles_as_the_baseline()
    {
        var problems = Compare(await CurrentPageRoles(), Baseline);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task Every_classic_redirect_admits_the_roles_its_page_did()
    {
        var current = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await using (var scope = PolicyScope.Start())
        {
            // What the endpoint is mapped with: the page's policies, or a signed-in user for the home, which named none.
            foreach (var row in ClassicRedirects.Rows)
                current[row.Route] = await scope.RolesAdmittedAsync(ClassicRedirects.AuthorizeDataOf(row));
        }

        var problems = Compare(current, RedirectBaseline);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static List<string> Compare(IReadOnlyDictionary<string, string> current, IReadOnlyDictionary<string, string> baseline)
    {
        var problems = new List<string>();
        foreach (var (page, roles) in current)
        {
            if (!baseline.TryGetValue(page, out var expected))
                problems.Add($"{page} is not in the baseline; add \"{page}\t{roles}\".");
            else if (expected != roles)
                problems.Add($"{page} admits {roles}; the baseline says {expected}.");
        }
        foreach (var page in baseline.Keys.Except(current.Keys))
            problems.Add($"{page} is in the baseline but no longer exists; remove its line.");
        return problems;
    }

    private static IReadOnlyDictionary<string, string> Read(string file) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Authorization", file))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    /// <summary>
    /// Each routable component (by route) and Razor Page model (by type) with the roles its authorization
    /// attributes admit, as a sorted comma-separated list; "(anonymous)" for pages that allow anonymous users.
    /// </summary>
    internal static async Task<SortedDictionary<string, string>> CurrentPageRoles()
    {
        await using var scope = PolicyScope.Start();

        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in typeof(Modules.Records.UI.Shared.NavMenu).Assembly.GetTypes())
        {
            var keys = type.GetCustomAttributes<RouteAttribute>().Select(r => r.Template).ToList();
            if (typeof(PageModel).IsAssignableFrom(type) && !type.IsAbstract)
                keys.Add(type.FullName!);
            if (keys.Count == 0)
                continue;

            var roles = type.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
                ? "(anonymous)"
                : await scope.RolesAdmittedAsync(type.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList());

            foreach (var key in keys)
                result[key] = roles;
        }

        return result;
    }

    /// <summary>The page policies as the host registers them, evaluated for a user of each role.</summary>
    private sealed class PolicyScope(ServiceProvider provider) : IAsyncDisposable
    {
        private readonly IAuthorizationPolicyProvider _policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        private readonly IAuthorizationService _authorization = provider.GetRequiredService<IAuthorizationService>();

        public static PolicyScope Start()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddPagePolicies();
            return new PolicyScope(services.BuildServiceProvider());
        }

        /// <summary>The roles <paramref name="attributes"/> admit together, as a sorted comma-separated list; "(none)" for none.</summary>
        public async Task<string> RolesAdmittedAsync(IReadOnlyList<AuthorizeAttribute> attributes)
        {
            var policy = attributes.Count == 0 ? null : await AuthorizationPolicy.CombineAsync(_policies, attributes);
            var admitted = new List<string>();
            foreach (var role in RoleNames.All.Order(StringComparer.Ordinal))
            {
                var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
                if (policy is null || (await _authorization.AuthorizeAsync(user, null, policy)).Succeeded)
                    admitted.Add(role);
            }
            return admitted.Count == 0 ? "(none)" : string.Join(",", admitted);
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }
}
