using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Shared;
using System.Reflection;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// Guards against sidebar links that lead straight to "access denied" (issue #97): every role that can see a
/// menu entry (<see cref="HostMenu"/>, the React app's own menu) must be allowed by the target page's <see cref="AuthorizeAttribute"/> policy. Policies are permission names (roadmap 1.3), turned
/// into roles with <see cref="RolePermissions"/>. A plain link to a React screen that replaced a classic page (classic
/// retirement A1) is held to that page's policies, which its classic address keeps (<see cref="ClassicRedirects"/>).
/// </summary>
public sealed class NavMenuAuthorizationTests
{
    [Fact]
    public void EveryNavLink_IsReachable_ByEveryRoleThatCanSeeIt()
    {
        var links = MenuLinks();
        Assert.NotEmpty(links);

        var routes = DiscoverPageRoles();
        var problems = new List<string>();

        foreach (var (href, visibleTo) in links)
        {
            var route = "/" + href.TrimStart('/');
            if (!routes.TryGetValue(route, out var pageRoles))
            {
                problems.Add($"NavLink '{href}' has no matching @page route.");
                continue;
            }

            // Null = page has no role restriction (any authenticated user).
            if (pageRoles is null || visibleTo is null)
            {
                if (pageRoles is not null && visibleTo is null)
                    problems.Add($"NavLink '{href}' is visible to everyone but the page requires {string.Join(",", pageRoles)}.");
                continue;
            }

            var denied = visibleTo.Except(pageRoles, StringComparer.OrdinalIgnoreCase).ToList();
            if (denied.Count > 0)
                problems.Add($"NavLink '{href}' is shown to {string.Join(",", denied)} but the page only allows {string.Join(",", pageRoles)}.");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void EveryRoleAPageAdmits_SeesItsNavLink()
    {
        var links = MenuLinks();
        var routes = DiscoverPageRoles();
        var problems = new List<string>();

        foreach (var (href, visibleTo) in links)
        {
            var route = "/" + href.TrimStart('/');
            // Pages that do not narrow (null) are checked by the test above; a link hidden from no one is fine.
            if (!routes.TryGetValue(route, out var pageRoles) || pageRoles is null || visibleTo is null)
                continue;

            var hidden = pageRoles.Except(visibleTo, StringComparer.OrdinalIgnoreCase).ToList();
            if (hidden.Count > 0)
                problems.Add($"NavLink '{href}' is hidden from {string.Join(",", hidden)}, who can open the page.");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Each entry of the menu that a page's own policies can be asked about, with the roles that see it (null when everybody
    /// does): the host's own pages, a removed page's React screen and Super's own screens. The rest are held to their routes'
    /// permissions by the React app's tests.
    /// </summary>
    private static List<(string Href, HashSet<string>? Roles)> MenuLinks() =>
        HostMenu.Sections.SelectMany(s => s.Entries)
            .Where(e => !e.IsAppScreen || RedirectTargets().ContainsKey(e.Address) || SupersScreens.Contains(e.Address))
            .Select(e => (e.Address, e.Everyone
                ? null
                : Intersect(RolesHolding(e.AnyOf), e.AndAnyOf is null ? null : RolesHolding(e.AndAnyOf))))
            .ToList();

    private static HashSet<string> RolesHolding(IReadOnlyList<string> anyOf) =>
        RolesFor(PermissionPolicyProvider.AnyOf([.. anyOf])).ToHashSet(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Every_entry_names_permissions_that_exist_and_an_address_of_its_own()
    {
        var entries = HostMenu.Sections.SelectMany(s => s.Entries).ToList();

        Assert.All(entries, e => Assert.NotEqual(e.Everyone, e.AnyOf.Count > 0));
        Assert.Empty(entries.SelectMany(e => e.AnyOf.Concat(e.AndAnyOf ?? [])).Except(Permissions.All));
        Assert.Equal(entries.Count, entries.Select(e => e.Address).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>
    /// The public features page says how many entries each role's menu has. A new entry or a changed default role makes that untrue:
    /// correct <c>web/src/features/features-page/FeaturesScreen.tsx</c> with the number here, and retake its pictures of Home.
    /// </summary>
    [Theory]
    [InlineData(RoleNames.Officer, 22)]
    [InlineData(RoleNames.Records, 28)]
    public void The_features_page_counts_each_role_s_menu_right(string role, int entries)
    {
        var held = RolePermissions.For(role);

        // An entry that waits for something the agency switches on (Records' check of approved reports) is not counted:
        // it is off by default, and in the demo.
        Assert.Equal(entries, HostMenu.Sections.SelectMany(s => s.Entries).Count(e => e.WhenOn is null &&
            (e.Everyone || (e.AnyOf.Any(held.Contains) && (e.AndAnyOf is null || e.AndAnyOf.Any(held.Contains))))));
    }

    /// <summary>
    /// The places each role's menu opens with (<c>web/src/layout/dailyWork.ts</c>): every role the product ships has a list, but
    /// Super, whose menu is a few entries, and each place on it is one the role may open by default, or the list promises what
    /// the menu then leaves out.
    /// </summary>
    [Fact]
    public void Each_role_s_daily_places_are_entries_it_may_open()
    {
        var entries = HostMenu.Sections.SelectMany(s => s.Entries).ToDictionary(e => e.Address);
        foreach (var role in RoleNames.All.Except([RoleNames.Super, RoleNames.CustodianOfRecords, RoleNames.RecordsManagementOfficer]))
        {
            var held = RolePermissions.For(role);
            var places = HostMenu.DailyPlaces([role], held);

            Assert.NotEmpty(places);
            Assert.All(places, p => Assert.True(
                entries[p].AnyOf.Any(held.Contains) && (entries[p].AndAnyOf is null || entries[p].AndAnyOf!.Any(held.Contains)), $"{role} may not open {p}."));
        }
        // The work of these two has no entry, and each is a standard role: it is not read as one the agency made.
        Assert.Empty(HostMenu.DailyPlaces([RoleNames.CustodianOfRecords], RolePermissions.For(RoleNames.Admin)));
        Assert.Empty(HostMenu.DailyPlaces([RoleNames.RecordsManagementOfficer], RolePermissions.For(RoleNames.Admin)));
    }

    [Fact]
    public void Every_page_the_host_serves_shows_in_the_menu()
    {
        // A page left out would be reached from nowhere. The two that are reached otherwise: the not-found page, and a
        // jurisdiction's administrators, from the list of jurisdictions.
        var pages = typeof(NavMenu).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Except(["/Error/404", "/super/jurisdictions/{JurisdictionId:guid}/admins"]);

        Assert.Equal(pages.Order(StringComparer.Ordinal), MenuLinks().Select(l => l.Href).Where(h => !h.StartsWith("/app/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    /// <summary>The roles a permission policy admits: holders of any permission it names.</summary>
    private static IEnumerable<string> RolesFor(string policy) =>
        policy.Split(PermissionPolicyProvider.AnySeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(RolePermissions.RolesWith)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string>? Intersect(HashSet<string>? a, HashSet<string>? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        return a.Intersect(b, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string[]?> DiscoverPageRoles()
    {
        var map = new Dictionary<string, string[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in typeof(NavMenu).Assembly.GetTypes())
        {
            var routes = type.GetCustomAttributes<RouteAttribute>().ToList();
            if (routes.Count == 0) continue;

            var roles = type.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Where(a => !string.IsNullOrWhiteSpace(a.Policy) || !string.IsNullOrWhiteSpace(a.Roles))
                .Select(a => !string.IsNullOrWhiteSpace(a.Policy)
                    ? RolesFor(a.Policy!).ToArray()
                    : a.Roles!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .ToList();

            // Multiple [Authorize] attributes must all be satisfied: intersect them.
            string[]? effective = roles.Count == 0
                ? null
                : roles.Aggregate((x, y) => x.Intersect(y, StringComparer.OrdinalIgnoreCase).ToArray());

            foreach (var route in routes)
                map[route.Template.TrimEnd('/') is "" ? "/" : route.Template.TrimEnd('/')] = effective;
        }

        foreach (var (target, roles) in RedirectTargets())
            map[target] = roles;
        foreach (var screen in SupersScreens)
            map[screen] = RolesFor(Permissions.SuperJurisdictions).ToArray();

        return map;
    }

    /// <summary>The React screens that never were a classic page, for Super alone: the notice for every agency (roadmap 1.6) and former administrators (3.11 PR 13c).</summary>
    private static readonly string[] SupersScreens = ["/app/installation-notice", "/app/former-administrators"];

    /// <summary>
    /// Each React screen a classic address redirects to without a choice, with the roles the address admits (the
    /// removed page's policies, all required; null for a page that asked only for a signed-in user, the location list).
    /// </summary>
    private static Dictionary<string, string[]?> RedirectTargets() =>
        ClassicRedirects.Rows
            .Where(r => r.TargetNeeds is null && !r.Target.Contains('{'))
            .ToDictionary(
                r => r.Target,
                r => r.Policies.Count == 0
                    ? null
                    : (string[]?)r.Policies.Select(p => RolesFor(p).ToArray()).Aggregate((x, y) => x.Intersect(y, StringComparer.OrdinalIgnoreCase).ToArray()),
                StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void The_record_lists_are_linked_at_their_React_screens()
    {
        var hrefs = MenuLinks().Select(l => l.Href).ToList();

        Assert.Contains("/app/incidents", hrefs);
        Assert.Contains("/app/arrests", hrefs);
        Assert.Contains("/app/citations", hrefs);
        Assert.Contains("/app/cases", hrefs);
        Assert.Contains("/app/locations", hrefs);
        Assert.DoesNotContain(hrefs, h => h.TrimStart('/') is "incidents" or "arrests" or "citations" or "cases" or "locations");
    }

    [Fact]
    public void Supers_own_React_screens_are_offered_to_Super_alone()
    {
        var links = MenuLinks();
        foreach (var screen in SupersScreens)
            Assert.Equal([RoleNames.Super], Assert.Single(links, l => l.Href == screen).Roles!);
    }

    [Fact]
    public void The_home_link_opens_the_React_home_and_only_for_readers_of_records()
    {
        var home = Assert.Single(HostMenu.Sections.SelectMany(s => s.Entries), e => e.Address == "/app/");

        Assert.Equal([Permissions.RecordsRead], home.AnyOf);
        Assert.DoesNotContain(HostMenu.Sections.SelectMany(s => s.Entries), e => e.Address is "" or "/");
    }
}
