using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.PropertyItems;

/// <summary>
/// The vehicles property items name (roadmap 1.9 D24), as the reader may see them: only with
/// <see cref="Permissions.VehicleRead"/>, and only vehicles the reader's query filters show (not another jurisdiction's,
/// not a deleted one, not another agency's vehicle with no VIN, plate or owner-applied number). A vehicle the reader
/// may not see is left out, and the item then shows no vehicle at all: never an error, and nothing about it.
/// </summary>
internal static class PropertyVehicleSummaries
{
    public static async Task<IReadOnlyDictionary<Guid, PropertyVehicleSummaryDto>> ForAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        IEnumerable<Guid?> vehicleIds,
        CancellationToken cancellationToken)
    {
        var ids = vehicleIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (ids.Count == 0 || !currentUser.HasPermission(Permissions.VehicleRead))
            return new Dictionary<Guid, PropertyVehicleSummaryDto>();

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var rows = await db.Vehicles.AsNoTracking()
            .Where(v => ids.Contains(v.Id) && v.JurisdictionId == jurisdictionId)
            .Select(v => new { v.Id, v.RecordNumber, v.ModelYear, v.MakeCode, v.Model, v.ModelCode })
            .ToListAsync(cancellationToken);
        var labels = await VehicleRules.LabelsAsync(db, tenantProvider,
            rows.Select(r => (PicklistTypes.VehicleMake, r.MakeCode)), cancellationToken);

        return rows.ToDictionary(
            r => r.Id,
            r => new PropertyVehicleSummaryDto(
                r.Id, r.RecordNumber, r.ModelYear, r.MakeCode, labels(PicklistTypes.VehicleMake, r.MakeCode), r.Model ?? r.ModelCode));
    }
}
