using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Giving and taking away a user's roles (roadmap 1.3 PR 7b), the one copy of <see cref="UserRoleAssignmentRule"/>'s grant
/// rules for agency administrators: <c>SetUserRolesCommand</c> calls it, and so do the create and update requests of user
/// administration for the roles they carry (the user service keeps the rest of the account). The caller is the request's
/// user, their roles and agencies read from the accounts store (<see cref="IUserRoleStore"/>), never from their sign-in
/// (D37), so an administrator whose roles were just taken away cannot go on giving them from an open session.
/// </summary>
/// <remarks>
/// A change is checked (<see cref="CheckAsync"/>) before anything is written and then applied (<see cref="ApplyAsync"/>):
/// the warning row of restricted access given first (D27's Warn mode; refused when it cannot be written), then the roles,
/// removals first. The last-administrator rule is the caller's to apply between the two, with the account as it will be
/// after the whole save (<see cref="LastAdministratorRule"/>).
/// </remarks>
public sealed class UserRoleAssignment(
    IUserRoleStore store,
    IAgencyRolePermissions roles,
    ITenantProvider tenant,
    IAuditWriter auditWriter,
    IAuditOrigin origin,
    ILogger<UserRoleAssignment> logger)
{
    /// <summary>
    /// The caller as stored, or null when the store has no account for them, and the agencies user administration reaches
    /// for them: those of their agencies where their roles grant <c>admin.users</c> (Q1, <see cref="UserRoleAssignmentRule.Reach"/>).
    /// </summary>
    public async Task<(UserRoleAccount? Caller, IReadOnlySet<Guid> Reach)> CallerAsync(CancellationToken cancellationToken)
    {
        var caller = await store.FindAsync(tenant.GetUserId(), cancellationToken);
        return (caller, caller is null ? new HashSet<Guid>() : UserRoleAssignmentRule.Reach(roles, caller.IsInRole, caller.Agencies));
    }

    /// <summary>
    /// Checks changing <paramref name="user"/>'s roles to <paramref name="desired"/>, which take effect in
    /// <paramref name="agenciesAfter"/> (the agencies the user will belong to), and throws the refusal: nobody changes their
    /// own roles (D27); only the agency roles, spelled exactly; a role added only where the caller reaches and holds every
    /// permission it grants (D37, Q1). Writes nothing. Taking a role away is not limited here (see
    /// <see cref="LastAdministratorRule"/>).
    /// </summary>
    public async Task<UserRoleChange> CheckAsync(
        UserRoleAccount user, IReadOnlyCollection<string> desired, IReadOnlyCollection<Guid> agenciesAfter,
        CancellationToken cancellationToken)
    {
        var add = desired.Except(user.Roles, StringComparer.Ordinal).ToList();
        var remove = user.Roles.Except(desired, StringComparer.Ordinal).ToList();
        if (add.Count == 0 && remove.Count == 0)
            return new UserRoleChange(user, [], [], [], null);

        if (user.UserId == tenant.GetUserId())
            Refuse(UserRoleAssignmentRule.OwnRolesCode, UserRoleAssignmentRule.OwnRoles);
        if (UserRoleAssignmentRule.UnknownRoles(add) is { Count: > 0 } unknown)
            Refuse(UserRoleAssignmentRule.UnknownRoleCode, $"These are not roles a user can be given: {string.Join(", ", unknown)}.");

        var (caller, reach) = await CallerAsync(cancellationToken);
        var agencies = agenciesAfter.Where(a => a != Guid.Empty).Distinct().ToList();
        var grants = add.SelectMany(role => agencies.Select(agency => (role, agency))).ToList();
        if (UserRoleAssignmentRule.Refusal(roles, IsInRole(caller), reach, grants) is { } refusal)
            Refuse(UserRoleAssignmentRule.RoleNotHeldCode, refusal);

        return new UserRoleChange(user, add, remove, grants, caller);
    }

    /// <summary>
    /// Writes a change <see cref="CheckAsync"/> allowed: the warning row of restricted access given first (refused, 503
    /// <c>audit-unavailable</c>, when it cannot be written, and then nothing is saved), then the roles, which ends the user's
    /// open sessions.
    /// </summary>
    public async Task ApplyAsync(UserRoleChange change, CancellationToken cancellationToken)
    {
        if (!change.IsChange)
            return;

        var notRecorded = await RestrictedAccessGivenAudit.WriteAsync(
            auditWriter, roles, IsInRole(change.Caller), (tenant.GetJurisdictionId(), tenant.GetUserId()), origin,
            change.User.UserId.ToString("D"), change.Grants, signInReset: false, logger);
        if (notRecorded is not null)
            throw new AuditUnavailableException(notRecorded);

        UserAccountRefusals.ThrowIfAny(
            await store.SetRolesAsync(change.User.UserId, change.Remove, change.Add, cancellationToken),
            UserAccountRefusals.OutsideAgency.IsTheUsers);
    }

    /// <summary>
    /// Refuses deactivating or deleting <paramref name="user"/> when their roles grant more than the caller holds in their
    /// agencies (the owner's ruling of 13 December, Q2, #702): the comparison of the account-takeover rule, restricted access
    /// aside as there (D27), so an administrator who does not hold restricted access can still end a records clerk's account.
    /// </summary>
    public async Task ThrowIfHoldsMoreAsync(UserRoleAccount user, CancellationToken cancellationToken)
    {
        var (caller, reach) = await CallerAsync(cancellationToken);
        if (UserRoleAssignmentRule.RefusesAccountTakeover(roles, IsInRole(caller), reach, user.Roles, user.Agencies))
            Refuse(UserRoleAssignmentRule.HoldsMoreCode, UserRoleAssignmentRule.HoldsMore);
    }

    /// <summary>Refuses an act on the caller's own account (the owner's ruling of 13 December, Q6, #702) with <paramref name="message"/>.</summary>
    public void ThrowIfOwnAccount(Guid userId, string message)
    {
        if (userId == tenant.GetUserId())
            throw new UnauthorizedAccessException(message);
    }

    private static Func<string, bool> IsInRole(UserRoleAccount? caller) => caller is null ? _ => false : caller.IsInRole;

    private static void Refuse(string code, string message) =>
        UserAccountRefusals.ThrowIfAny([new UserAccountRefusal(code, message)], UserAccountRefusals.OutsideAgency.IsTheBodys);
}

/// <summary>
/// A change of a user's roles that <see cref="UserRoleAssignment.CheckAsync"/> allowed: the roles to give and to take away,
/// each role given in each agency where it takes effect (<see cref="Grants"/>), and the caller as stored.
/// </summary>
public sealed record UserRoleChange(
    UserRoleAccount User,
    IReadOnlyList<string> Add,
    IReadOnlyList<string> Remove,
    IReadOnlyList<(string Role, Guid AgencyId)> Grants,
    UserRoleAccount? Caller)
{
    /// <summary>Whether anything changes.</summary>
    public bool IsChange => Add.Count > 0 || Remove.Count > 0;

    /// <summary>The account with its new roles.</summary>
    public UserRoleAccount After => User with
    {
        Roles = User.Roles.Except(Remove, StringComparer.Ordinal).Concat(Add).ToList(),
    };
}
