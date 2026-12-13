using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Commands;

/// <summary>
/// Saves a change to one of the active agency's roles for every request that makes one: the Roles page's permission list
/// (<c>SetAgencyRolePermissionsCommand</c>), the grants with their scopes (<c>SetAgencyRoleGrantsCommand</c>) and a reset to
/// the default (<c>ResetAgencyRoleCommand</c>). One rule for all three (roadmap 1.3, D37 and PR 5): the editor may give a role
/// only what they hold themselves, and at a scope no wider than they hold it; removing a permission or narrowing its scope
/// is always allowed. The code's defaults set an agency up; Super holds no <c>admin.roles</c>. And no save, Super's reset
/// included, adds to a conflict the agency enforces (roadmap 1.3 PR 7c, D27, <see cref="ISeparationOfDuties"/>).
/// </summary>
/// <remarks>
/// Roles are data (roadmap 1.3R PR 3a): the role is a default role or one of the agency's custom roles (a key the agency does
/// not have is "Role not found."); a retired role is refused until reinstated (<see cref="RoleRetiredException"/>); a custom
/// role always stores its grants and is reset to its <c>BasedOn</c> default (R2, R8); every save records the default it was
/// made against (R9); and a change that widens restricted access needs the request's confirmation (R10,
/// <see cref="RestrictedAccessConfirmation"/>), named on the change's audit row.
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
    /// <param name="confirmRestrictedAccess">The request's R10 confirmation; null on a path that does not ask it (the Blazor
    /// Roles page until 1.3R PR 6 replaces it), where nothing is checked or recorded as confirmed.</param>
    public static Task<long> WriteAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ICurrentUserContext currentUser,
        ISeparationOfDuties separation,
        string roleName,
        Func<RoleWriteState, IReadOnlyDictionary<string, PermissionScope>> choose,
        long expectedVersion,
        bool? confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its roles.");

        return WriteAsync(db, tenant.GetJurisdictionId(), agencyId, roles, modules, separation, currentUser.IsInRole, roleName, choose,
            expectedVersion, confirmRestrictedAccess, cancellationToken);
    }

    /// <summary>
    /// Gives <paramref name="roleName"/> of <paramref name="agencyId"/> the grants <paramref name="choose"/> makes, as the
    /// overload above, for any agency: Super's reset (roadmap 1.3 PR 7b), which works outside every agency. The context must
    /// work in <paramref name="jurisdictionId"/> (the tenant's jurisdiction), as its query filter and its save's rows do.
    /// </summary>
    /// <param name="editorIsInRole">The editor's roles, held to D37; null for Super, who may grant anything (D37) and holds no
    /// agency role to compare with.</param>
    /// <param name="expectedVersion">The version the change was based on; null to change whatever is stored now.</param>
    /// <param name="confirmRestrictedAccess">The request's R10 confirmation; null on a path that does not ask it.</param>
    public static async Task<long> WriteAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        Guid agencyId,
        IAgencyRolePermissions roles,
        IAgencyModules modules,
        ISeparationOfDuties separation,
        Func<string, bool>? editorIsInRole,
        string roleName,
        Func<RoleWriteState, IReadOnlyDictionary<string, PermissionScope>> choose,
        long? expectedVersion,
        bool? confirmRestrictedAccess,
        CancellationToken cancellationToken)
    {
        // The separation check below and the save run under the gate the user saves share (roadmap 1.3 PR 7c), so a user given
        // this role meanwhile, with the other side of a conflict, is either seen by the check or checked after this save.
        using var serialized = await LastAdministratorRule.SerializeAsync(cancellationToken);
        var row = await db.AgencyRoles
            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == roleName, cancellationToken);

        // A default role (with or without a row), or one of the agency's custom roles (1.3R, R1); any other key is not one of
        // the agency's roles.
        if (!AgencyRoleNames.IsDefaultKey(roleName) && (row is null || !AgencyRoleNames.Counts(row)))
            throw new InvalidOperationException(RoleNotFound);
        if (row?.IsRetired == true)
            throw new RoleRetiredException(roleName);
        if (expectedVersion is { } expected && (row?.Version ?? 0) != expected)
            throw new InvalidOperationException(ChangedMeanwhile);
        var isNew = row is null;

        var current = RoleGrants.Held(roleName, row);
        var defaults = RoleGrants.DefaultsOf(roleName, row);
        var chosen = choose(new RoleWriteState(current, defaults));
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
        await separation.ThrowIfRoleChangesConflictAsync(agencyId, new Dictionary<string, RolePermissionChange>
        {
            [roleName] = new(
                current.Keys.ToHashSet(StringComparer.Ordinal),
                chosen.Keys.Concat(RolePermissions.LockedFor(roleName)).ToHashSet(StringComparer.Ordinal)),
        }, cancellationToken);

        // Restricted access, or a permission of a module limited to units, given or widened is confirmed in the request (1.3R,
        // R10), and the change's audit row names it. Asked last, after every refusal a confirmation could not lift.
        IReadOnlyList<string> confirmed = confirmRestrictedAccess is { } confirm
            ? RestrictedAccessConfirmation.Require(modules, agencyId, widened, confirm)
            : [];

        var storedDefaults = RoleGrants.Stored(defaults).ToArray();
        var grants = RoleGrants.Stored(chosen);
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, roleName);
            row.SetPermissions(grants, storedDefaults, confirmed: confirmed, savedByEditor: true);

            // Choosing the default for a role never changed changes nothing, and needs no row.
            if (!row.IsCustomized)
                return 0;
            db.AgencyRoles.Add(row);
        }
        else
        {
            // A role on its legacy basis (1.3 PR 6, D26) holds its legacy set as well: a change is recorded against that.
            row.SetPermissions(grants, storedDefaults, RoleGrants.StoredFallback(row), confirmed, savedByEditor: true);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || isNew)
        {
            // Lost a race: another save changed the row, or created it (the unique index) first.
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        finally
        {
            roles.Invalidate(agencyId);
        }

        return row.Version;
    }
}

/// <summary>
/// What a role change starts from (<see cref="AgencyRoleWriter"/>): the grants the role holds now, and its default (a
/// custom role's <c>BasedOn</c> default, 1.3R R8; none for one made empty), each permission with its scope.
/// </summary>
internal sealed record RoleWriteState(
    IReadOnlyDictionary<string, PermissionScope> Current,
    IReadOnlyDictionary<string, PermissionScope> Defaults);
