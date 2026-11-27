using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// The arrest and citation links of incidents whose arrest or citation is live (roadmap 1.3, D30). Deleting an arrest
/// or citation keeps its link, so a restore brings it back where it was; meanwhile the deleted record does not count
/// on the incident (<c>IncidentReadModel.ArrestCount</c> and <c>CitationCount</c>), is not an arrest the incident's
/// case can be cleared by, and does not suggest a disposition. The SoftDelete filter decides; the Agency filter is off,
/// so a count does not depend on who dispatched the event that asked for it (links join records of one agency).
/// </summary>
internal static class LiveIncidentLinks
{
    /// <summary>Links whose arrest is not deleted.</summary>
    public static IQueryable<IncidentArrestLink> Arrests(IApplicationDbContext db) =>
        from arrest in db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
        join link in db.IncidentArrestLinks.AsNoTracking() on arrest.Id equals link.ArrestId
        select link;

    /// <summary>Links whose citation is not deleted.</summary>
    public static IQueryable<IncidentCitationLink> Citations(IApplicationDbContext db) =>
        from citation in db.Citations.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
        join link in db.IncidentCitationLinks.AsNoTracking() on citation.Id equals link.CitationId
        select link;

    /// <summary>
    /// Sets the counts of live arrests and citations on the read models of <paramref name="incidentIds"/>, from the
    /// links as they stand, so the projection is idempotent whatever event asks and however often. The caller saves.
    /// </summary>
    public static async Task RefreshCountsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return;

        var readModels = await db.IncidentReadModels
            .Where(i => incidentIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
        if (readModels.Count == 0)
            return;

        var arrests = await CountByIncidentAsync(Arrests(db).Where(l => incidentIds.Contains(l.IncidentId)).Select(l => l.IncidentId), cancellationToken);
        var citations = await CountByIncidentAsync(Citations(db).Where(l => incidentIds.Contains(l.IncidentId)).Select(l => l.IncidentId), cancellationToken);
        foreach (var readModel in readModels)
            readModel.ApplyLinkCounts(arrests.GetValueOrDefault(readModel.Id), citations.GetValueOrDefault(readModel.Id));
    }

    /// <summary>How many of <paramref name="incidentIds"/> name each incident, in one query.</summary>
    public static Task<Dictionary<Guid, int>> CountByIncidentAsync(IQueryable<Guid> incidentIds, CancellationToken cancellationToken) =>
        incidentIds
            .GroupBy(id => id)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
}
