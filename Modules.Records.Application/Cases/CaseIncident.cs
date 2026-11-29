using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases;

/// <summary>
/// The incident fields a case row carries, read from the <see cref="Domain.Entities.Incident"/>
/// aggregate. The incident read model is not used: it is projected by another handler for the same
/// events, so it may not have caught up when a case is projected.
/// </summary>
/// <param name="IsRemoved">
/// The incident was deleted or voided. Its case drops out of every queue, count and task list;
/// restoring a deleted incident brings it back.
/// </param>
public sealed record CaseIncident(
    Guid Id,
    long RecordNumber,
    string IncidentNum,
    string Description,
    DateTime? OccurredOn,
    bool IsRemoved)
{
    public static Task<CaseIncident?> ReadAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => Project(db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).Where(i => i.Id == incidentId))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Every incident in the jurisdiction that has a case, for the read-model rebuild.</summary>
    public static async Task<Dictionary<Guid, CaseIncident>> ReadForCasesAsync(
        IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var withCases = db.Cases
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(c => c.JurisdictionId == jurisdictionId)
            .Select(c => c.IncidentId);

        var incidents = await Project(db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .Where(i => i.JurisdictionId == jurisdictionId && withCases.Contains(i.Id)))
            .ToListAsync(cancellationToken);
        return incidents.ToDictionary(i => i.Id);
    }

    private static IQueryable<CaseIncident> Project(IQueryable<Domain.Entities.Incident> incidents)
        => incidents.AsNoTracking().Select(i => new CaseIncident(
            i.Id,
            i.RecordNumber,
            i.IncidentNum,
            i.Description,
            i.OccurredOn,
            i.IsDeleted || i.Status == RecordStatus.Voided));
}
