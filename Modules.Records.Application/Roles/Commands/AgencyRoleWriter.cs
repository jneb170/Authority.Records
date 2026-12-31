using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Commands;

/// <summary>
/// Saves a change to one of the active agency's roles for every request that makes one, the grants with their scopes
/// (<c>SetAgencyRoleGrantsCommand</c>) and a reset to the default (<c>ResetAgencyRoleCommand</c>) among them. One rule for all
/// (roadmap 1.3, D37 and PR 5): the editor may give a role
/// only what they hold themselves, and at a scope no wider than they hold it; removing a permission or narrowing its scope
/// is always allowed. The code's defaults set an agency up; Super holds no <c>admin.roles</c>. And no save, Super's reset
/// included, adds to a conflict the agency enforces (roadmap 1.3 PR 7c, D27, <see cref="ISeparationOfDuties"/>), or leaves the agency
/// with no administrator on any day from today on (1.3R, R14, <see cref="LastAdministratorRule"/>).
/// </summary>
/// <remarks>
/// Roles are data (roadmap 1.3R PR 3a): the role is a default role or one of the agency's custom roles (a key the agency does
/// not have is "Role not found."); a retired role is refused until reinstated (<see cref="RoleRetiredException"/>); a custom
/// role always stores its grants and is reset to its <c>BasedOn</c> default (R2, R8); every save records the default it was
/// made against (R9); and a change that widens restricted access needs the request's confirmation (R10,
/// <see cref="RestrictedAccessConfirmation"/>), named on the change's audit row. Permissions a role's default gained are accepted
/// here too (<see cref="AcceptDefaultsAsync"/>, R9), with the one exception to D37 (<see cref="PendingDefaults"/>). A change to a
/// role the editor holds is marked so on its audit row (R24).
/// </remarks>
internal static class AgencyRoleWriter
{
    internal const string ChangedMeanwhile =
        "Someone else changed this role at the same time. Reload the roles and try again.";

    /// <summary>A key that is not one of the agency's roles: a 404 over HTTP.</summary>
    internal const string RoleNotFound = "Role not found.";

    /// <summary>
    /// Gives <paramref name="roleName"/> the grants <paramref name="choose"/> makes of what it holds now and its default. On a
    /// default role, grants equal to the default store no list, so the role follows the default from then on. Returns the
    /// role's new version (0 for a default role that was never changed and still follows the default).
    /// </summary>
    public static Task<long> WriteAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        string roleName,
        Func<RoleWriteState, IReadOnlyDictionary<string, PermissionScope>> choose,
        long expectedVersion,
        bool confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        return WriteCoreAsync(db, tenant.GetJurisdictionId(), agencyId, roles, modules, separation, administrators, currentUser, roleName, choose,
            expectedVersion, confirmRestrictedAccess, reset: false, cancellationToken);
    }

    /// <summary>
    /// Puts <paramref name="roleName"/> of the active agency back to its default (R8): a default role then follows it; a custom
    /// role is given its <c>BasedOn</c> default's grants as they are now, and its change row says it was reset. Held to D37,
    /// the separation rules and R10 as any change.
    /// </summary>
    public static Task<long> ResetAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        string roleName,
        long expectedVersion,
        bool confirmRestrictedAccess,
        CancellationToken cancellationToken)
        => WriteCoreAsync(db, tenant.GetJurisdictionId(), ActiveAgency(tenant), roles, modules, separation, administrators, currentUser,
            roleName, state => state.Defaults, expectedVersion, confirmRestrictedAccess, reset: true, cancellationToken);

    /// <summary>
    /// Super's reset of <paramref name="roleName"/> of <paramref name="agencyId"/> (roadmap 1.3 PR 7b), as
    /// <see cref="ResetAsync(IApplicationDbContext, ITenantProvider, IAgencyRolePermissions, IAgencyModules, ICurrentUserContext, ISeparationOfDuties, LastAdministratorRule, string, long, bool, CancellationToken)"/>
    /// for any agency, held to no D37 and asking no confirmation. A retired role is refused (<see cref="RoleRetiredException"/>):
    /// it grants nothing, so a reset gives nobody anything, and reinstating it is the agency's decision under D37 and R10.
    /// </summary>
    public static Task<long> ResetAsSuperAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        Guid agencyId,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        string roleName,
        CancellationToken cancellationToken)
        => WriteCoreAsync(db, jurisdictionId, agencyId, roles, modules, separation, administrators, editor: null, roleName,
            state => state.Defaults, expectedVersion: null, confirmRestrictedAccess: null, reset: true, cancellationToken);

    /// <param name="editor">The editor, held to D37 by the roles they hold for good; null for Super, who may grant anything (D37)
    /// and holds no agency role to compare with.</param>
    /// <param name="expectedVersion">The version the change was based on; null to change whatever is stored now (Super's
    /// reset).</param>
    /// <param name="confirmRestrictedAccess">The request's R10 confirmation; null where none is asked (Super's reset, whose
    /// request has no body).</param>
    private static async Task<long> WriteCoreAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        Guid agencyId,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        ICurrentUserContext? editor,
        string roleName,
        Func<RoleWriteState, IReadOnlyDictionary<string, PermissionScope>> choose,
        long? expectedVersion,
        bool? confirmRestrictedAccess,
        bool reset,
        CancellationToken cancellationToken)
    {
        // The checks below and the save run in the turn the user saves take too (roadmap 1.3 PR 7c), so a user given
        // this role meanwhile, with the other side of a conflict, is either seen by the check or checked after this save.
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await FindAsync(db, agencyId, roleName, expectedVersion, cancellationToken, refuseRetired: true);
        var isNew = row is null;

        var current = RoleGrants.Held(roleName, row);
        var defaults = RoleGrants.DefaultsOf(roleName, row);
        var chosen = choose(new RoleWriteState(current, defaults));
        var confirmed = await CheckGrantAsync(db, agencyId, roles, modules, separation, administrators, editor is null ? null : editor.HoldsRoleForGood, roleName, current, chosen,
            confirmRestrictedAccess, cancellationToken);

        var storedDefaults = RoleGrants.Stored(defaults).ToArray();
        var grants = RoleGrants.Stored(chosen);
        var ownAccess = editor?.HoldsRoleNowOrLater(roleName) == true;
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, roleName);
            row.SetPermissions(grants, storedDefaults, confirmed: confirmed, savedByEditor: true, reset: reset,
                changesEditorsOwnAccess: ownAccess);

            // Choosing the default for a role never changed changes nothing, and needs no row.
            if (!row.IsCustomized)
                return 0;
            db.AgencyRoles.Add(row);
        }
        else
        {
            // A role on its legacy basis (1.3 PR 6, D26) holds its legacy set as well: a change is recorded against that.
            row.SetPermissions(grants, storedDefaults, RoleGrants.StoredFallback(row), confirmed, savedByEditor: true, reset: reset,
                changesEditorsOwnAccess: ownAccess);
        }

        await SaveAsync(db, roles, agencyId, isNew, cancellationToken);
        return row.Version;
    }

    /// <summary>
    /// Gives <paramref name="roleName"/> of the active agency <paramref name="permissions"/>, which its default gained since the
    /// role was last saved (roadmap 1.3R, R9), each at the default's scope, beside what the role stores. What is not accepted
    /// stays pending. Whether the editor may accept each is <see cref="PendingDefaults"/>'s answer (D37, or the owner's
    /// exception); the separation rules and R10 apply as to any change. Refuses one that is not pending, and one that needs
    /// a permission the role neither holds nor accepts with it. Returns the role's new version.
    /// </summary>
    public static async Task<long> AcceptDefaultsAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        string roleName,
        IReadOnlyCollection<string> permissions,
        long expectedVersion,
        bool confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await FindAsync(db, agencyId, roleName, expectedVersion, cancellationToken, refuseRetired: true);

        var ownRole = currentUser.HoldsRoleNowOrLater(roleName);
        var pending = PendingDefaults.Read(roleName, row, roles.ScopesGrantedBy(agencyId, currentUser.HoldsRoleForGood), ownRole);
        var asked = permissions.ToHashSet(StringComparer.Ordinal);
        var notPending = asked.Except(pending.Select(p => p.Permission), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (row is null || notPending.Count > 0)
            throw new InvalidOperationException(
                $"Only a permission the role's default gained since the role was last saved can be accepted, and the role does not hold it yet. Not one of those: {string.Join(", ", notPending)}.");

        var accepted = pending.Where(p => asked.Contains(p.Permission)).ToList();
        var refused = accepted.Where(p => p.Refusal is not null).ToList();
        if (refused.Count > 0)
            throw new UnauthorizedAccessException(
                $"You can't accept {string.Join(" ", refused.Select(p => $"{p.Permission} at {PermissionScopes.NameOf(p.Scope)} scope: {p.Refusal}"))}");

        // A permission only with what it requires (D34), as a role's save asks: what the role lacks is accepted with it, so one
        // whose need cannot be is not accepted at all.
        var unmet = accepted.Where(p => p.Unmet is not null).ToList();
        if (unmet.Count > 0)
            throw new InvalidOperationException(
                $"You can't accept {string.Join(" ", unmet.Select(p => $"{p.Permission}: {p.Unmet}"))}");
        var lacking = accepted
            .Select(p => (p.Permission, Lacks: p.Needs.Where(n => !asked.Contains(n)).ToList()))
            .Where(p => p.Lacks.Count > 0)
            .Select(p => $"{p.Permission} needs {string.Join(" and ", p.Lacks)}")
            .ToList();
        if (lacking.Count > 0)
            throw new InvalidOperationException(
                $"A role holds a permission only together with what it needs: {string.Join("; ", lacking)}. Accept them together.");

        // D37 is decided above, permission by permission, so it is not asked again (no editor given).
        var current = RoleGrants.Held(roleName, row);
        var chosen = new Dictionary<string, PermissionScope>(current, StringComparer.Ordinal);
        foreach (var grant in accepted)
            chosen[grant.Permission] = grant.Scope;
        var confirmed = await CheckGrantAsync(db, agencyId, roles, modules, separation, administrators, editorIsInRole: null, roleName, current, chosen,
            confirmRestrictedAccess, cancellationToken);

        row.AcceptDefaults(
            accepted.Select(p => PermissionScopes.Grant(p.Permission, p.Scope)).ToArray(),
            RoleGrants.Stored(RoleGrants.DefaultsOf(roleName, row)).ToArray(),
            pending.Select(p => p.Permission).Where(p => !asked.Contains(p)).ToArray(),
            confirmed,
            accepted.Where(p => !p.HeldByEditor).Select(p => p.Permission).ToArray(),
            changesEditorsOwnAccess: ownRole);
        await SaveAsync(db, roles, agencyId, isNew: false, cancellationToken);
        return row.Version;
    }

    /// <summary>
    /// Makes a custom role of the active agency holding <paramref name="grants"/> (roadmap 1.3R, R1 to R4, R10, R18), named
    /// <paramref name="name"/>, under a key generated here, and returns the key and the role's version. A copy is a grant like
    /// any other: held to D37, the separation rules and R10 as a change from nothing to <paramref name="grants"/>. The name is
    /// checked against the agency's roles under the gate every role save takes, so two requests cannot both take one name.
    /// </summary>
    /// <param name="basedOn">The default the role is based on (R3): the default copied, or the one the custom role copied is
    /// based on; null for a role made empty or from grants alone.</param>
    /// <param name="copiedFrom">The role copied, for the audit row; null when none was.</param>
    public static async Task<(string Key, long Version)> CreateAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        IRoleAssignments assignments,
        string name,
        string? description,
        string? basedOn,
        string? copiedFrom,
        IReadOnlyDictionary<string, PermissionScope> grants,
        bool confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);

        // Every row the agency ever had, deleted ones included, so a key is never reused (R1); the limit counts the live rows,
        // retired ones included (R18).
        var rows = await db.AgencyRoles.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(r => r.JurisdictionId == tenant.GetJurisdictionId() && r.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var live = rows.Where(r => !r.IsDeleted).ToList();
        if (live.Count(r => r.IsCustom) >= AgencyRoleNames.MaxCustomRoles)
            throw new InvalidOperationException(AgencyRoleNames.NoMoreRoles);
        if (AgencyRoleNames.NameRefusal(name, key: null, live) is { } refusal)
            throw new InvalidOperationException(refusal);

        // Nor one an assignment names, whose role may be gone (the demo's reset): its holder would hold the new role at once.
        var used = rows.Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal);
        used.UnionWith(await assignments.KeysNamedAsync(agencyId, cancellationToken));
        var key = AgencyRoleNames.NewCustomKey();
        while (used.Contains(key))
            key = AgencyRoleNames.NewCustomKey();

        var none = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);
        IReadOnlyList<string> confirmed;
        try
        {
            confirmed = await CheckGrantAsync(db, agencyId, roles, modules, separation, administrators, currentUser.HoldsRoleForGood, key, none, grants,
                confirmRestrictedAccess, cancellationToken);
        }
        catch (SeparationOfDutiesRefusedException refused)
        {
            // The role is not saved, so the refusal names it as the request did, not by a key nobody has seen.
            throw new SeparationOfDutiesRefusedException(refused.Rule,
                refused.Message.Replace($"the {key} role", $"the {name.Trim()} role", StringComparison.Ordinal));
        }

        var basedOnDefaults = basedOn is null ? null : RoleGrants.StoredDefaults(basedOn).ToArray();
        var row = AgencyRole.CreateCustom(tenant.GetJurisdictionId(), agencyId, key, name, description, basedOn,
            RoleGrants.Stored(grants).ToArray(), basedOnDefaults, copiedFrom, confirmed);
        db.AgencyRoles.Add(row);
        await SaveAsync(db, roles, agencyId, isNew: true, cancellationToken);
        return (key, row.Version);
    }

    /// <summary>
    /// Reinstates the retired role <paramref name="roleName"/> of the active agency (roadmap 1.3R, R5). It grants again what it
    /// kept, so for anyone who holds it, today or from a later day (a standing role can be given while the role is retired), it is a
    /// grant: held to D37 and R10 for everything it grants when anyone does; and, as every role save, to the separation rules, as a change from
    /// nothing to its grants. Returns the role's new version.
    /// </summary>
    public static async Task<long> ReinstateAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        IUserRoleStore store,
        IUserOrganization organization,
        string roleName,
        long expectedVersion,
        bool confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await FindAsync(db, agencyId, roleName, expectedVersion, cancellationToken);
        if (row is not { IsRetired: true })
            throw new InvalidOperationException($"The {roles.NameOf(agencyId, roleName)} role is not retired.");

        var grants = RoleGrants.Held(roleName, row);
        var holders = await store.GetRoleHoldersAsync(agencyId, roleName, organization.TodayIn(agencyId), cancellationToken);
        var held = holders.Count > 0;
        var none = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);
        var confirmed = await CheckGrantAsync(db, agencyId, roles, modules, separation, administrators, held ? currentUser.HoldsRoleForGood : null, roleName,
            none, grants, held ? confirmRestrictedAccess : null, cancellationToken);

        // Asked of the holders: while the role is retired nobody is "in" it, its holders included (ICurrentUserContext.IsInRole).
        var editor = tenant.GetUserId();
        row.Reinstate(confirmed, changesEditorsOwnAccess: holders.Any(h => h.UserId == editor));
        await SaveAsync(db, roles, agencyId, isNew: false, cancellationToken);
        return row.Version;
    }

    /// <summary>
    /// Gives <paramref name="roleName"/> of the active agency the name <paramref name="name"/> and the description
    /// <paramref name="description"/> (roadmap 1.3R, R4); its key and grants are unchanged, and a retired role may be renamed.
    /// On a default role a null or blank name restores the code's. The name is checked against the agency's roles under the
    /// gate every role save takes, so two requests cannot both take one name. Returns the role's version: unchanged when nothing
    /// changed, 0 for a default role given back the code's name and description that has no row.
    /// </summary>
    public static async Task<long> RenameAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        LastAdministratorRule administrators,
        string roleName,
        string? name,
        string? description,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await FindAsync(db, agencyId, roleName, expectedVersion, cancellationToken);
        var isCustom = row?.IsCustom == true;

        if (isCustom || !string.IsNullOrWhiteSpace(name))
        {
            var others = await db.AgencyRoles.AsNoTracking()
                .Where(r => r.AgencyId == agencyId && r.RoleName != roleName)
                .ToListAsync(cancellationToken);
            if (AgencyRoleNames.NameRefusal(name, roleName, others) is { } refusal)
                throw new InvalidOperationException(refusal);
        }

        // A default role named or described as the code does keeps none of its own, so the screens and the log read the code's: a
        // form sends back the text it was shown.
        var stored = !isCustom && name?.Trim() == RoleNames.DisplayName(roleName) ? null : name;
        var text = !isCustom && description?.Trim() == PermissionCatalog.DescribeRole(roleName) ? null : description;
        var isNew = row is null;
        if (row is null)
        {
            if (string.IsNullOrWhiteSpace(stored) && string.IsNullOrWhiteSpace(text))
                return 0;
            row = AgencyRole.Create(tenant.GetJurisdictionId(), agencyId, roleName);
            db.AgencyRoles.Add(row);
        }

        row.Rename(stored, text);
        if (!row.DomainEvents.Any())
            return row.Version;
        await SaveAsync(db, roles, agencyId, isNew, cancellationToken);
        return row.Version;
    }

    /// <summary>
    /// Retires <paramref name="roleName"/> of the active agency (roadmap 1.3R, R5): it grants nothing, is offered nowhere, and
    /// keeps its grants and history until reinstated. Refused for <c>Admin</c>, for a role already retired
    /// (<see cref="RoleRetiredException"/>), while anyone holds it, today or from a later day, and while a setting names it, by its
    /// effective value, the default included (<see cref="RoleInUseException"/>, naming who or what). Nobody holds a role retired,
    /// so retiring takes no access from anyone and cannot leave the agency without an administrator. Returns the role's new version.
    /// </summary>
    public static async Task<long> RetireAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IUserRoleStore store,
        IUserOrganization organization,
        LastAdministratorRule administrators,
        string roleName,
        long expectedVersion,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var agencyId = ActiveAgency(tenant);
        if (roleName == RoleNames.Admin)
            throw new InvalidOperationException(
                "The Admin role can't be retired: someone in the agency must always be able to manage users and roles.");

        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await FindAsync(db, agencyId, roleName, expectedVersion, cancellationToken, refuseRetired: true);
        var name = roles.NameOf(agencyId, roleName);

        var holders = await store.GetRoleHoldersAsync(agencyId, roleName, organization.TodayIn(agencyId), cancellationToken);
        if (holders.Count > 0)
            throw RoleInUseException.Held(roleName, name, holders
                .Select(h => AccountNames.NameButNoEmail(h.Name) ?? Organization.Queries.OrganizationDtos.UserWithoutName)
                .Order(StringComparer.Ordinal)
                .ToList());

        var settings = new List<string>();
        if ((await LockTakeoverRoles.ResolveAsync(db, agencyId, cancellationToken)).Contains(roleName))
            settings.Add(ConfigurationKeys.LockTakeoverRoles);
        var agencySettings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (PublicOutputPreparerRoles.Parse(agencySettings.Effective(ConfigurationKeys.PublicOutputPreparerRoles)).Contains(roleName))
            settings.Add(ConfigurationKeys.PublicOutputPreparerRoles);
        if (settings.Count > 0)
            throw RoleInUseException.NamedBySettings(roleName, name, settings);

        var isNew = row is null;
        if (row is null)
        {
            row = AgencyRole.Create(tenant.GetJurisdictionId(), agencyId, roleName);
            db.AgencyRoles.Add(row);
        }
        row.Retire(nowUtc);
        await SaveAsync(db, roles, agencyId, isNew, cancellationToken);
        return row.Version;
    }

    /// <summary>
    /// The row of <paramref name="roleName"/> in <paramref name="agencyId"/>, tracked, or null for a default role the agency
    /// never changed. Refuses a key that is not one of the agency's roles (<see cref="RoleNotFound"/>, a 404 over HTTP: a default
    /// key, or one of its custom roles, 1.3R R1), then, when <paramref name="refuseRetired"/>, a retired role
    /// (<see cref="RoleRetiredException"/>, whatever the version: reinstating it is what the editor must do first), then a
    /// version other than <paramref name="expectedVersion"/> (a role never changed is version 0).
    /// </summary>
    internal static async Task<AgencyRole?> FindAsync(
        IApplicationDbContext db, Guid agencyId, string roleName, long? expectedVersion, CancellationToken cancellationToken,
        bool refuseRetired = false)
    {
        var row = await db.AgencyRoles
            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == roleName, cancellationToken);
        if (!AgencyRoleNames.IsDefaultKey(roleName) && (row is null || !AgencyRoleNames.Counts(row)))
            throw new InvalidOperationException(RoleNotFound);
        if (refuseRetired && row?.IsRetired == true)
            throw new RoleRetiredException(roleName);
        if (expectedVersion is { } expected && (row?.Version ?? 0) != expected)
            throw new InvalidOperationException(ChangedMeanwhile);
        return row;
    }

    /// <summary>
    /// Saves a role change and drops the agency's role cache, whatever happened; a lost race (another save changed the row, or
    /// created it first) is <see cref="ChangedMeanwhile"/>.
    /// </summary>
    internal static async Task SaveAsync(
        IApplicationDbContext db, IAgencyRolePermissions roles, Guid agencyId, bool isNew, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || isNew)
        {
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        finally
        {
            roles.Invalidate(agencyId);
        }
    }

    /// <summary>The agency the request works in; refused when it works in none.</summary>
    internal static Guid ActiveAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId == Guid.Empty
            ? throw new InvalidOperationException("Choose an agency before changing its roles.")
            : agencyId;
    }

    /// <summary>
    /// The checks every change of grants passes, in order, from <paramref name="current"/> to <paramref name="chosen"/>: D37, the
    /// separation rules the agency enforces, the last administrator (R14), then R10, asked last, after every refusal a confirmation could not lift. Returns
    /// the restricted access confirmed, which the change's audit row names.
    /// </summary>
    /// <param name="editorIsInRole">The roles the editor holds for good, held to D37; null where nothing is granted to anyone (Super's reset, a
    /// role nobody holds reinstated) and where the caller decided it (a default's permissions accepted, R9).</param>
    /// <param name="confirmRestrictedAccess">The request's R10 confirmation; null where none is asked.</param>
    private static async Task<IReadOnlyList<string>> CheckGrantAsync(
        IApplicationDbContext db,
        Guid agencyId,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ISeparationOfDuties separation,
        LastAdministratorRule administrators,
        Func<string, bool>? editorIsInRole,
        string roleName,
        IReadOnlyDictionary<string, PermissionScope> current,
        IReadOnlyDictionary<string, PermissionScope> chosen,
        bool? confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        // One role alone can open a sealed record (3.3 D18): refused for any other, whatever the editor holds.
        if (RolePermissions.CannotHold(roleName, chosen.Keys) is { } heldByAnother)
            throw new InvalidOperationException(heldByAnother);

        var widened = RoleGrants.Widened(current, chosen);

        // Nobody grants what they do not hold, nor wider than they hold it (D37, PR 5). "Holds" is by role, before module
        // switches and unit limits: an administrator outside the unit a module is limited to, or of an agency that switched a
        // module off, still holds its permissions by role and may prepare the roles that use it.
        IReadOnlyList<string> refused = editorIsInRole is null
            ? []
            : RoleGrants.NotHeldBy(widened, roles.ScopesGrantedBy(agencyId, editorIsInRole));
        if (refused.Count > 0)
            throw new UnauthorizedAccessException(
                $"You can only give a role permissions you hold yourself, at a scope no wider than yours. You don't hold: {string.Join(", ", refused)}.");

        // Nor adds to a conflict the agency enforces, in the role or for anyone who holds it (D27, PR 7c), Super's reset
        // included. Locked permissions are held whatever the list says (RoleGrants.Held).
        var changes = new Dictionary<string, RolePermissionChange>
        {
            [roleName] = new(
                current.Keys.ToHashSet(StringComparer.Ordinal),
                chosen.Keys.Concat(RolePermissions.LockedFor(roleName)).ToHashSet(StringComparer.Ordinal)),
        };
        await separation.ThrowIfRoleChangesConflictAsync(agencyId, changes, cancellationToken);

        // Nor takes from the agency its last administrator, on any day from today on (1.3R, R14), Super's reset included.
        await administrators.ThrowIfRoleChangesLeaveWithoutAsync(agencyId, changes, cancellationToken);

        // Restricted access, or a permission of a module limited to units, given or widened is confirmed in the request (1.3R,
        // R10), and the change's audit row names it.
        return confirmRestrictedAccess is { } confirm
            ? await RestrictedAccessConfirmation.RequireAsync(
                db, agencyId, RestrictedAccessConfirmation.Needed(modules, agencyId, widened), confirm, cancellationToken)
            : [];
    }
}

/// <summary>
/// What a role change starts from (<see cref="AgencyRoleWriter"/>): the grants the role holds now, and its default (a
/// custom role's <c>BasedOn</c> default, 1.3R R8; none for one made empty), each permission with its scope.
/// </summary>
internal sealed record RoleWriteState(
    IReadOnlyDictionary<string, PermissionScope> Current,
    IReadOnlyDictionary<string, PermissionScope> Defaults);
