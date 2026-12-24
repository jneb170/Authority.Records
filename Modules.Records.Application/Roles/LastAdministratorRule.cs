using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The last-administrator rule (roadmap 1.3 PR 7b, with 1.3R's R14 definition, so that 1.3R PR 5b extends this file and does
/// not write a second rule): an agency keeps at least one administrator. An administrator of an agency is an active member
/// of it with a home agency (so not a jurisdiction admin, whom only Super manages, and who would otherwise let the agency
/// lose all its own administrators) who holds both <c>admin.users</c> and <c>admin.roles</c> there by their standing roles, as
/// stored and before module switches and unit limits (D37's "holds", <see cref="IAgencyRolePermissions.GrantedBy"/>).
/// </summary>
/// <remarks>
/// <para>
/// Checked today only, on the paths 1.3 PR 7b builds (the owner's ruling of 13 December, #702): taking a role away
/// (<c>SetUserRolesCommand</c>, and the update request through it), deactivating and deleting a user, and a Super user's role
/// removal or deactivation through the user service (the classic Super pages); and, since 1.3R PR 5b-1, taking a user out of an
/// agency by the update request. A standing role is
/// global and an account is active or deleted for every agency at once, so each agency the user belongs to is checked, not
/// only the one the caller works in. A change of a user's agencies by a Super user, a change of a role's
/// grants, a reset (Super's included), dates, and an advisory lock in the accounts database are 1.3R PR 5b-2's.
/// </para>
/// <para>
/// Until then the checks and writes the rule covers run one at a time in this process (<see cref="SerializeAsync"/>), so two
/// administrators cannot take each other's access away at once on the one instance the demo runs; 1.3R PR 5b-2's lock
/// serialises them across instances.
/// </para>
/// <para>
/// <b>Standing roles alone make an administrator here</b> until 1.3R PR 5b-2 brings the dates (the owner's ruling of 9 December):
/// one who holds the roles by an assignment does not count. So the last standing administrator is never removed on the strength of
/// somebody whose own access ends on a date, and any assignment can end, be revoked or be cancelled at once without a check here,
/// since an agency that had an administrator still has a standing one.
/// </para>
/// </remarks>
public static class LastAdministratorRule
{
    /// <summary>The refusal's code, in a refusal returned as a code and text.</summary>
    public const string Code = "LastAdministrator";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Whether <paramref name="account"/> is an administrator of <paramref name="agencyId"/>; false for none (a deleted
    /// account).
    /// </summary>
    public static bool IsAdministrator(IAgencyRolePermissions roles, Guid agencyId, UserRoleAccount? account)
    {
        if (account is not { IsActive: true } || account.HomeAgencyId == Guid.Empty || !account.Agencies.Contains(agencyId))
            return false;
        var held = roles.GrantedBy(agencyId, role => account.IsInStandingRole(agencyId, role));
        return held.Contains(Permissions.AdminUsers) && held.Contains(Permissions.AdminRoles);
    }

    /// <summary>
    /// The agencies <paramref name="before"/> is an administrator of that a change to <paramref name="after"/> (null: the
    /// account deleted) would leave with none, in the order of <paramref name="before"/>'s agencies.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> AgenciesLeftWithoutAsync(
        IUserRoleStore store, IAgencyRolePermissions roles, UserRoleAccount before, UserRoleAccount? after,
        CancellationToken cancellationToken)
    {
        var left = new List<Guid>();
        foreach (var agencyId in before.Agencies)
        {
            if (!IsAdministrator(roles, agencyId, before) || IsAdministrator(roles, agencyId, after))
                continue;
            var accounts = await store.GetAgencyAccountsAsync(agencyId, cancellationToken);
            if (!accounts.Any(a => a.UserId != before.UserId && IsAdministrator(roles, agencyId, a)))
                left.Add(agencyId);
        }
        return left;
    }

    /// <summary>
    /// Throws <see cref="LastAdministratorRefusedException"/>, naming the agencies, when the change from
    /// <paramref name="before"/> to <paramref name="after"/> leaves an agency with no administrator; returns otherwise.
    /// </summary>
    public static async Task ThrowIfLeftWithoutAsync(
        IUserRoleStore store, IAgencyRolePermissions roles, IAgencyDirectory agencies, UserRoleAccount before,
        UserRoleAccount? after, CancellationToken cancellationToken)
    {
        var left = await AgenciesLeftWithoutAsync(store, roles, before, after, cancellationToken);
        if (left.Count == 0)
            return;

        var names = new List<string>();
        foreach (var agencyId in left)
            names.Add((await agencies.FindAsync(agencyId, cancellationToken))?.Name is { Length: > 0 } name ? name : "One of their agencies");
        throw new LastAdministratorRefusedException(Message(names));
    }

    /// <summary>The refusal's text, naming the agencies the change would leave with no administrator.</summary>
    public static string Message(IReadOnlyList<string> agencyNames) =>
        $"{string.Join(", ", agencyNames)} would be left with no administrator (an active user of the agency, with a home agency, "
        + "who holds admin.users and admin.roles there), so nothing was changed. Make another user an administrator there first.";

    /// <summary>
    /// Runs the checks and writes the rule covers one at a time in this process, until 1.3R PR 5b-2's lock in the accounts
    /// database: dispose the result when the write is done. The separation checks of roadmap 1.3 PR 7c share it: every role
    /// save (<c>AgencyRoleWriter</c>, the configuration import) and every user save that gives roles (the create, update and
    /// role requests), so a role change and a user's roles never pass the check on each other's old state; and the module
    /// changes and the changes of a setting whose move is checked (1.3R PR 4a), so two modules switched on at once don't each miss
    /// what the other opens. Never taken twice on one path: it is not re-entrant.
    /// </summary>
    public static async Task<IDisposable> SerializeAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        return new Release();
    }

    private sealed class Release : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                Gate.Release();
        }
    }
}

/// <summary>
/// A change refused because it would leave an agency with no administrator (<see cref="LastAdministratorRule"/>).
/// <c>/api/v1</c> answers 409 with the problem code <see cref="Code"/>: the change is valid, the agency's state refuses it.
/// </summary>
public sealed class LastAdministratorRefusedException(string message) : InvalidOperationException(message)
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "last-administrator";
}
