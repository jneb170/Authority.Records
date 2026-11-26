using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Authorization;

/// <summary>Why a signed-in user was refused a page.</summary>
public enum PageRefusalKind
{
    /// <summary>Their role lacks a permission the page needs, in a module they can otherwise use: the role message.</summary>
    Role,

    /// <summary>They cannot read the page's record type at all (their role lacks its read permission): a plain not-found page.</summary>
    NotFound,

    /// <summary>The agency switched the page's module off, or a module it depends on: "{Module} is switched off for this agency".</summary>
    ModuleSwitchedOff,
}

/// <summary>
/// The answer to a signed-in user refused a page (roadmap 1.3). A page of a module the agency switched off (or one
/// whose module depends on a switched-off one, as cases depends on incidents) says so plainly, never that the user's
/// role lacks access. A page of a record type the user cannot read at all reads as not found, as a record they cannot
/// see does, and does not confirm the area exists for them. Anything else keeps the role message.
/// </summary>
/// <param name="Module">The page's module, for <see cref="PageRefusalKind.ModuleSwitchedOff"/>.</param>
/// <param name="SwitchedOff">The module the agency switched off: <see cref="Module"/> itself or a module it depends on.</param>
public sealed record PageRefusal(PageRefusalKind Kind, ModuleInfo? Module = null, ModuleInfo? SwitchedOff = null)
{
    public static readonly PageRefusal Role = new(PageRefusalKind.Role);
    public static readonly PageRefusal NotFound = new(PageRefusalKind.NotFound);

    private static readonly HashSet<string> Known = new(Permissions.All, StringComparer.Ordinal);

    /// <summary>
    /// Decides the refusal of a page guarded by <paramref name="policies"/> (its <see cref="AuthorizeAttribute"/>
    /// policy names; a name of several permissions joined by <see cref="PermissionPolicyProvider.AnySeparator"/> is
    /// met by any one). Policies that are not permission names, and those the user meets, are ignored.
    /// </summary>
    /// <param name="holds">Whether the user holds a permission in the active agency.</param>
    /// <param name="isEnabled">Whether the agency uses a module: its own switch and every module it depends on are on.</param>
    /// <param name="isSwitchedOn">The agency's own switch for a module, ignoring what it depends on.</param>
    public static PageRefusal Decide(
        IEnumerable<string?> policies, Func<string, bool> holds, Func<string, bool> isEnabled, Func<string, bool> isSwitchedOn)
    {
        var refused = policies
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Split(PermissionPolicyProvider.AnySeparator, StringSplitOptions.TrimEntries))
            .Where(permissions => permissions.All(Known.Contains) && !permissions.Any(holds))
            .ToList();

        // A policy nobody in the agency can meet, because every module it names is off, is the agency's choice.
        var off = refused
            .Select(permissions => permissions.Select(ModuleCatalog.ForPermission).ToList())
            .Where(modules => modules.Count > 0 && modules.All(m => m is { Switchable: true } && !isEnabled(m.Key)))
            .Select(modules => modules[0]!)
            .ToList();
        if (off.Count > 0)
        {
            // A page guarded by its module and by one that module depends on (a case page: case.read and incident.read)
            // is the dependant's page, whatever order its attributes are read in: "Cases is switched off ... It needs Incidents".
            var module = off.FirstOrDefault(m => ModuleCatalog.DependenciesOf(m.Key).Any(d => off.Any(o => o.Key == d))) ?? off[0];
            var cause = isSwitchedOn(module.Key)
                ? ModuleCatalog.DependenciesOf(module.Key).Select(ModuleCatalog.Find).FirstOrDefault(d => d is not null && !isSwitchedOn(d.Key))
                : null;
            return new PageRefusal(PageRefusalKind.ModuleSwitchedOff, module, cause ?? module);
        }

        // A page of a record type the user cannot read at all: as if it were not there.
        foreach (var permissions in refused)
        {
            var module = permissions.Select(ModuleCatalog.ForPermission).FirstOrDefault(m => m is { Switchable: true });
            if (module is not null && ReadPermissionOf(module) is { } read && !holds(read))
                return NotFound;
        }

        return Role;
    }

    /// <summary>The read permission of a module's record type (<c>citation.read</c>), or null when it has none.</summary>
    public static string? ReadPermissionOf(ModuleInfo module) =>
        module.Areas.Select(area => $"{area}.read").FirstOrDefault(Known.Contains);

    /// <summary>The policy names of a page's <see cref="AuthorizeAttribute"/>s, its own and those it inherits.</summary>
    public static IReadOnlyList<string?> PoliciesOf(Type pageType) =>
        pageType.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Select(a => a.Policy).ToList();
}

/// <summary>
/// Decides a <see cref="PageRefusal"/> for the signed-in user in their active agency, with the same answers the page
/// policies get (<see cref="ICurrentUserContext.HasPermission"/>, <see cref="IAgencyModules"/>). Scoped: in a circuit
/// it sees the circuit's active agency; on a plain HTTP request, the user's primary agency, as the page policy does.
/// </summary>
public sealed class PageRefusalExplainer(
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    ITenantProvider tenant,
    IActiveAgencyContext? activeAgency = null)
{
    public async Task<PageRefusal> ExplainAsync(IEnumerable<string?> policies)
    {
        await EnsureActiveAgencyLoadedAsync();
        var agencyId = AgencyId();
        return PageRefusal.Decide(
            policies,
            currentUser.HasPermission,
            key => modules.IsEnabled(agencyId, key),
            key => modules.IsSwitchedOn(agencyId, key));
    }

    /// <summary>The page <paramref name="pageType"/>'s refusal.</summary>
    public Task<PageRefusal> ExplainAsync(Type pageType) => ExplainAsync(PageRefusal.PoliciesOf(pageType));

    /// <summary>The agency a refusal is decided in now (<see cref="Guid.Empty"/> for none), so a caller can tell when it changes.</summary>
    public Guid ActiveAgencyId => AgencyId();

    /// <summary>
    /// True when <paramref name="moduleKey"/> names a module the active agency does not use, so a page may say it is
    /// switched off. A key from a link is checked here before it is shown, so a made-up link cannot claim it.
    /// </summary>
    public async Task<ModuleInfo?> SwitchedOffModuleAsync(string? moduleKey)
    {
        if (ModuleCatalog.Find(moduleKey) is not { Switchable: true } module)
            return null;
        await EnsureActiveAgencyLoadedAsync();
        var agencyId = AgencyId();
        return agencyId != Guid.Empty && !modules.IsEnabled(agencyId, module.Key) ? module : null;
    }

    /// <summary>The module the agency switched off that keeps <paramref name="module"/> off: itself, or one it depends on.</summary>
    public ModuleInfo CauseOf(ModuleInfo module)
    {
        var agencyId = AgencyId();
        return modules.IsSwitchedOn(agencyId, module.Key)
            ? ModuleCatalog.DependenciesOf(module.Key).Select(ModuleCatalog.Find)
                .FirstOrDefault(d => d is not null && !modules.IsSwitchedOn(agencyId, d.Key)) ?? module
            : module;
    }

    private async Task EnsureActiveAgencyLoadedAsync()
    {
        if (activeAgency is null || activeAgency.HasLoaded)
            return;

        try
        {
            await activeAgency.EnsureLoadedAsync();
        }
        catch (InvalidOperationException)
        {
            // A plain HTTP request has no authentication state for the circuit yet: the primary agency applies.
        }
    }

    // A user with no agency claim (Super) has no agency: no module is switched off for them.
    private Guid AgencyId()
    {
        try
        {
            return tenant.GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }
}
