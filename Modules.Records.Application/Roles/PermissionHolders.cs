using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Who holds a permission in an agency today, asked with nobody signed in: for telling the people who can act on something that
/// nobody did (a connection's automatic acceptance that stopped itself, roadmap 1G.0 PR 23, A18). It tells nobody what they may do:
/// every request still asks that of the signed-in session.
/// </summary>
/// <remarks>
/// An active account of the agency (its home agency or a membership, of the agency's own jurisdiction) that holds, today, an active
/// role of the agency which grants the permission there: the roles as <see cref="IUserAgencyRoles"/> answers them, their grants as
/// <see cref="IAgencyRolePermissions"/> does. A demo visitor's account is left out, as in <see cref="IUserRoleStore.GetAgencyAccountsAsync"/>:
/// it is gone when the visit ends. A Super user works in no agency and is never one of them.
/// </remarks>
public sealed class PermissionHolders(IUserRoleStore store, IUserAgencyRoles userRoles, IAgencyRolePermissions rolePermissions)
{
    public async Task<IReadOnlyList<Guid>> InAgencyAsync(Guid agencyId, string permission, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return [];
        var granting = rolePermissions.ActiveRoles(agencyId)
            .Where(role => rolePermissions.For(agencyId, role).Contains(permission))
            .ToHashSet(StringComparer.Ordinal);
        if (granting.Count == 0)
            return [];
        return (await store.GetAgencyAccountsAsync(agencyId, cancellationToken))
            .Where(a => a.IsActive && !a.Roles.Contains(RoleNames.Super, StringComparer.Ordinal)
                        && userRoles.RolesOf(agencyId, a.UserId).Any(granting.Contains))
            .Select(a => a.UserId)
            .ToList();
    }
}
