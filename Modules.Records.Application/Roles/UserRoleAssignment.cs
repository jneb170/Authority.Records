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
/// removals first. These are the standing roles, held for good in every agency of the user's: one given for dates in one agency is
/// <c>RoleAssignmentRequests</c>' (roadmap 1.3R PR 5b), which checks it by the same rules. The last-administrator rule is the caller's to apply between the two, with the account as it will be
/// after the whole save (<see cref="LastAdministratorRule"/>). Every request that writes a user's roles checks through
/// <see cref="CheckAsync"/>, so its refusals of a demo account's roles and of a role taken away from a user who holds more
/// (the owner's ruling of 13 December, about 14:29, #705) hold on each of them, and so do the agency's separation rules
/// (roadmap 1.3 PR 7c, D27, <see cref="ISeparationOfDuties"/>): under <see cref="SeparationRules.UserAdminRestricted"/>'s
/// Enforce a grant of restricted access the caller does not hold is refused rather than recorded, and no user is left
/// holding both sides of a rule an agency of theirs enforces.
/// </remarks>
public sealed class UserRoleAssignment(
    IUserRoleStore store,
    IUserAccountAdministration users,
    IAgencyRolePermissions roles,
    IUserOrganization organization,
    ITenantProvider tenant,
    IAuditWriter auditWriter,
    IAuditOrigin origin,
    ISeparationOfDuties separation,
    ILogger<UserRoleAssignment> logger)
{
    /// <summary>
    /// The caller as stored, or null when the store has no account for them, and the agencies user administration reaches
    /// for them: those of their agencies where their roles grant <c>admin.users</c> (Q1, <see cref="UserRoleAssignmentRule.Reach"/>).
    /// </summary>
    public Task<(UserRoleAccount? Caller, IReadOnlySet<Guid> Reach)> CallerAsync(CancellationToken cancellationToken) =>
        CallerJoiningAsync(joining: null, cancellationToken);

    /// <summary>As <see cref="CallerAsync"/>, the caller taken as a member of <paramref name="joining"/> too, where one is given.</summary>
    private async Task<(UserRoleAccount? Caller, IReadOnlySet<Guid> Reach)> CallerJoiningAsync(Guid? joining, CancellationToken cancellationToken)
    {
        var caller = await store.FindAsync(tenant.GetUserId(), cancellationToken);
        if (joining is { } agency && caller is not null && !caller.Agencies.Contains(agency))
            caller = caller with { Agencies = [.. caller.Agencies, agency] };
        return (caller, UserRoleAssignmentRule.Reach(roles, organization, caller));
    }

    /// <summary>
    /// Checks changing <paramref name="user"/>'s roles to <paramref name="desired"/>, which take effect in
    /// <paramref name="agenciesAfter"/> (the agencies the user will belong to), and throws the refusal: no change of a demo
    /// account's roles while the demo runs (403 <c>DemoAccount</c>); nobody changes their own roles (D27); only the agency
    /// roles, spelled exactly; a role added only where the caller reaches and holds every permission it grants (D37, Q1); a
    /// role taken away only from a user whose roles grant, in each of the agencies they belong to now, nothing the caller does
    /// not hold there (Q2's comparison, restricted access aside; the owner's ruling of 13 December, about 14:29, #705); and,
    /// where an agency enforces them (roadmap 1.3 PR 7c), no restricted access given that the caller does not hold and no
    /// conflict of duties added (<see cref="SeparationOfDutiesRefusedException"/>, 403). Writes nothing. The last-administrator
    /// rule is the caller's (<see cref="LastAdministratorRule"/>).
    /// </summary>
    public Task<UserRoleChange> CheckAsync(
        UserRoleAccount user, IReadOnlyCollection<string> desired, IReadOnlyCollection<Guid> agenciesAfter,
        CancellationToken cancellationToken) =>
        CheckJoiningAsync(user, desired, agenciesAfter, joining: null, cancellationToken);

    /// <summary>
    /// Whether the caller will be able to give <paramref name="desired"/> to the first administrator of <paramref name="agencyId"/>,
    /// an agency about to be made with the caller as a member (roadmap 1.5 PR 9): the check of <see cref="CheckAsync"/>, the
    /// caller taken as that member already, so a refusal is known before the agency exists. It lets nothing be given: the
    /// roles are checked again, against the caller's membership as stored, when the account is opened.
    /// </summary>
    public Task CheckForNewAgencyAsync(Guid agencyId, IReadOnlyCollection<string> desired, CancellationToken cancellationToken) =>
        CheckJoiningAsync(
            new UserRoleAccount(Guid.Empty, tenant.GetJurisdictionId(), agencyId, IsActive: true, [], [agencyId]),
            desired, [agencyId], joining: agencyId, cancellationToken);

    private async Task<UserRoleChange> CheckJoiningAsync(
        UserRoleAccount user, IReadOnlyCollection<string> desired, IReadOnlyCollection<Guid> agenciesAfter, Guid? joining,
        CancellationToken cancellationToken)
    {
        var add = desired.Except(user.Roles, StringComparer.Ordinal).ToList();
        var remove = user.Roles.Except(desired, StringComparer.Ordinal).ToList();
        if (add.Count == 0 && remove.Count == 0)
            return new UserRoleChange(user, [], [], [], null);

        // A demo account's roles are what its visitors sign in with (the shared account's, every visitor's); an account not
        // made yet (a create's first check, Guid.Empty) is none, and the create's second check covers the account it made.
        if (user.UserId != Guid.Empty && await users.IsProtectedDemoAccountAsync(user.UserId))
            throw new DemoAccountRefusedException(UserAccountRefusals.DemoAccountRolesNotChanged);
        if (user.UserId == tenant.GetUserId())
            Refuse(UserRoleAssignmentRule.OwnRolesCode, UserRoleAssignmentRule.OwnRoles);
        if (UserRoleAssignmentRule.UnknownRoles(add) is { Count: > 0 } unknown)
            Refuse(UserRoleAssignmentRule.UnknownRoleCode, $"These are not roles a user can be given: {string.Join(", ", unknown)}.");

        var (caller, reach) = await CallerJoiningAsync(joining, cancellationToken);
        var agencies = agenciesAfter.Where(a => a != Guid.Empty).Distinct().ToList();
        var grants = add.SelectMany(role => agencies.Select(agency => (role, agency))).ToList();
        if (UserRoleAssignmentRule.Refusal(roles, organization, caller, reach, grants, RoleDays.ForGood(organization)) is { } refusal)
            Refuse(UserRoleAssignmentRule.RoleNotHeldCode, refusal);

        // A role taken away is held to Q2's comparison over every role the user holds now, in every agency they belong to now
        // (a role is global, so it stops acting in each): one the caller does not reach, or where the user's roles grant what
        // the caller's do not, refuses it, restricted access aside (D27) as for a deactivation.
        if (remove.Count > 0 && UserRoleAssignmentRule.HoldsMoreThanCaller(roles, organization, caller, reach, user))
            Refuse(UserRoleAssignmentRule.HoldsMoreCode, UserRoleAssignmentRule.HoldsMoreRoleTakenAway);

        // The agency's separation rules (PR 7c): restricted access the caller does not hold is refused where the agency
        // enforces user-admin-restricted (Warn records it in ApplyAsync), and so is a conflict the change adds to.
        await ThrowIfRestrictedAccessEnforcedAsync(caller, grants, RestrictedAccessGrant.RoleGiven, cancellationToken);
        var change = new UserRoleChange(user, add, remove, grants, caller);
        await separation.ThrowIfUserChangeConflictsAsync(user, change.After with { Agencies = agencies }, cancellationToken);
        return change;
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

        await RecordRestrictedAccessGivenAsync(change.Caller, change.User.UserId, change.Grants, RestrictedAccessGrant.RoleGiven, cancellationToken);

        UserAccountRefusals.ThrowIfAny(
            await store.SetRolesAsync(change.User.UserId, change.Remove, change.Add, cancellationToken),
            UserAccountRefusals.OutsideAgency.IsTheUsers);
    }

    /// <summary>
    /// Refuses deactivating or deleting <paramref name="user"/> with <paramref name="message"/> when their roles grant more than
    /// the caller holds in their agencies (the owner's ruling of 13 December, Q2, #702), restricted access aside as in the
    /// account-takeover rule (D27), so an administrator who does not hold restricted access can still end a records clerk's account.
    /// </summary>
    public async Task ThrowIfHoldsMoreAsync(UserRoleAccount user, string message, CancellationToken cancellationToken)
    {
        var (caller, reach) = await CallerAsync(cancellationToken);
        if (UserRoleAssignmentRule.HoldsMoreThanCaller(roles, organization, caller, reach, user))
            Refuse(UserRoleAssignmentRule.HoldsMoreCode, message);
    }

    /// <summary>
    /// Refuses reactivating <paramref name="user"/> as resetting their sign-in is (the owner's ruling of 13 December, about 14:29,
    /// #705): it gives back everything their roles grant, so somebody who holds that only until a date does not give it back
    /// to an administrator.
    /// </summary>
    public async Task ThrowIfReactivatesMoreAsync(UserRoleAccount user, CancellationToken cancellationToken)
    {
        var (caller, reach) = await CallerAsync(cancellationToken);
        if (UserRoleAssignmentRule.RefusesAccountTakeover(roles, organization, caller, reach, user))
            Refuse(UserRoleAssignmentRule.HoldsMoreCode, UserRoleAssignmentRule.HoldsMoreReactivated);
    }

    /// <summary>
    /// As <see cref="ThrowIfHoldsMoreAsync"/>, comparing what they hold in <paramref name="agencies"/> alone: taking a user out of
    /// one, or ending a role assigned to them there (the owner's ruling of 13 December, about 16:09, Q1 and Q2, #706).
    /// </summary>
    public Task ThrowIfHoldsMoreInAsync(
        UserRoleAccount user, IReadOnlyCollection<Guid> agencies, string message, CancellationToken cancellationToken) =>
        ThrowIfHoldsMoreAsync(user with { Agencies = user.Agencies.Where(agencies.Contains).ToList() }, message, cancellationToken);

    /// <summary>
    /// Refuses <paramref name="grants"/> (each a role and an agency where it would take effect) where the agency enforces
    /// <see cref="SeparationRules.UserAdminRestricted"/> and they give restricted access the caller does not hold there (403,
    /// <see cref="SeparationOfDutiesRefusedException"/>). Writes nothing. <paramref name="caller"/> is the caller as stored
    /// (<see cref="CallerAsync"/>).
    /// </summary>
    /// <param name="days">The days a role is assigned for; null, for good, for a standing role, a reset or a reactivation.</param>
    public async Task ThrowIfRestrictedAccessEnforcedAsync(
        UserRoleAccount? caller, IReadOnlyCollection<(string Role, Guid AgencyId)> grants, RestrictedAccessGrant kind,
        CancellationToken cancellationToken, Func<Guid, RoleDays>? days = null)
    {
        if (await RestrictedAccessGivenAudit.EnforcedRefusalAsync(
                roles, separation, caller, grants, kind, days ?? RoleDays.ForGood(organization), cancellationToken)
            is { } refused)
            throw refused;
    }

    /// <summary>
    /// Records <paramref name="grants"/> to <paramref name="userId"/> with the warning row of restricted access given where the
    /// agency's mode is Warn (<see cref="RestrictedAccessGivenAudit"/>), before anything is saved; refused where it enforces
    /// the rule (403) or when a row cannot be written (503 <c>audit-unavailable</c>), and then nothing may be saved.
    /// </summary>
    /// <param name="days">The days a role is assigned for; null, for good, for a standing role, a reset or a reactivation.</param>
    public async Task RecordRestrictedAccessGivenAsync(
        UserRoleAccount? caller, Guid userId, IReadOnlyCollection<(string Role, Guid AgencyId)> grants, RestrictedAccessGrant kind,
        CancellationToken cancellationToken, Func<Guid, RoleDays>? days = null)
    {
        if (await RestrictedAccessGivenAudit.WriteAsync(
                auditWriter, roles, separation, caller, (tenant.GetJurisdictionId(), tenant.GetUserId()), origin,
                userId.ToString("D"), grants, kind, days ?? RoleDays.ForGood(organization), logger, cancellationToken) is { } refused)
            throw refused;
    }

    /// <summary>
    /// Refuses a change of a user's account from <paramref name="before"/> to <paramref name="after"/> (roles, agencies, active)
    /// that adds to a conflict of duties an agency of theirs enforces (roadmap 1.3 PR 7c). Writes nothing.
    /// </summary>
    public Task ThrowIfConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken) =>
        separation.ThrowIfUserChangeConflictsAsync(before, after, cancellationToken);

    /// <summary>Refuses an act on the caller's own account (the owner's ruling of 13 December, Q6, #702) with <paramref name="message"/>.</summary>
    public void ThrowIfOwnAccount(Guid userId, string message)
    {
        if (userId == tenant.GetUserId())
            throw new UnauthorizedAccessException(message);
    }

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
