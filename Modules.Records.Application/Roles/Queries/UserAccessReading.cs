using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries;

/// <summary>One of a user's roles that gives a permission, and the scope it gives it at: <c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>.</summary>
/// <param name="StartsOn">The first day the role is assigned for (roadmap 1.3R PR 5b); null for a standing role, held for good.</param>
/// <param name="EndsOn">The last day it is assigned for; null when it is held for good. A role held both ways is a source twice.</param>
public sealed record RoleSourceDto(string Role, string DisplayName, string Scope, DateOnly? StartsOn, DateOnly? EndsOn);

/// <summary>A role somebody holds in the agency today or from a later day (roadmap 1.3R PR 5b).</summary>
/// <param name="StartsOn">The first day it is assigned for; null for a standing role, held for good in every agency of theirs.</param>
/// <param name="EndsOn">Its last day; null when it is held for good. A role held both ways is listed twice.</param>
public sealed record HeldRoleDto(string Role, string DisplayName, DateOnly? StartsOn, DateOnly? EndsOn);

/// <summary>
/// Why a permission a user holds by role does not reach them today (roadmap 1.3, PR 7a): the codes the access reads answer
/// in <c>notInEffect</c>, in the order they are looked for.
/// </summary>
public static class NotInEffectReasons
{
    /// <summary>None of the user's roles of today gives it; one assigned from a later day does (roadmap 1.3R PR 5b).</summary>
    public const string NotStarted = "not-started";

    /// <summary>
    /// A permission it needs is held by none of the user's roles: what it requires (D34, <see cref="PermissionCatalog.Requires"/>),
    /// or, for a case permission, <c>incident.read</c>, without which no case is readable (<see cref="RecordAccess"/>).
    /// </summary>
    public const string RequirementMissing = "requirement-missing";

    /// <summary>Its module, or a module that module needs, is switched off for the agency.</summary>
    public const string ModuleSwitchedOff = "module-switched-off";

    /// <summary>
    /// Its module, or a module that module needs, is limited to units, and the user is assigned today to none of that limit's
    /// units or a unit beneath one.
    /// </summary>
    public const string ModuleLimitedToUnits = "module-limited-to-units";

    /// <summary>Refused by the check for none of the reasons above (the agency's roles or modules changed while it was read).</summary>
    public const string Refused = "refused";
}

/// <summary>
/// How a user holds one agency permission in an agency (roadmap 1.3, PR 7a): the roles it comes from with their scopes, the
/// widest of them, and whether it reaches the user today. <see cref="InEffect"/> is the answer of the check every request and
/// page makes (<see cref="IAgencyRolePermissions.IsGranted(Guid, Guid, string, Func{string, bool})"/>), and for a case permission
/// that check for <c>incident.read</c> as well, since <see cref="RecordAccess"/> lets nobody read a case without it; so this
/// read says no more and no less than the server enforces. <see cref="NotInEffect"/> and <see cref="Note"/> only explain a
/// refusal. It is about the roles, modules and units alone: an account that is deactivated (or locked out) signs in to nothing,
/// whatever it says. <see cref="LaterRoles"/> are the roles assigned to them from a later day that give it too: when they alone do,
/// it is not in effect and <see cref="Scope"/> is the widest of theirs.
/// </summary>
internal sealed record HeldPermission(
    string Permission,
    IReadOnlyList<RoleSourceDto> FromRoles,
    IReadOnlyList<RoleSourceDto> LaterRoles,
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

    /// <summary><paramref name="user"/>'s roles in the agency today and from later days, as the reviews list them.</summary>
    public static IReadOnlyList<HeldRoleDto> RolesOf(IAgencyRolePermissions roles, Guid agencyId, AgencyUserDto user) =>
        [.. user.HeldFromToday.Select(h => new HeldRoleDto(h.Role, roles.NameOf(agencyId, h.Role), h.StartsOn, h.EndsOn))];

    /// <summary>
    /// How the roles of <paramref name="user"/> give <paramref name="permission"/> (an agency permission) in
    /// <paramref name="agencyId"/>, today and from later days; null when none of them holds it there.
    /// </summary>
    public HeldPermission? Read(Guid agencyId, AgencyUserDto user, string permission)
    {
        var (userId, today) = (user.UserId, organization.TodayIn(agencyId));
        var (fromRoles, widest) = SourcesOf(agencyId, user.HeldFromToday.Where(h => h.Covers(today)), permission);
        var (laterRoles, later) = SourcesOf(agencyId, user.HeldFromToday.Where(h => h.StartsAfter(today)), permission);
        if (widest is not { } held)
            return later is { } toCome
                ? new HeldPermission(permission, [], laterRoles, toCome, false, null, NotInEffectReasons.NotStarted,
                    $"It comes with a role assigned from {laterRoles.Min(r => r.StartsOn):yyyy-MM-dd}.", [])
                : null;

        var userRoles = user.Roles.ToHashSet(StringComparer.Ordinal);
        bool IsInRole(string role) => userRoles.Contains(role);
        var module = ModuleCatalog.ForPermission(permission);
        var inEffect = roles.IsGranted(agencyId, userId, permission, IsInRole)
                       && (ReadOnlyWith(module) is not { } alsoNeeds || roles.IsGranted(agencyId, userId, alsoNeeds, IsInRole));
        var limits = module is null ? [] : LimitsOf(agencyId, module);
        // The limited units that cover the user today, under every limit that applies: theirs, or one above a unit of theirs
        // (IAgencyModules.Allows).
        var throughUnits = inEffect && limits.Count > 0
            ? organization.For(agencyId, userId).UnitsAndAncestors.Where(u => limits.Any(l => l.Units.Contains(u))).Order().ToList()
            : [];

        if (inEffect)
        {
            // As RecordAccess.Effective: unit and division reach the whole agency until it organises access by unit (D8).
            var effective = held is PermissionScope.Unit or PermissionScope.Division && !organization.ScopesByUnit(agencyId)
                ? PermissionScope.Agency
                : held;
            return new HeldPermission(permission, fromRoles, laterRoles, held, true, effective, null, null, throughUnits);
        }

        var (reason, note) = WhyNot(agencyId, userId, userRoles, permission, module, limits);
        return new HeldPermission(permission, fromRoles, laterRoles, held, false, null, reason, note, throughUnits);
    }

    /// <summary>
    /// Those of <paramref name="holdings"/> whose role is an active one that holds <paramref name="permission"/> in the agency, in the
    /// agency's order of roles, and the widest scope of any.
    /// </summary>
    private (List<RoleSourceDto> Sources, PermissionScope? Widest) SourcesOf(Guid agencyId, IEnumerable<HeldRole> holdings, string permission)
    {
        var byRole = holdings.ToLookup(h => h.Role, StringComparer.Ordinal);
        var sources = new List<RoleSourceDto>();
        PermissionScope? widest = null;
        foreach (var role in HeldIn(agencyId, byRole.Select(h => h.Key).ToHashSet(StringComparer.Ordinal)))
        {
            if (!roles.GrantsFor(agencyId, role).TryGetValue(permission, out var scope))
                continue;
            sources.AddRange(byRole[role].Select(held =>
                new RoleSourceDto(role, roles.NameOf(agencyId, role), PermissionScopes.NameOf(scope), held.StartsOn, held.EndsOn)));
            if (widest is null || scope > widest)
                widest = scope;
        }
        return (sources, widest);
    }

    /// <summary>
    /// The read a module's records are seen only with, beyond its own permissions: <c>incident.read</c> for the Cases module,
    /// because a case is the follow-up of one incident and shows it (<see cref="RecordAccess"/>: a case is readable only with
    /// both). Null for every other module. A case permission held without it passes the request's check and then reaches no
    /// case, so the reads count it as not in effect.
    /// </summary>
    internal static string? ReadOnlyWith(ModuleInfo? module)
        => module?.Key == ModuleCatalog.Cases ? Permissions.IncidentRead : null;

    /// <summary>
    /// The unit limits that apply to <paramref name="module"/>'s permissions, as <c>AgencyModules.Allows</c> applies them: its own
    /// and those of every module it needs, each with the module that set it. A user must be in a listed unit of each.
    /// </summary>
    public IReadOnlyList<(ModuleInfo Module, IReadOnlySet<Guid> Units)> LimitsOf(Guid agencyId, ModuleInfo module)
        => LimitsOf(modules, agencyId, module);

    /// <summary>As <see cref="LimitsOf(Guid, ModuleInfo)"/>, for a reading of a role rather than a user (1.3R, R7).</summary>
    internal static IReadOnlyList<(ModuleInfo Module, IReadOnlySet<Guid> Units)> LimitsOf(IAgencyModules modules, Guid agencyId, ModuleInfo module)
        => new[] { module.Key }.Concat(ModuleCatalog.DependenciesOf(module.Key))
            .Select(key => (Module: ModuleCatalog.Find(key), Units: modules.LimitedTo(agencyId, key)))
            .Where(l => l.Module is not null && l.Units is not null)
            .Select(l => (l.Module!, l.Units!))
            .ToList();

    // The roles a check of the user walks (IAgencyRolePermissions.IsGranted): Super and the agency's active roles, of those held.
    private IEnumerable<string> HeldIn(Guid agencyId, IReadOnlySet<string> userRoles)
        => roles.ActiveRoles(agencyId).Prepend(RoleNames.Super).Where(userRoles.Contains);

    private (string Reason, string Note) WhyNot(
        Guid agencyId, Guid userId, IReadOnlySet<string> userRoles, string permission, ModuleInfo? module,
        IReadOnlyList<(ModuleInfo Module, IReadOnlySet<Guid> Units)> limits)
    {
        var missing = PermissionCatalog.Requires(permission)
            .Where(required => !HeldIn(agencyId, userRoles).Any(role => roles.For(agencyId, role).Contains(required)))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (missing.Count > 0)
            return (NotInEffectReasons.RequirementMissing,
                $"It needs {string.Join(" and ", missing)}, which none of the user's roles holds.");
        if (ReadOnlyWith(module) is { } alsoNeeds
            && !HeldIn(agencyId, userRoles).Any(role => roles.For(agencyId, role).Contains(alsoNeeds)))
            return (NotInEffectReasons.RequirementMissing,
                $"A case is read only with its incident: it needs {alsoNeeds}, which none of the user's roles holds.");

        // The module the agency switched off that keeps this one off, as AuthorizationBehavior names it (itself, or one it needs).
        if (module is not null && modules.CauseOf(agencyId, module) is { } off)
            return (NotInEffectReasons.ModuleSwitchedOff, off.Key == module.Key
                ? $"{module.Name} is switched off for this agency."
                : $"{module.Name} needs {off.Name}, which is switched off for this agency.");

        // The first limit the user is outside of: the module's own, or that of a module it needs.
        if (module is not null && limits.Count > 0)
        {
            var place = organization.For(agencyId, userId).UnitsAndAncestors;
            if (limits.FirstOrDefault(l => !l.Units.Overlaps(place)) is { Module: { } limiting })
                return (NotInEffectReasons.ModuleLimitedToUnits, limiting.Key == module.Key
                    ? $"{module.Name} is limited to units the user is not assigned to today."
                    : $"{module.Name} needs {limiting.Name}, which is limited to units the user is not assigned to today.");
        }

        return (NotInEffectReasons.Refused, "The agency's roles or modules changed while this was read; read it again.");
    }
}

/// <summary>
/// The users the access reads of roadmap 1.3 PR 7a cover: the agency's users as <see cref="IUserDirectory"/> lists them, who
/// are of the agency's jurisdiction (the caller's), as classic B1a's user administration lists only its own jurisdiction's
/// users (#118). A session works only in agencies of the account's own jurisdiction, so a member from another one, or an
/// account with none, cannot work in the agency and is not one of its users here.
/// </summary>
internal static class AgencyUsers
{
    public static async Task<IReadOnlyList<AgencyUserDto>> ListAsync(IUserDirectory users, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        if (jurisdictionId == Guid.Empty)
            return [];
        return (await users.GetAgencyUsersAsync(tenant.GetAgencyId(), cancellationToken))
            .Where(u => u.JurisdictionId == jurisdictionId)
            .ToList();
    }

    /// <summary>One of them; anybody else, another agency's or a demo visitor's account among them, is "User not found.".</summary>
    public static async Task<AgencyUserDto> FindAsync(
        IUserDirectory users, ITenantProvider tenant, Guid userId, CancellationToken cancellationToken) =>
        (await ListAsync(users, tenant, cancellationToken)).FirstOrDefault(u => u.UserId == userId) ?? throw UserAccountRefusals.NotFound();
}
