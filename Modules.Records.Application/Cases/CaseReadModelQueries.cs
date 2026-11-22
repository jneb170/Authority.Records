using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Cases;

internal static class CaseReadModelQueries
{
    /// <summary>
    /// Leaves out cases whose incident was deleted or voided. Every queue, count, caseload and task
    /// list starts from this; the case itself is still reachable from the incident.
    /// </summary>
    public static IQueryable<CaseReadModel> Listed(this IQueryable<CaseReadModel> query)
        => query.Where(c => !c.IncidentRemoved);
}
