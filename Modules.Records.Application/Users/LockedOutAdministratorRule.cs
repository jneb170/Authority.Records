using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Users;

/// <summary>Whether a Super user may unlock somebody (<see cref="LockedOutAdministratorRule"/>).</summary>
public enum SuperUnlock
{
    /// <summary>Not an administrator, or a Super user: no Super page unlocks them.</summary>
    NotAnAdministrator,

    /// <summary>An administrator whom somebody who can sign in now is able to unlock, on the Users page.</summary>
    AnotherAdministratorCan,

    /// <summary>An administrator nobody else can unlock now.</summary>
    Allowed,
}

/// <summary>
/// Whom a Super user may unlock (roadmap 1.5, the owner's yes of 26 December 2026): an administrator nobody else can unlock, and
/// nobody else. Five wrong passwords or codes lock an account until an administrator unlocks it (CJIS AC-7), so an agency's only
/// administrator stayed locked until somebody ran SQL on the server.
/// </summary>
/// <remarks>
/// <para>
/// <b>An administrator</b> here is who could unlock others: somebody whose roles, as stored, grant <c>admin.users</c> today in an
/// agency they belong to (<see cref="UserRoleAssignmentRule.Reach"/>, the reach the Users page's own Unlock goes by), or a jurisdiction
/// administrator (Admin with no home agency). Anybody else is unlocked by their administrator, once that one can sign in. A Super
/// user's account is not one, whatever else it holds.
/// </para>
/// <para>
/// <b>Somebody else can</b> when another active account, no Super user's, reaches one of the person's agencies and can sign in now
/// (<see cref="IAccountLockouts.GetAbleToSignInAsync"/>): a jurisdiction administrator who set the agency up counts, one who is locked
/// too does not. That they are on leave is not known here: the runbook's steps on the server are for that. Somebody with no home
/// agency is managed by Super users only (1.3, D37), so nobody else ever can.
/// </para>
/// </remarks>
public sealed class LockedOutAdministratorRule(
    IUserRoleStore store, IAgencyRolePermissions roles, IUserOrganization organization, IAccountLockouts lockouts)
{
    /// <summary>Asked of the account as stored, whether it is locked or not.</summary>
    public async Task<SuperUnlock> CheckAsync(UserRoleAccount account, CancellationToken cancellationToken)
    {
        if (account.Roles.Contains(RoleNames.Super, StringComparer.Ordinal))
            return SuperUnlock.NotAnAdministrator;
        if (account.HomeAgencyId == Guid.Empty)
            return Reach(account).Count > 0 || RolePermissions.IsGrantedInJurisdiction(
                Permissions.AgencySetUp, account.HomeAgencyId, role => account.Roles.Contains(role, StringComparer.Ordinal))
                ? SuperUnlock.Allowed
                : SuperUnlock.NotAnAdministrator;
        if (Reach(account).Count == 0)
            return SuperUnlock.NotAnAdministrator;

        var others = new HashSet<Guid>();
        foreach (var agencyId in account.Agencies)
        {
            // Of the agency's own jurisdiction only, as a session works only in agencies of its account's.
            foreach (var other in await store.GetAgencyAccountsAsync(agencyId, cancellationToken))
            {
                if (other.UserId != account.UserId && other.IsActive && !other.Roles.Contains(RoleNames.Super, StringComparer.Ordinal)
                    && Reach(other).Contains(agencyId))
                    others.Add(other.UserId);
            }
        }
        return others.Count > 0 && (await lockouts.GetAbleToSignInAsync(others, cancellationToken)).Count > 0
            ? SuperUnlock.AnotherAdministratorCan
            : SuperUnlock.Allowed;
    }

    private IReadOnlySet<Guid> Reach(UserRoleAccount account) => UserRoleAssignmentRule.Reach(roles, organization, account);
}
