using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Ends, once, the contributor grants that only opening a narrative for editing had written (roadmap 1.3; the bug dates
/// from 4b and was fixed in #512; the owner's ruling of 6 December 2026: cleared by a start-up data step through the
/// application's context). Before #512 a save that only took or released a narrative's lock gave its user a contributor
/// grant (D21) on every record the narrative is on, so whoever pressed Modify on a narrative and changed nothing kept sight
/// of the record once it was restricted. A grant does not record which save wrote it, so the step ends the contributor
/// grants that nothing recorded explains, by the test of #513's query:
/// <list type="bullet">
/// <item>not a contributor the rebuild restores (who changed the incident or arrest, who linked a person, a place, a vehicle,
/// an item or a narrative to the record);</item>
/// <item>nor one a change row of the user's explains: about the record, stamped with it, naming it in its payload, or about
/// a narrative on it, other than a lock's (acquired, released, taken over, expired) or a grant's own row.</item>
/// </list>
/// That is a superset of the stray grants: a genuine grant whose change rows were purged by retention is ended as well, and
/// its user then sees the record only if they qualify otherwise. It fails closed: nobody gains sight of a record.
/// <para>
/// One change row per grant ended (<c>RecordAccessGrantEnded</c>, by the system, naming the record and the user, so a grant
/// ended in error can be given back), through the application's context, which MACs it (the runbook's migration rule 7). Once (<see cref="CompletedDataStep"/>), through
/// <see cref="OneTimeDataStep"/>. A fresh database has no grant, so it only marks the step done.
/// </para>
/// </summary>
public static class StrayContributorGrantCleanup
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.3/stray-contributor-grants";

    /// <summary>A lock's change rows, and a grant's own: they explain no contributor grant.</summary>
    private static readonly string[] Unexplaining =
    [
        "LockAcquired", "LockReleased", "LockOverridden", "LockExpired",
        "RecordAccessGranted", "RecordAccessGrantEnded", "RecordAccessGrantsRestored",
    ];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Ending stray contributor grants (roadmap 1.3 PR 6)",
            async (db, _, ct) =>
            {
                var ended = await EndAsync(db, ct);
                if (ended.Count > 0)
                    logger.LogWarning(
                        "Ended {Count} contributor grants that only opening a narrative for editing had written (roadmap 1.3, #512), in agencies {Agencies}.",
                        ended.Count, string.Join(", ", ended.Select(g => g.AgencyId).Distinct()));
                return [];
            }, cancellationToken);

    /// <summary>Removes the grants nothing explains and adds their change rows. The caller saves and commits.</summary>
    internal static async Task<IReadOnlyList<RecordAccessGrant>> EndAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var grants = db.Set<RecordAccessGrant>().IgnoreQueryFilters();
        // Not one the rebuild restores from who changed or linked something on the record.
        var candidates = await grants
            .Where(g => g.Reason == RecordAccessReason.Contributor)
            .Where(g => !db.IncidentContributors.IgnoreQueryFilters().Any(c => c.IncidentId == g.RecordId && c.UserId == g.UserId))
            .Where(g => !db.ArrestContributors.IgnoreQueryFilters().Any(c => c.ArrestId == g.RecordId && c.UserId == g.UserId))
            .Where(g => !db.Set<NameInvolvement>().IgnoreQueryFilters().Any(i => i.OwnerId == g.RecordId && i.LinkedByUserId == g.UserId))
            .Where(g => !db.Set<LocationInvolvement>().IgnoreQueryFilters().Any(i => i.OwnerId == g.RecordId && i.LinkedByUserId == g.UserId))
            .Where(g => !db.Set<VehicleInvolvement>().IgnoreQueryFilters().Any(i => i.OwnerId == g.RecordId && i.LinkedByUserId == g.UserId))
            .Where(g => !db.Set<PropertyInvolvement>().IgnoreQueryFilters().Any(i => i.OwnerId == g.RecordId && i.LinkedByUserId == g.UserId))
            .Where(g => !db.NarrativeLinks.IgnoreQueryFilters().Any(l => l.OwnerId == g.RecordId && l.LinkedByUserId == g.UserId))
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
            return [];

        var ended = new List<RecordAccessGrant>();
        foreach (var grant in candidates)
        {
            if (await ExplainedByChangeRowAsync(db, grant, cancellationToken))
                continue;
            db.Set<RecordAccessGrant>().Remove(grant);
            ended.Add(grant);
        }
        RecordRestrictionStamper.AuditStrayContributorGrantsEnded(db, ended, DateTime.UtcNow);
        return ended;
    }

    /// <summary>
    /// Whether a change row of the grant's user explains it: about the record, stamped with it, naming it in its payload, or
    /// about a narrative on it, other than a lock's or a grant's own row.
    /// </summary>
    private static async Task<bool> ExplainedByChangeRowAsync(AppDbContext db, RecordAccessGrant grant, CancellationToken cancellationToken)
    {
        var recordId = grant.RecordId;
        var idText = recordId.ToString();
        var narrativeIds = await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.OwnerId == recordId)
            .Select(l => l.NarrativeId)
            .ToListAsync(cancellationToken);
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.UserId == grant.UserId
                        && a.Category == AuditCategories.Change
                        && !Unexplaining.Contains(a.ActionType))
            .AnyAsync(a => a.AggregateId == recordId
                           || a.RestrictedRecordId == recordId
                           || narrativeIds.Contains(a.AggregateId)
                           || a.Payload.Contains(idText), cancellationToken);
    }
}
