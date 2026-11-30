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
/// an incident report's review (<see cref="IncidentReviewFreeze.IsReviewTransition"/>): a submission is shown as one from
/// the review itself, and a reviewer has not changed what the report says.</item>
/// <item>One row per user, agency and record, its time moved forward in place, in the save's own transaction.</item>
/// <item>A save that adds a row prunes the user's rows in the agency to the newest <see cref="UserRecordChange.KeptPerUser"/>.</item>
/// </list>
/// Saves with no signed-in user or no agency (backfills, rebuilds, lock cleanup) note nothing. The demo seeder signs in
/// as the demo admin, so its edits are noted as the admin's, as its stamps name the admin.
/// </summary>
internal static class UserRecordChangeRecorder
{
    private static string? RecordTypeOf(AggregateRoot record) => record switch
    {
        Incident => UserRecordChangeTypes.Incident,
        Arrest => UserRecordChangeTypes.Arrest,
        Citation => UserRecordChangeTypes.Citation,
        Name => UserRecordChangeTypes.Name,
        _ => null,
    };

    public static async Task ApplyAsync(AppDbContext db, Guid? actorUserId, Guid? actorAgencyId, CancellationToken cancellationToken)
    {
        if (actorUserId is not { } actor || actorAgencyId is not { } agencyId)
            return;

        var changed = new Dictionary<Guid, (string RecordType, Guid JurisdictionId)>();
        foreach (var entry in db.ChangeTracker.Entries<AggregateRoot>())
        {
            // An incident, arrest or citation of another agency (a name merge moves every agency's links in the
            // jurisdiction) is never on this agency's home page, so a row for it would only take room from the user's own.
            if (RecordTypeOf(entry.Entity) is { } recordType
                && entry.Entity is IMultiTenant record
                && !(entry.Entity is IAgencyOwned owned && owned.AgencyId != agencyId)
                && AuditInterceptor.IsEdit(entry)
                && !(entry.Entity is Incident incident && IncidentReviewFreeze.IsReviewTransition(incident)))
            {
                changed[entry.Entity.Id] = (recordType, record.JurisdictionId);
            }
        }
        if (changed.Count == 0)
            return;

        var set = db.Set<UserRecordChange>();
        var ids = changed.Keys.ToList();
        var existing = await set.IgnoreQueryFilters()
            .Where(c => c.UserId == actor && c.AgencyId == agencyId && ids.Contains(c.RecordId))
            .ToDictionaryAsync(c => c.RecordId, cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var (recordId, (recordType, jurisdictionId)) in changed)
        {
            if (existing.TryGetValue(recordId, out var row))
                row.Touch(now);
            else
                set.Add(new UserRecordChange(jurisdictionId, agencyId, actor, recordType, recordId, now));
        }

        // Only an added row can take the user past the limit. The rows of this save are the newest, so the user's other
        // rows keep only the room they leave (none, when this save changes more records than the limit). One statement, before the save: a concurrent save by the same user deletes
        // the same rows without either failing, and a save that then fails has only pruned a little early. Two saves that
        // both add a row for the same record cannot both commit anyway: each changes the record under its row version.
        if (existing.Count == changed.Count)
            return;
        await set.IgnoreQueryFilters()
            .Where(c => c.UserId == actor && c.AgencyId == agencyId && !ids.Contains(c.RecordId))
            .OrderByDescending(c => c.LastChangedAtUtc).ThenByDescending(c => c.Id)
            .Skip(Math.Max(0, UserRecordChange.KeptPerUser - changed.Count))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
