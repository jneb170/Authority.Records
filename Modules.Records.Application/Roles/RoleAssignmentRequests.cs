using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Giving somebody a role in the active agency for dates, and ending, revoking or cancelling it (roadmap 1.3R PR 5b, R11 and R13):
/// the one copy of who may, for the four requests that do. The rules are <see cref="UserRoleAssignmentRule"/>'s, as for the standing
/// roles <see cref="UserRoleAssignment"/> gives, asked of this agency alone and over the assignment's own days; the rules of the
/// dates themselves are the store's (<see cref="IRoleAssignments"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>To give</b>: a person the caller manages who belongs to the agency; not a demo account while the demo runs; not oneself (D27);
/// a role of the agency's that is not retired; every permission of it held by the caller on every day it is given for (D37),
/// restricted access aside, which is refused where the agency enforces <see cref="SeparationRules.UserAdminRestricted"/> and
/// recorded where it warns; no conflict of duties added on any day; and restricted access confirmed in the request (R10).
/// </para>
/// <para>
/// <b>To end, revoke or cancel</b>: such a person, not oneself, whose roles in the agency, today or later, grant nothing the caller
/// does not hold there (the owner's ruling of 13 December, about 16:09, Q2, #706).
/// </para>
/// <para>
/// Nor when that leaves the agency with no administrator on a day, today or later (R14, <see cref="LastAdministratorRule"/>). A role
/// given takes nobody away, whatever its last day, so it is not asked then.
/// </para>
/// </remarks>
public sealed class RoleAssignmentRequests(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserAccountAdministration users,
    IUserRoleStore store,
    IRoleAssignments assignments,
    UserRoleAssignment rules,
    LastAdministratorRule administrators,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    IUserOrganization organization)
{
    /// <summary>An assignment the active agency does not have, or whose person the caller does not manage: a 404 over HTTP.</summary>
    internal const string NotFound = "Role assignment not found.";

    /// <summary>
    /// Gives <paramref name="role"/> to <paramref name="userId"/> in the active agency from <paramref name="startsOn"/> to
    /// <paramref name="endsOn"/>, for good when null.
    /// </summary>
    public async Task<RoleAssignmentDetails> GiveAsync(
        Guid userId, string role, DateOnly startsOn, DateOnly? endsOn, bool confirmRestrictedAccess, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        // In the turn every save of a role or of a person's roles takes, so none of them passes a check on another's old state.
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);

        var user = await FindUserAsync(agencyId, userId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        await ThrowIfNotTheirsToChangeAsync(userId);

        // One of the agency's roles, its own included, and one that grants something now.
        var row = await FindRoleAsync(agencyId, role, cancellationToken);
        var held = RoleGrants.Held(role, row);

        // The days first, so nobody is asked to confirm what can't be given.
        var today = organization.TodayIn(agencyId);
        var given = new NewRoleAssignment(agencyId, userId, role, startsOn, endsOn);
        await assignments.CheckDaysAsync(given, today, cancellationToken);

        var (caller, reach) = await rules.CallerAsync(cancellationToken);
        IReadOnlyList<(string Role, Guid AgencyId)> grants = [(role, agencyId)];
        RoleDays Days(Guid _) => new(startsOn, endsOn);
        if (UserRoleAssignmentRule.Refusal(roles, organization, caller, reach, grants, Days, inOneAgency: true) is { } refusal)
            throw new UnauthorizedAccessException(refusal);
        await rules.ThrowIfRestrictedAccessEnforcedAsync(caller, grants, RestrictedAccessGrant.RoleGiven, cancellationToken, Days);
        await rules.ThrowIfConflictsAsync(
            user, user with { Assignments = [.. user.Assignments, new AssignedRole(agencyId, role, startsOn, endsOn)] }, cancellationToken);

        // Asked last, after every refusal a confirmation could not lift (R10): for all the role holds, whatever the person already has.
        var confirmed = await RestrictedAccessConfirmation.RequireAsync(
            db, agencyId, RestrictedAccessConfirmation.Needed(modules, agencyId, held), confirmRestrictedAccess, cancellationToken);
        await rules.RecordRestrictedAccessGivenAsync(caller, userId, grants, RestrictedAccessGrant.RoleGiven, cancellationToken, Days);

        return await assignments.GiveAsync(
            given, new RoleAssignmentChange(tenant.GetUserId(), today, new RoleAssignmentNote(roles.NameOf(agencyId, role), confirmed)),
            cancellationToken);
    }

    /// <summary>Makes <paramref name="endsOn"/> the assignment's last day: today or later, and never later than it is.</summary>
    public Task<RoleAssignmentDetails> EndAsync(Guid assignmentId, DateOnly endsOn, long expectedVersion, CancellationToken cancellationToken) =>
        TakeAsync(assignmentId, (agencyId, change) =>
            assignments.EndAsync(agencyId, assignmentId, expectedVersion, endsOn, change, cancellationToken), cancellationToken);

    /// <summary>Stops the assignment at once.</summary>
    public Task<RoleAssignmentDetails> RevokeAsync(Guid assignmentId, long expectedVersion, CancellationToken cancellationToken) =>
        TakeAsync(assignmentId, (agencyId, change) =>
            assignments.RevokeAsync(agencyId, assignmentId, expectedVersion, change, cancellationToken), cancellationToken);

    /// <summary>Calls the assignment off, before it starts or on the day it does.</summary>
    public Task<RoleAssignmentDetails> CancelAsync(Guid assignmentId, long expectedVersion, CancellationToken cancellationToken) =>
        TakeAsync(assignmentId, (agencyId, change) =>
            assignments.CancelAsync(agencyId, assignmentId, expectedVersion, change, cancellationToken), cancellationToken);

    private async Task<RoleAssignmentDetails> TakeAsync(
        Guid assignmentId, Func<Guid, RoleAssignmentChange, Task<RoleAssignmentDetails>> take, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);

        if (await assignments.FindAsync(agencyId, assignmentId, cancellationToken) is not { } assignment
            || await FindUserAsync(agencyId, assignment.UserId, cancellationToken) is not { } user)
            throw new InvalidOperationException(NotFound);
        await ThrowIfNotTheirsToChangeAsync(assignment.UserId);
        await rules.ThrowIfHoldsMoreInAsync(user, [agencyId], UserRoleAssignmentRule.HoldsMoreAssignmentEnded, cancellationToken);

        // Somebody has one role at most once on any day, so its first day tells this assignment from their others.
        var others = user.Assignments
            .Where(a => (a.AgencyId, a.Role, a.StartsOn) != (agencyId, assignment.Role, assignment.StartsOn))
            .ToList();
        return await take(agencyId, new RoleAssignmentChange(
            tenant.GetUserId(), organization.TodayIn(agencyId), new RoleAssignmentNote(roles.NameOf(agencyId, assignment.Role), []))
        {
            Allow = left => administrators.ThrowIfLeftWithoutAsync(
                user, user with { Assignments = left is null ? others : [.. others, left] }, cancellationToken),
        });
    }

    /// <summary>
    /// The person as the role rules read them, when the caller manages them and they belong to the agency; null for anybody else, so
    /// an answer never tells who exists elsewhere.
    /// </summary>
    public async Task<UserRoleAccount?> FindUserAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken) =>
        await users.FindManageableAsync(userId) is not null
        && await store.FindAsync(userId, cancellationToken) is { } user && user.Agencies.Contains(agencyId)
            ? user
            : null;

    private async Task ThrowIfNotTheirsToChangeAsync(Guid userId)
    {
        if (await users.IsProtectedDemoAccountAsync(userId))
            throw new DemoAccountRefusedException(UserAccountRefusals.DemoAccountRolesNotChanged);
        rules.ThrowIfOwnAccount(userId, UserRoleAssignmentRule.OwnRoles);
    }

    private async Task<Domain.Entities.AgencyRole?> FindRoleAsync(Guid agencyId, string role, CancellationToken cancellationToken)
    {
        try
        {
            return await AgencyRoleWriter.FindAsync(db, agencyId, role, expectedVersion: null, cancellationToken, refuseRetired: true);
        }
        catch (InvalidOperationException missing) when (missing.Message == AgencyRoleWriter.RoleNotFound)
        {
            // The body's, not the address's: the person is there.
            throw new ValidationException([new ValidationFailure("Role", "This is not one of the agency's roles.")
            {
                ErrorCode = UserRoleAssignmentRule.UnknownRoleCode,
            }]);
        }
    }
}
