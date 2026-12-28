using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Officers;

/// <summary>
/// Who wrote an incident report, where a rule or a print asks for its author: the user who created it, and for a draft the interface
/// engine started (roadmap 1G.0, D17), which nobody created, the reporting officer it was started for, as they stand now.
/// </summary>
public static class ReportWriters
{
    /// <summary>The report's writer; null when it has none we know, such as an officer of another agency named by hand.</summary>
    public static async Task<Guid?> OfAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var createdBy = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => (Guid?)i.CreatedBy).FirstOrDefaultAsync(cancellationToken);
        if (createdBy != Guid.Empty)
            return createdBy;
        return await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incidentId && o.Role == OfficerOfRecordRoles.Reporting)
            .Select(o => o.UserId).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The ids of the reports <paramref name="userId"/> answers for though nobody created them. To be used inside a query of reports the
    /// user may see: an id here says nothing of whether they may.
    /// </summary>
    public static IQueryable<Guid> StartedFor(IApplicationDbContext db, Guid userId) =>
        db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == userId)
            .Select(o => o.OwnerId);
}
