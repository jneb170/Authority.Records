using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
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
    /// Those of <see cref="Arrests"/> the report counts (<c>IncidentReadModel.ArrestCount</c>): not a sealed arrest, for anybody
    /// (roadmap 1.20; 3.3 D25), since the count is one number in one row. When a seal goes on or comes off, the save that writes it
    /// counts again (<see cref="SealedBesideReports"/>).
    /// </summary>
    public static IQueryable<IncidentArrestLink> CountedArrests(IApplicationDbContext db)
    {
        var sealedRecords = SealedRecords.Ids(db);
        return Arrests(db).Where(l => !sealedRecords.Contains(l.ArrestId));
    }

    /// <summary>Those of <see cref="Citations"/> the report counts, as <see cref="CountedArrests"/>.</summary>
    public static IQueryable<IncidentCitationLink> CountedCitations(IApplicationDbContext db)
    {
        var sealedRecords = SealedRecords.Ids(db);
        return Citations(db).Where(l => !sealedRecords.Contains(l.CitationId));
    }

    /// <summary>How many of <paramref name="incidentIds"/> name each incident, in one query.</summary>
    public static Task<Dictionary<Guid, int>> CountByIncidentAsync(IQueryable<Guid> incidentIds, CancellationToken cancellationToken) =>
        incidentIds
            .GroupBy(id => id)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
}
