namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The dated role assignments of an agency's people (roadmap 1.3R PR 5b, R11), over the accounts store, as
/// <see cref="IUserRoleStore"/> is over their standing roles. Each member that names an assignment takes the agency too: the
/// accounts have no tenant filter, so another agency's assignment is not found. It keeps the rules of the dates; who may give,
/// end or withdraw a role is the requests' (<c>RoleAssignmentRequests</c>).
/// </summary>
public interface IRoleAssignments
{
    /// <summary>Every assignment of <paramref name="userId"/> in <paramref name="agencyId"/>, those over included, latest start first.</summary>
    Task<IReadOnlyList<RoleAssignmentDetails>> OfUserAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>The assignment, or null when <paramref name="agencyId"/> has none with that id.</summary>
    Task<RoleAssignmentDetails?> FindAsync(Guid agencyId, Guid assignmentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Who holds <paramref name="role"/> in <paramref name="agencyId"/> on <paramref name="on"/>, and how: a standing role, an
    /// assignment that covers the day, or both, which is two entries. Accounts of the agency, active or not; a demo visitor's is
    /// left out, as from every list of people.
    /// </summary>
    Task<IReadOnlyList<RoleHolding>> HoldersAsync(Guid agencyId, string role, DateOnly on, CancellationToken cancellationToken = default);

    /// <summary>
    /// The role keys the assignments of <paramref name="agencyId"/> name, whatever became of them. The demo's reset empties the
    /// agency's roles and keeps the accounts, so a key read here is used although no role has it: a new role that took it would
    /// be held at once by whoever held the old one (R1).
    /// </summary>
    Task<IReadOnlySet<string>> KeysNamedAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refuses, as <see cref="GiveAsync"/> would, days that cannot be given (a start before <paramref name="today"/>, an end before
    /// the start, days on which the same person already has the role by an assignment). Writes nothing: asked before anybody is
    /// asked to confirm what the role opens, and before a warning is recorded.
    /// </summary>
    Task CheckDaysAsync(NewRoleAssignment assignment, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>Gives the role; refused when an assignment of it to the same person already covers one of the days.</summary>
    Task<RoleAssignmentDetails> GiveAsync(NewRoleAssignment assignment, RoleAssignmentChange change, CancellationToken cancellationToken = default);

    /// <summary>Makes <paramref name="endsOn"/> the assignment's last day.</summary>
    Task<RoleAssignmentDetails> EndAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, DateOnly endsOn, RoleAssignmentChange change, CancellationToken cancellationToken = default);

    /// <summary>Stops the assignment now.</summary>
    Task<RoleAssignmentDetails> RevokeAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change, CancellationToken cancellationToken = default);

    /// <summary>Calls the assignment off, before it starts or on the day it does.</summary>
    Task<RoleAssignmentDetails> CancelAsync(
        Guid agencyId, Guid assignmentId, long expectedVersion, RoleAssignmentChange change, CancellationToken cancellationToken = default);
}

/// <summary>A role to give somebody in an agency from <paramref name="StartsOn"/> to <paramref name="EndsOn"/>, for good when null.</summary>
public sealed record NewRoleAssignment(Guid AgencyId, Guid UserId, string Role, DateOnly StartsOn, DateOnly? EndsOn);

/// <summary>Who changes an assignment and on which day of the agency, and what the change's audit row says of the role.</summary>
public sealed record RoleAssignmentChange(Guid ByUserId, DateOnly Today, RoleAssignmentNote Note)
{
    /// <summary>
    /// Asked before an end, a revocation or a cancellation is saved, once the rules of the dates allow it, with what is left of the
    /// assignment: null when it grants nothing any more. It throws to refuse, and then nothing is saved. A role given asks nobody.
    /// </summary>
    public Func<AssignedRole?, Task>? Allow { get; init; }
}

/// <summary>What an assignment's audit row says that its columns do not.</summary>
/// <param name="RoleName">The agency's name for the role, beside its key.</param>
/// <param name="Confirmed">The restricted access the request confirmed (R10); empty when it needed none.</param>
public sealed record RoleAssignmentNote(string RoleName, IReadOnlyList<string> Confirmed);

/// <summary>One assignment as stored.</summary>
/// <param name="EndedByUserId">Who last set the last day nearer; null when nobody did.</param>
public sealed record RoleAssignmentDetails(
    Guid Id,
    Guid UserId,
    string Role,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    Guid AssignedByUserId,
    DateTime AssignedAtUtc,
    Guid? EndedByUserId,
    DateTime? EndedAtUtc,
    Guid? RevokedByUserId,
    DateTime? RevokedAtUtc,
    Guid? CancelledByUserId,
    DateTime? CancelledAtUtc,
    long Version);

/// <summary>One way somebody holds a role on a day: a standing role when <paramref name="AssignmentId"/> is null, otherwise by that assignment.</summary>
/// <param name="Name">First and last name; null for an account with none set, never its email, which only <c>admin.users</c> reads.</param>
public sealed record RoleHolding(Guid UserId, string? Name, bool IsActive, Guid? AssignmentId, DateOnly? StartsOn, DateOnly? EndsOn);
