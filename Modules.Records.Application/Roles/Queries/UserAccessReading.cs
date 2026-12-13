using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Queries;

/// <summary>One of a user's roles that gives a permission, and the scope it gives it at: <c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>.</summary>
public sealed record RoleSourceDto(string Role, string DisplayName, string Scope);

/// <summary>
/// Why a permission a user holds by role does not reach them today (roadmap 1.3, PR 7a): the codes the access reads answer
/// in <c>notInEffect</c>, in the order they are looked for.
/// </summary>
public static class NotInEffectReasons
{
    /// <summary>A permission it needs (D34, <see cref="PermissionCatalog.Requires"/>) is held by none of the user's roles.</summary>
    public const string RequirementMissing = "requirement-missing";

    /// <summary>Its module, or a module that module needs, is switched off for the agency.</summary>
    public const string ModuleSwitchedOff = "module-switched-off";

    /// <summary>Its module is limited to units, and the user is assigned today to none of them or a unit beneath one.</summary>
    public const string ModuleLimitedToUnits = "module-limited-to-units";

    /// <summary>Refused by the check for none of the reasons above (the agency's roles or modules changed while it was read).</summary>
    public const string Refused = "refused";
}

/// <summary>
/// How a user holds one agency permission in an agency (roadmap 1.3, PR 7a): the roles it comes from with their scopes, the
/// widest of them, and whether it reaches the user today. <see cref="InEffect"/> is the answer of the check every request and
/// page makes (<see cref="IAgencyRolePermissions.IsGranted(Guid, Guid, string, Func{string, bool})"/>), so this read cannot say
/// more or less than the server enforces; <see cref="NotInEffect"/> and <see cref="Note"/> only explain a refusal.
/// </summary>
internal sealed record HeldPermission(
    string Permission,
    IReadOnlyList<RoleSourceDto> FromRoles,
    PermissionScope Scope,
    bool InEffect,
    PermissionScope? EffectiveScope,
    string? NotInEffect,
    string? Note,
    IReadOnlyList<Guid> ThroughUnits);

/// <summary>
/// Works out what a user's roles give them in an agency, for the access reads (roadmap 1.3, PR 7a: the holders of a
/// permission and a user's effective access), through the code that decides access: the agency's roles
/// (<see cref="IAgencyRolePermissions"/>), its modules (<see cref="IAgencyModules"/>) and its structure
/// (<see cref="IUserOrganization"/>). Never through the signed-in user: the user read about is another person.
/// </summary>
internal sealed class UserAccessReading(IAgencyRolePermissions roles, IAgencyModules modules, IUserOrganization organization)
{
    private static readonly IReadOnlyDictionary<string, PermissionInfo> Catalogue =
        PermissionCatalog.AgencyPermissions.ToDictionary(p => p.Permission, StringComparer.Ordinal);

    /// <summary>The catalogue's entry for an agency permission: its area and description.</summary>
    public static PermissionInfo InfoOf(string permission)
        => Catalogue.TryGetValue(permission, out var info) ? info : new PermissionInfo(permission, ModuleCatalog.AreaOf(permission), "");

    /// <summary>True when the agency's <c>OrganizationScope</c> is <c>Units</c>, so unit and division scope stop at the user's units (D8).</summary>
    public bool ScopesByUnit(Guid agencyId) => organization.ScopesByUnit(agencyId);

    /// <summary>
    /// How <paramref name="userRoles"/> give <paramref name="permission"/> (an agency permission) to <paramref name="userId"/> in
    /// <paramref name="agencyId"/> today; null when none of the roles holds it there.
    /// </summary>
    public HeldPermission? Read(Guid agencyId, Guid userId, IReadOnlySet<string> userRoles, string permission)
    {
        var fromRoles = new List<RoleSourceDto>();
        PermissionScope? widest = null;
        foreach (var role in RoleNames.All.Where(userRoles.Contains))
        {
            if (!roles.GrantsFor(agencyId, role).TryGetValue(permission, out var scope))
                continue;
            fromRoles.Add(new RoleSourceDto(role, RoleNames.DisplayName(role), PermissionScopes.NameOf(scope)));
            if (widest is null || scope > widest)
                widest = scope;
        }
        if (widest is not { } held)
            return null;

        bool IsInRole(string role) => userRoles.Contains(role);
        var inEffect = roles.IsGranted(agencyId, userId, permission, IsInRole);
        var module = ModuleCatalog.ForPermission(permission);
        var limitedTo = module is null ? null : modules.LimitedTo(agencyId, module.Key);
        // The limited units that cover the user today: theirs, or one above a unit of theirs (IAgencyModules.Allows).
        var throughUnits = inEffect && limitedTo is not null
            ? organization.For(agencyId, userId).UnitsAndAncestors.Where(limitedTo.Contains).Order().ToList()
            : [];

        if (inEffect)
        {
            // As RecordAccess.Effective: unit and division reach the whole agency until it organises access by unit (D8).
            var effective = held is PermissionScope.Unit or PermissionScope.Division && !organization.ScopesByUnit(agencyId)
                ? PermissionScope.Agency
                : held;
            return new HeldPermission(permission, fromRoles, held, true, effective, null, null, throughUnits);
        }

        var (reason, note) = WhyNot(agencyId, userRoles, permission, module, limitedTo);
        return new HeldPermission(permission, fromRoles, held, false, null, reason, note, throughUnits);
    }

    private (string Reason, string Note) WhyNot(
        Guid agencyId, IReadOnlySet<string> userRoles, string permission, ModuleInfo? module, IReadOnlySet<Guid>? limitedTo)
    {
        var missing = PermissionCatalog.Requires(permission)
            .Where(required => !RoleNames.All.Any(role => userRoles.Contains(role) && roles.For(agencyId, role).Contains(required)))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (missing.Count > 0)
            return (NotInEffectReasons.RequirementMissing,
                $"It needs {string.Join(" and ", missing)}, which none of the user's roles holds.");

        if (module is not null && !modules.IsEnabled(agencyId, module.Key))
        {
            var off = modules.IsSwitchedOn(agencyId, module.Key)
                ? ModuleCatalog.DependenciesOf(module.Key).Select(ModuleCatalog.Find).FirstOrDefault(m => m is not null && !modules.IsSwitchedOn(agencyId, m.Key))
                : null;
            return (NotInEffectReasons.ModuleSwitchedOff, off is null
                ? $"{module.Name} is switched off for this agency."
                : $"{module.Name} needs {off.Name}, which is switched off for this agency.");
        }

        if (module is not null && limitedTo is not null)
            return (NotInEffectReasons.ModuleLimitedToUnits,
                $"{module.Name} is limited to units the user is not assigned to today.");

        return (NotInEffectReasons.Refused, "The agency's roles or modules changed while this was read; read it again.");
    }
}
