using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Cases;

/// <summary>
/// A case is never deleted on its own: it follows its incident (roadmap 1.3, D30). A case on a deleted incident is
/// visible only to a user who may see deleted incidents (<see cref="RecordAccess.CanSeeDeletedIncidents"/>), and is not
/// found for anyone else, by id, by the incident's number and by every command. Queues and counts leave it out for
/// everyone already (<see cref="CaseReadModelQueries.Listed"/>).
/// <para>
/// A restricted case is covered by the unit it is assigned to as well as by its incident's (owner, 6 December 2026,
/// 15:41 UTC), so a reader of the case may not see its incident: whether that incident is deleted is read to decide, and
/// what prints or changes the incident itself refuses such a reader (<see cref="EnsureIncidentSeenAsync"/>), as does
/// naming themselves to the case or a task on it (<see cref="EnsureNotSelfGrantedAsync"/>).
/// </para>
/// </summary>
internal static class CaseVisibility
{
    /// <summary>True when the case's incident is deleted and the reader may not see deleted incidents.</summary>
    public static async Task<bool> IsHiddenAsDeletedAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => !db.Access.CanSeeDeletedIncidents
           // Read to decide: a reader of the case may not see its incident, and its deletion must still hide the case.
           && await db.Incidents.ReadToDecide(db.Access)
               .AnyAsync(i => i.Id == incidentId && i.IsDeleted, cancellationToken);

    /// <summary>Those of <paramref name="caseIds"/> that are hidden as <see cref="IsHiddenAsDeletedAsync"/> says, for a read of many cases at once.</summary>
    public static async Task<HashSet<Guid>> HiddenAsDeletedAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> caseIds, CancellationToken cancellationToken)
        => access.CanSeeDeletedIncidents || caseIds.Count == 0
            ? []
            // Read to decide, which reads the deleted incidents too: it lifts their filters for the whole query.
            : await db.Cases.ReadToDecide(access)
                .Where(c => caseIds.Contains(c.Id) && db.Incidents.Any(i => i.Id == c.IncidentId && i.IsDeleted))
                .Select(c => c.Id).ToHashSetAsync(cancellationToken);

    /// <summary>
    /// Refuses <paramref name="what"/> (a sentence's subject, such as "Filing this case") to a reader of the case who may not
    /// see its incident, naming why, where the work prints the incident's facts or changes the incident: a reader covered
    /// only by the unit the case is assigned to. Not a "not found": they see the case. Lets everything else through,
    /// a missing incident included, for the caller's own checks.
    /// </summary>
    public static async Task EnsureIncidentSeenAsync(
        IApplicationDbContext db, Guid incidentId, string what, CancellationToken cancellationToken)
    {
        if (await IsIncidentHiddenAsync(db, incidentId, cancellationToken))
            throw new UnauthorizedAccessException(
                $"{what} needs sight of the case's incident, which is restricted from you: you see the case through the unit it is "
                + "assigned to. Ask the case's investigator, or someone who may see the incident.");
    }

    /// <summary>
    /// Refuses a reader of the case who may not see its incident naming themselves its investigator or a task's assignee
    /// (<paramref name="what"/>, such as "Assigning this case to yourself"): either writes an investigator or task-assignee
    /// grant that opens the incident to them (owner, 7 December 2026, on #572). Naming a colleague stays the unit's
    /// workflow, and anyone who may see the incident names whom they like.
    /// </summary>
    public static async Task EnsureNotSelfGrantedAsync(
        IApplicationDbContext db, Guid incidentId, Guid assigneeUserId, Guid callerUserId, string what,
        CancellationToken cancellationToken)
    {
        if (assigneeUserId == callerUserId && await IsIncidentHiddenAsync(db, incidentId, cancellationToken))
            throw new UnauthorizedAccessException(
                $"{what} would open the case's incident to you, which is restricted from you: you see the case through the unit "
                + "it is assigned to. Choose someone else, or ask a supervisor who may see the incident.");
    }

    /// <summary>
    /// True when the case's incident exists in the reader's agency (deleted or not) but its Visibility filter hides it from
    /// them: a reader covered only by the unit the case is assigned to. Read to decide; false for a missing incident.
    /// </summary>
    public static async Task<bool> IsIncidentHiddenAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => !await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AnyAsync(i => i.Id == incidentId, cancellationToken)
           && await db.Incidents.ReadToDecide(db.Access).AnyAsync(i => i.Id == incidentId, cancellationToken);
}
