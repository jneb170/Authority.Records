using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases;

/// <summary>What the case read model needs from a case's activity log, supplements and tasks.</summary>
/// <param name="LastActivityAtUtc">Latest activity-log entry not struck, or supplement since the case opened.</param>
/// <param name="LastSupplementAtUtc">Latest supplement written on the incident since the case opened.</param>
/// <param name="OpenTaskCount">Tasks still open.</param>
/// <param name="NextTaskDueOn">Earliest due date among the open tasks.</param>
/// <param name="SolvabilityFactors">Factor codes of the latest solvability assessment; null when there is none.</param>
/// <param name="SolvabilityAssessedAtUtc">When the latest assessment was recorded.</param>
/// <param name="Filing">The case's filings and the arrests on its incident (see <c>CaseFilingClock</c>).</param>
public sealed record CaseProgress(
    DateTime? LastActivityAtUtc,
    DateTime? LastSupplementAtUtc,
    int OpenTaskCount,
    DateOnly? NextTaskDueOn,
    string? SolvabilityFactors = null,
    DateTime? SolvabilityAssessedAtUtc = null,
    Filing.CaseFilingState? Filing = null)
{
    public static readonly CaseProgress None = new(null, null, 0, null);
}

/// <summary>
/// "Last activity" on a case: the latest of its activity-log entries that are not struck and the
/// supplements (narratives) added to its incident since the case was opened. The original report
/// was written before the case existed, so it never counts. Also the open tasks and the earliest
/// due date among them. Used by the projection and the read-model rebuild, which must agree.
/// </summary>
internal static class CaseActivityClock
{
    public static async Task<CaseProgress> ReadAsync(IApplicationDbContext db, Case source, CancellationToken cancellationToken)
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

        var dueDates = await db.CaseTasks.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(t => t.CaseId == source.Id && t.Status == CaseTaskStatus.Open)
            .Select(t => t.DueOn)
            .ToListAsync(cancellationToken);

        var assessment = await db.CaseSolvabilityAssessments.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.CaseId == source.Id)
            // The latest; two assessed at the same instant are told apart by id, so that every read picks the same
            // one (the case's read-model sync reads this twice and takes a different answer to mean a change).
            .OrderByDescending(a => a.AssessedOnUtc)
            .ThenByDescending(a => a.Id)
            .Select(a => new { a.Factors, a.AssessedOnUtc })
            .FirstOrDefaultAsync(cancellationToken);

        return new CaseProgress(
            Latest(activity, supplement),
            supplement,
            dueDates.Count,
            dueDates.Count == 0 ? null : dueDates.Min(),
            assessment?.Factors,
            assessment?.AssessedOnUtc);
    }

    /// <summary>Progress for every case in <paramref name="cases"/>, in four queries (for the rebuild).</summary>
    public static async Task<IReadOnlyDictionary<Guid, CaseProgress>> ReadAsync(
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

        var openTasks = await db.CaseTasks.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(t => t.JurisdictionId == jurisdictionId && t.Status == CaseTaskStatus.Open)
            .Select(t => new { t.CaseId, t.DueOn })
            .ToListAsync(cancellationToken);
        var tasksByCase = openTasks.ToLookup(t => t.CaseId, t => t.DueOn);

        var assessments = await db.CaseSolvabilityAssessments.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.JurisdictionId == jurisdictionId)
            .Select(a => new { a.Id, a.CaseId, a.Factors, a.AssessedOnUtc })
            .ToListAsync(cancellationToken);
        // The same pick as the single read above, ties included.
        var latestAssessment = assessments
            .GroupBy(a => a.CaseId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.AssessedOnUtc).ThenByDescending(a => a.Id).First());

        return cases.ToDictionary(
            c => c.Id,
            c =>
            {
                DateTime? activity = lastByCase.TryGetValue(c.Id, out var a) ? a : null;
                var supplements = narrativesByIncident[c.IncidentId].Where(t => t >= c.OpenedAtUtc).ToList();
                DateTime? supplement = supplements.Count > 0 ? supplements.Max() : null;
                var due = tasksByCase[c.Id].ToList();
                var assessment = latestAssessment.GetValueOrDefault(c.Id);
                return new CaseProgress(
                    Latest(activity, supplement),
                    supplement,
                    due.Count,
                    due.Count == 0 ? null : due.Min(),
                    assessment?.Factors,
                    assessment?.AssessedOnUtc);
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
