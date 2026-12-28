using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// What a change to the agency's structure opens that must be confirmed (roadmap 1.3R, R10): a module switched on, a module's
/// unit limit widened or lifted, a unit moved or a person assigned where a limited module is used, and unit and division scope
/// made agency-wide again. A limit opened by the structure is as much a grant as a role edit
/// (<see cref="RestrictedAccessConfirmation"/>, which refuses and names what is answered here).
/// </summary>
/// <remarks>
/// Each answer lists permissions, in order, and is empty when the change gives nobody anything. A permission counts only while
/// a role of the agency holds it, whoever holds the role now: a role given afterwards must not open what nobody confirmed. A
/// retired role counts for what it keeps: reinstating one nobody holds asks nothing (R5).
/// </remarks>
internal static class StructureConfirmation
{
    /// <summary>One module as the agency has it: on or off, and the units it is limited to (null when it is not).</summary>
    internal sealed record ModuleChoice(bool IsOn, IReadOnlySet<Guid>? LimitedTo);

    /// <summary>
    /// What changing <paramref name="moduleKey"/> from <paramref name="before"/> to <paramref name="after"/> opens: of that module
    /// and of every module that needs it (they are off while it is, and share its limit), the permissions somebody would hold
    /// who does not now, when they are restricted access or the module is limited to units before the change or after it.
    /// </summary>
    /// <param name="placeOf">A unit and every unit above it.</param>
    public static IReadOnlyList<string> ForModule(
        IAgencyRolePermissions roles, IAgencyModules modules, Guid agencyId, string moduleKey,
        ModuleChoice before, ModuleChoice after, Func<Guid, IReadOnlySet<Guid>> placeOf)
        => ForModule(roles, modules, agencyId, moduleKey, before, after, placeOf, asIfOn: false);

    /// <summary>
    /// What changing the units <paramref name="moduleKey"/> is limited to opens, as if it and the modules beside it were
    /// switched on: a limit lifted while the module is off leaves nothing to ask about when it is switched on again.
    /// </summary>
    /// <param name="placeOf">A unit and every unit above it.</param>
    public static IReadOnlyList<string> ForLimit(
        IAgencyRolePermissions roles, IAgencyModules modules, Guid agencyId, string moduleKey,
        IReadOnlySet<Guid>? before, IReadOnlySet<Guid>? after, Func<Guid, IReadOnlySet<Guid>> placeOf)
        => ForModule(roles, modules, agencyId, moduleKey, new(true, before), new(true, after), placeOf, asIfOn: true);

    private static IReadOnlyList<string> ForModule(
        IAgencyRolePermissions roles, IAgencyModules modules, Guid agencyId, string moduleKey,
        ModuleChoice before, ModuleChoice after, Func<Guid, IReadOnlySet<Guid>> placeOf, bool asIfOn)
    {
        var opened = new List<string>();
        foreach (var key in ModuleCatalog.DependantsOf(moduleKey).Prepend(moduleKey))
        {
            var was = ReachOf(key, before);
            var now = ReachOf(key, after);
            if (!Widens(was, now, placeOf))
                continue;
            var limited = was.Limits.Count > 0 || now.Limits.Count > 0;
            opened.AddRange(HeldOf(roles, agencyId, key).Where(p => limited || RolePermissions.RestrictedAccess.Contains(p)));
        }
        return Ordered(opened);

        // The module and every module it needs: all on, and the limits that apply to it.
        Reach ReachOf(string key, ModuleChoice changed)
        {
            var chain = ModuleCatalog.DependenciesOf(key).Prepend(key)
                .Select(k => k == moduleKey ? changed : new ModuleChoice(asIfOn || modules.IsSwitchedOn(agencyId, k), modules.LimitedTo(agencyId, k)))
                .ToList();
            return new Reach(chain.All(c => c.IsOn), chain.Select(c => c.LimitedTo).OfType<IReadOnlySet<Guid>>().ToList());
        }
    }

    /// <summary>
    /// What coming under the units <paramref name="place"/> opens to somebody already under <paramref name="already"/>: every
    /// permission of a module in use whose limit, or that of a module it needs, names a unit of the first and none of the second.
    /// For a unit moved, the units newly above it, against itself and those above it before; for a person assigned, the
    /// unit and those above it, against where else they are on the day.
    /// </summary>
    /// <param name="maybeElsewhere">
    /// Whether they may be under other units too, as the people of a unit moved may. A module and one it needs may be limited to
    /// different units, and only somebody under both uses it: of a person whose units are known, what brings the second opens it.
    /// </param>
    public static IReadOnlyList<string> ForPlace(
        IAgencyRolePermissions roles, IAgencyModules modules, Guid agencyId, IReadOnlySet<Guid> place, IReadOnlySet<Guid> already,
        bool maybeElsewhere)
    {
        var opened = new List<string>();
        foreach (var module in ModuleCatalog.All.Where(m => modules.IsEnabled(agencyId, m.Key)))
        {
            var limits = LimitsOf(modules, agencyId, module.Key);
            if (limits.Any(l => l.Overlaps(place) && !l.Overlaps(already))
                && limits.All(l => l.Count > 0 && (maybeElsewhere || l.Overlaps(place) || l.Overlaps(already))))
                opened.AddRange(HeldOf(roles, agencyId, module.Key));
        }
        return Ordered(opened);
    }

    /// <summary>
    /// What moving <c>OrganizationScope</c> from <paramref name="from"/> to <paramref name="to"/> opens: back to the whole
    /// agency, every unit and division grant reaches all of it at once (1.3, D8), so each restricted permission, or one of a
    /// module limited to units, that a role holds at one of those scopes. Nothing for any other move, nor for a module
    /// that is off or limited to no unit: nobody uses it, and opening it asks.
    /// </summary>
    /// <param name="modules">The agency's modules; without them every module counts as in use and unlimited.</param>
    public static IReadOnlyList<string> ForScopeMove(
        IAgencyRolePermissions roles, IAgencyModules? modules, Guid agencyId, string? from, string? to)
    {
        if (from != OrganizationScopes.Units || to == OrganizationScopes.Units)
            return [];
        return Ordered(GrantsOf(roles, agencyId)
            .Where(g => g.Value is PermissionScope.Unit or PermissionScope.Division)
            .Select(g => g.Key)
            .Where(p => ModuleCatalog.ForPermission(p) is not { } module || modules is null
                || (modules.IsEnabled(agencyId, module.Key) && LimitsOf(modules, agencyId, module.Key).All(l => l.Count > 0)))
            .Where(p => RolePermissions.RestrictedAccess.Contains(p) || (modules is not null && IsLimited(modules, agencyId, p))));
    }

    /// <summary>Whether the module of <paramref name="permission"/>, or one it needs, is limited to units in the agency.</summary>
    public static bool IsLimited(IAgencyModules modules, Guid agencyId, string permission)
        => ModuleCatalog.ForPermission(permission) is { } module && LimitsOf(modules, agencyId, module.Key).Count > 0;

    /// <summary>Each of the agency's units with itself and every unit above it, for <see cref="ForModule"/>.</summary>
    public static async Task<Func<Guid, IReadOnlySet<Guid>>> PlacesAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId).ToListAsync(cancellationToken);
        var places = units.ToDictionary(u => u.Id, u => (IReadOnlySet<Guid>)u.AncestorsAndSelf().ToHashSet());
        return id => places.TryGetValue(id, out var place) ? place : new HashSet<Guid> { id };
    }

    /// <summary>Who a module reaches: nobody while it is off; else whoever is under a unit of every limit.</summary>
    private sealed record Reach(bool IsOn, IReadOnlyList<IReadOnlySet<Guid>> Limits)
    {
        public bool IsNobody => !IsOn || Limits.Any(l => l.Count == 0);
    }

    // Somebody could be placed where the module reaches them now and did not: unless each limit there was still holds
    // everyone one of the limits there are now lets in, that is, unless every unit of that one is under a unit of the old.
    private static bool Widens(Reach was, Reach now, Func<Guid, IReadOnlySet<Guid>> placeOf)
        => !now.IsNobody
           && (was.IsNobody || !was.Limits.All(old => now.Limits.Any(l => l.All(unit => old.Overlaps(placeOf(unit))))));

    private static List<IReadOnlySet<Guid>> LimitsOf(IAgencyModules modules, Guid agencyId, string moduleKey)
        => ModuleCatalog.DependenciesOf(moduleKey).Prepend(moduleKey)
            .Select(k => modules.LimitedTo(agencyId, k)).OfType<IReadOnlySet<Guid>>().ToList();

    private static IEnumerable<string> HeldOf(IAgencyRolePermissions roles, Guid agencyId, string moduleKey)
        => GrantsOf(roles, agencyId).Select(g => g.Key).Where(p => ModuleCatalog.ForPermission(p)?.Key == moduleKey);

    // What every role of the agency holds, and a retired one keeps.
    private static IEnumerable<KeyValuePair<string, PermissionScope>> GrantsOf(IAgencyRolePermissions roles, Guid agencyId)
        => roles.ActiveRoles(agencyId).Concat(roles.RetiredRoles(agencyId)).SelectMany(role => roles.KeptGrantsFor(agencyId, role));

    private static IReadOnlyList<string> Ordered(IEnumerable<string> permissions)
        => permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
}
