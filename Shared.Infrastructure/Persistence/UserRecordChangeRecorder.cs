using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Keeps each user's recent changes (<see cref="UserRecordChange"/>, roadmap 2.2) at save time, so the home page's "My
/// recent work" still lists a record the user changed after a colleague changes it. Every save passes here, as the
/// review freeze does, so no command can change a record without it being noted.
/// <list type="bullet">
/// <item>A change is what makes the user the record's "modified by" (<see cref="AuditInterceptor.IsEdit"/>): an edit of an
/// incident, arrest, citation or name record, its status included. Creating one is not noted, since the record names its
/// creator for good; taking, renewing or releasing its lock is not a change, and neither is reading it. Nor is a step of
/// an incident or arrest report's review (<see cref="IncidentReviewFreeze.IsReviewTransition"/>, <see cref="ArrestReviewFreeze.IsReviewTransition"/>): a submission is shown as one from
/// the review itself, and a reviewer has not changed what the report says. Nor is a change to another agency's incident,
/// arrest or citation (a name merge relinks every agency's records), which this agency's home page never shows.</item>
/// <item>One row per user, agency and record. A record the user has no row for gets one in the save's own write
/// (<see cref="NoteAsync"/>), so a save that fails adds none.</item>
/// <item>Once the save has succeeded (<see cref="CompleteAsync"/>), the rows of records the user changed before move
/// forward, and a save that added a row prunes the user's rows in the agency to the newest
/// <see cref="UserRecordChange.KeptPerUser"/>. Each is one statement, so the same user's other save, pruning the same
/// rows or deleting the row this one moves forward, makes neither fail.</item>
/// </list>
/// Saves with no signed-in user or no agency (backfills, rebuilds, lock cleanup) note nothing. The demo seeder signs in
/// as the demo admin, so its edits are noted as the admin's, as its stamps name the admin.
/// </summary>
internal static class UserRecordChangeRecorder
{
    /// <summary>What a save noted, for <see cref="CompleteAsync"/> once it has succeeded.</summary>
    /// <param name="RecordIds">Every record the save changed.</param>
    /// <param name="Stored">Of those, the ones the user already had a row for, to move forward.</param>
    /// <param name="AddsRows">Whether the save adds a row, so the user's rows may pass the limit.</param>
    internal sealed record Noted(Guid UserId, Guid AgencyId, DateTime NowUtc, IReadOnlyList<Guid> RecordIds, IReadOnlyList<Guid> Stored, bool AddsRows);

    private static string? RecordTypeOf(AggregateRoot record) => record switch
    {
        Incident => UserRecordChangeTypes.Incident,
        Arrest => UserRecordChangeTypes.Arrest,
        Citation => UserRecordChangeTypes.Citation,
        Name => UserRecordChangeTypes.Name,
        _ => null,
    };

    /// <summary>
    /// Before the save: finds the records it changes as the user's, and adds a row for each the user has none for, so the
    /// row is written with the change. Null when the save changes none.
    /// </summary>
    public static async Task<Noted?> NoteAsync(AppDbContext db, Guid? actorUserId, Guid? actorAgencyId, CancellationToken cancellationToken)
    {
        if (actorUserId is not { } actor || actorAgencyId is not { } agencyId)
            return null;

        var changed = new Dictionary<Guid, (string RecordType, Guid JurisdictionId)>();
        foreach (var entry in db.ChangeTracker.Entries<AggregateRoot>())
        {
            if (RecordTypeOf(entry.Entity) is { } recordType
                && entry.Entity is IMultiTenant record
                && !(entry.Entity is IAgencyOwned owned && owned.AgencyId != agencyId)
                && AuditInterceptor.IsEdit(entry)
                && !(entry.Entity is Incident incident && IncidentReviewFreeze.IsReviewTransition(incident))
                && !(entry.Entity is Arrest arrest && ArrestReviewFreeze.IsReviewTransition(arrest)))
            {
                changed[entry.Entity.Id] = (recordType, record.JurisdictionId);
            }
        }
        if (changed.Count == 0)
            return null;

        var set = db.Set<UserRecordChange>();
        var now = DateTime.UtcNow;
        var ids = changed.Keys.ToList();
        var stored = await set.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.UserId == actor && c.AgencyId == agencyId && ids.Contains(c.RecordId))
            .Select(c => c.RecordId)
            .ToListAsync(cancellationToken);

        foreach (var (recordId, (recordType, jurisdictionId)) in changed)
        {
            if (!stored.Contains(recordId))
                set.Add(new UserRecordChange(jurisdictionId, agencyId, actor, recordType, recordId, now));
        }

        // Two saves that both add a row for the same record cannot both commit: each changes the record under its row
        // version, as the review freeze's contributor rows count on.
        return new Noted(actor, agencyId, now, ids, stored, AddsRows: stored.Count < changed.Count);
    }

    /// <summary>
    /// After the save has succeeded: moves the user's rows for the records they changed before forward, then, if the save
    /// added a row, prunes their rows in the agency to the newest <see cref="UserRecordChange.KeptPerUser"/>. The rows of
    /// the save are the newest, so the user's other rows keep only the room they leave (none, when the save changed more
    /// records than the limit, until the user's next save that adds a row). Set-based statements, never tracked ones: a
    /// row the user's other save pruned meanwhile is simply not there to move forward, where a tracked update of it would
    /// fail as a concurrency conflict.
    /// </summary>
    public static async Task CompleteAsync(AppDbContext db, Noted noted, CancellationToken cancellationToken)
    {
        var set = db.Set<UserRecordChange>().IgnoreQueryFilters();
        var (actor, agencyId, now) = (noted.UserId, noted.AgencyId, noted.NowUtc);

        if (noted.Stored.Count > 0)
        {
            var stored = noted.Stored;
            await set
                .Where(c => c.UserId == actor && c.AgencyId == agencyId && stored.Contains(c.RecordId) && c.LastChangedAtUtc < now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.LastChangedAtUtc, now), cancellationToken);
        }

        if (!noted.AddsRows)
            return;
        var ids = noted.RecordIds;
        await set
            .Where(c => c.UserId == actor && c.AgencyId == agencyId && !ids.Contains(c.RecordId))
            .OrderByDescending(c => c.LastChangedAtUtc).ThenByDescending(c => c.Id)
            .Skip(Math.Max(0, UserRecordChange.KeptPerUser - ids.Count))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
