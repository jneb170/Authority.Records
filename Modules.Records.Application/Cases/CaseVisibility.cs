using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Cases;

/// <summary>
/// A case is never deleted on its own: it follows its incident (roadmap 1.3, D30). A case on a deleted incident is
/// visible only to a user who may see deleted incidents (<see cref="RecordAccess.CanSeeDeletedIncidents"/>), and is not
/// found for anyone else, by id, by the incident's number and by every command. Queues and counts leave it out for
/// everyone already (<see cref="CaseReadModelQueries.Listed"/>).
/// </summary>
internal static class CaseVisibility
{
    /// <summary>True when the case's incident is deleted and the reader may not see deleted incidents.</summary>
    public static async Task<bool> IsHiddenAsDeletedAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => !db.Access.CanSeeDeletedIncidents
           && await db.Incidents
               .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
               .AnyAsync(i => i.Id == incidentId && i.IsDeleted, cancellationToken);
}
