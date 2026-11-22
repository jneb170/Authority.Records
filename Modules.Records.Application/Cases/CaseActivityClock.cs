using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases;

/// <summary>
/// "Last activity" on a case: the latest of its activity-log entries that are not struck and the
/// supplements (narratives) added to its incident since the case was opened. The original report
/// was written before the case existed, so it never counts. Used by the projection and the
/// read-model rebuild, which must agree.
/// </summary>
internal static class CaseActivityClock
{
    public static async Task<DateTime?> LastActivityAsync(IApplicationDbContext db, Case source, CancellationToken cancellationToken)
    {
        var activity = await db.CaseActivities.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.CaseId == source.Id && a.StruckOnUtc == null)
            .OrderByDescending(a => a.PerformedOnUtc)
            .Select(a => (DateTime?)a.PerformedOnUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var supplement = await SupplementsSince(db, source.IncidentId, source.OpenedAtUtc)
            .OrderByDescending(x => x)
            .Select(x => (DateTime?)x)
            .FirstOrDefaultAsync(cancellationToken);

        return Latest(activity, supplement);
    }

    /// <summary>Last activity for every case in <paramref name="cases"/>, in two queries (for the rebuild).</summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTime?>> LastActivityAsync(
        IApplicationDbContext db, IReadOnlyCollection<Case> cases, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var activities = await db.CaseActivities.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.JurisdictionId == jurisdictionId && a.StruckOnUtc == null)
            .Select(a => new { a.CaseId, a.PerformedOnUtc })
            .ToListAsync(cancellationToken);
        var lastByCase = activities
            .GroupBy(a => a.CaseId)
            .ToDictionary(g => g.Key, g => g.Max(a => a.PerformedOnUtc));

        var narratives = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.JurisdictionId == jurisdictionId && link.OwnerType == NarrativeOwnerTypes.Incident
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select new { IncidentId = link.OwnerId, narrative.CreatedAt })
            .ToListAsync(cancellationToken);
        var narrativesByIncident = narratives.ToLookup(n => n.IncidentId, n => n.CreatedAt);

        return cases.ToDictionary(
            c => c.Id,
            c =>
            {
                DateTime? activity = lastByCase.TryGetValue(c.Id, out var a) ? a : null;
                var supplements = narrativesByIncident[c.IncidentId].Where(t => t >= c.OpenedAtUtc).ToList();
                DateTime? supplement = supplements.Count > 0 ? supplements.Max() : null;
                return Latest(activity, supplement);
            });
    }

    /// <summary>Creation times of the incident's live narratives written since <paramref name="sinceUtc"/>.</summary>
    public static IQueryable<DateTime> SupplementsSince(IApplicationDbContext db, Guid incidentId, DateTime sinceUtc) =>
        from link in db.NarrativeLinks.AsNoTracking()
        where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == incidentId
        join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
        where narrative.CreatedAt >= sinceUtc
        select narrative.CreatedAt;

    private static DateTime? Latest(DateTime? a, DateTime? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);
}
