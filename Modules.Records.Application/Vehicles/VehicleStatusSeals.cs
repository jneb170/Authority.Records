using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles;

/// <summary>
/// Status entries learned from a sealed report (roadmap 1.20; 3.3 D25): the entry keeps the report it came from, and what it says of the
/// vehicle came from there alone. To a caller whom the seal closes the report to there is no such entry.
/// </summary>
internal static class VehicleStatusSeals
{
    /// <summary>Leaves out the entries whose report's seal is closed to the caller; a custodian of records has their agency's.</summary>
    public static IQueryable<VehicleStatusEntry> WhereSourceNotSealedTo(this IQueryable<VehicleStatusEntry> entries, IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        return entries.Where(e => e.SourceOwnerId == null || !closed.Contains(e.SourceOwnerId.Value));
    }
}
