using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Locations.Queries.GetLocationAreas;

/// <summary>
/// Places the location here and now, by the code that <see cref="AreaWork"/> stores its assignments by: so the answer is right the moment
/// the location is saved or a version put in force, and never waits for the background job.
/// </summary>
public sealed class GetLocationAreasHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyWallClock clock)
    : IRequestHandler<GetLocationAreasQuery, IReadOnlyList<LocationAreaDto>?>
{
    public async Task<IReadOnlyList<LocationAreaDto>?> Handle(GetLocationAreasQuery request, CancellationToken cancellationToken)
    {
        var (jurisdictionId, agencyId) = (tenant.GetJurisdictionId(), tenant.GetAgencyId());
        var place = await db.Locations.AsNoTracking()
            .Where(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId)
            .Select(AreaPlace.OfLocation)
            .FirstOrDefaultAsync(cancellationToken);
        if (place is null)
            return null;

        var layers = await db.AreaLayers.AsNoTracking().Where(l => l.AgencyId == agencyId).ToListAsync(cancellationToken);
        var versions = (await db.AreaLayerVersions.AsNoTracking().Where(v => v.AgencyId == agencyId).ToListAsync(cancellationToken)).ToLookup(v => v.LayerId);
        var today = DateOnly.FromDateTime(clock.Now);
        var areas = new List<LocationAreaDto>();
        foreach (var layer in layers.OrderBy(l => l.FoldedName, StringComparer.Ordinal))
        {
            if (AreaLayerVersion.InForceOn(versions[layer.Id], today) is not { } version)
                continue;
            var placement = (await new AreaPlacer(db, version.Id).PlaceAsync([place], cancellationToken))[0];
            var area = placement.AreaCode is { } code
                ? await db.Areas.AsNoTracking().Where(a => a.VersionId == version.Id && a.Code == code)
                    .Select(a => new { a.Name, a.ParentCode }).FirstOrDefaultAsync(cancellationToken)
                : null;
            areas.Add(new(
                layer.Id, layer.Kind, layer.Name, version.Id, version.EffectiveOn, placement.Method, placement.AddressMatched,
                placement.AreaCode, area?.Name, area?.ParentCode));
        }
        return areas;
    }
}
