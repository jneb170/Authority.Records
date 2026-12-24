using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Endpoints;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// Guards against sidebar links that lead straight to "access denied" (issue #97): every role that can see a
/// <c>NavLink</c> (through its enclosing <c>AuthorizeView Policy="…"</c> blocks) must be allowed by the
/// target page's <see cref="AuthorizeAttribute"/> policy. Policies are permission names (roadmap 1.3), turned
/// into roles with <see cref="RolePermissions"/>. A plain link to a React screen that replaced a classic page (classic
/// retirement A1) is held to that page's policies, which its classic address keeps (<see cref="ClassicRedirects"/>).
/// </summary>
public sealed partial class NavMenuAuthorizationTests
{
    [Fact]
    public void EveryNavLink_IsReachable_ByEveryRoleThatCanSeeIt()
    {
        var links = ParseNavLinks(File.ReadAllText(FindNavMenuPath()));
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
        var links = ParseNavLinks(File.ReadAllText(FindNavMenuPath()));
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
    /// Returns each NavLink href with the roles allowed to see it (intersection of nested AuthorizeViews;
    /// null when not inside any role-restricted AuthorizeView).
    /// </summary>
    private static List<(string Href, HashSet<string>? Roles)> ParseNavLinks(string razor)
    {
        var result = new List<(string, HashSet<string>?)>();
        var stack = new Stack<HashSet<string>?>();

        foreach (Match m in TokenRegex().Matches(razor))
        {
            if (m.Groups["close"].Success)
            {
                if (stack.Count > 0) stack.Pop();
                continue;
            }

            if (m.Groups["open"].Success)
            {
                var roles = m.Groups["policy"].Success
                    ? RolesFor(ResolvePolicy(m.Groups["policy"].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : null;
                var parent = stack.Count > 0 ? stack.Peek() : null;
                stack.Push(Intersect(parent, roles));
                continue;
            }

            if (m.Groups["href"].Success)
                result.Add((m.Groups["href"].Value, stack.Count > 0 ? stack.Peek() : null));
            // A plain link to the React app counts when it is a removed page's screen or one of Super's own; the footer's "/app/" is no page's.
            if (m.Groups["app"].Success && (RedirectTargets().ContainsKey(m.Groups["app"].Value) || SupersScreens.Contains(m.Groups["app"].Value)))
                result.Add((m.Groups["app"].Value, stack.Count > 0 ? stack.Peek() : null));
        }

        return result;
    }

    /// <summary>
    /// Turns a <c>Policy</c> attribute value into its policy name: <c>@Permissions.X</c> is read from that constant,
    /// and <c>@Name</c> from the NavMenu's own static field (a section's any-of policy).
    /// </summary>
    private static string ResolvePolicy(string value)
    {
        Assert.True(value.StartsWith('@'), $"Unsupported Policy expression '{value}' in NavMenu.razor.");
        var parts = value[1..].Trim('(', ')').Split('.');
        if (parts is [nameof(Permissions), var name])
        {
            var constant = typeof(Permissions).GetField(name, BindingFlags.Public | BindingFlags.Static);
            Assert.True(constant is { IsLiteral: true }, $"Unsupported Policy expression '{value}' in NavMenu.razor.");
            return (string)constant!.GetRawConstantValue()!;
        }

        var field = parts.Length == 1
            ? typeof(Modules.Records.UI.Shared.NavMenu).GetField(parts[0], BindingFlags.NonPublic | BindingFlags.Static)
            : null;
        Assert.True(field is not null, $"Unsupported Policy expression '{value}' in NavMenu.razor.");
        return (string)field!.GetValue(null)!;
    }

    /// <summary>The roles a permission policy admits: holders of any permission it names.</summary>
    private static IEnumerable<string> RolesFor(string policy) =>
        policy.Split(Modules.Records.UI.Authorization.PermissionPolicyProvider.AnySeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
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
        foreach (var type in typeof(Modules.Records.UI.Shared.NavMenu).Assembly.GetTypes())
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
        var hrefs = ParseNavLinks(File.ReadAllText(FindNavMenuPath())).Select(l => l.Href).ToList();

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
        var links = ParseNavLinks(File.ReadAllText(FindNavMenuPath()));
        foreach (var screen in SupersScreens)
            Assert.Equal([RoleNames.Super], Assert.Single(links, l => l.Href == screen).Roles!);
    }

    [Fact]
    public void The_home_link_opens_the_React_home_and_only_for_readers_of_records()
    {
        // Classic retirement A1b: the classic home went with its page, so its link is a plain link to the React home, which
        // shows the home page to records.read (and sends any other role to the first screen it can read). The link stays
        // where the classic home's was, inside the records.read view, and no NavLink points at the site's root (the brand
        // is a plain link to it on purpose: the root decides, a Super user's to the Super pages).
        var razor = File.ReadAllText(FindNavMenuPath());

        Assert.Matches(HomeLinkRegex(), razor);
        Assert.DoesNotContain(ParseNavLinks(razor), l => l.Href is "" or "/");
    }

    private static string FindNavMenuPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Modules.Records.UI", "Shared", "NavMenu.razor");
    }

    [GeneratedRegex("""(?<close></AuthorizeView>)|(?<open><AuthorizeView\b(?:[^>]*?\bPolicy="(?<policy>[^"]*)")?[^>]*>)|<NavLink\b[^>]*?\bhref="(?<href>[^"]*)"|<a\b[^>]*?\bhref="(?<app>/app/[^"]*)""", RegexOptions.Singleline)]
    private static partial Regex TokenRegex();

    [GeneratedRegex("""<AuthorizeView Policy="@Permissions\.RecordsRead"[^>]*>\s*<a href="/app/"[^>]*\btitle="Home"[^>]*>""", RegexOptions.Singleline)]
    private static partial Regex HomeLinkRegex();
}
