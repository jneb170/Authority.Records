using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// Places locations by one boundary version, reading of it only what they need: the ranges of their streets, and the shapes whose box holds
/// one of their points, each read and parsed once however many locations are placed.
/// </summary>
/// <remarks>
/// A table of streets has no column for the state. So a place recorded in another state than the agency's is in a range only by its ZIP
/// code: there is a Plano in Texas and one in Illinois, and the city's name alone would match.
/// </remarks>
/// <param name="version">
/// A version the caller may use: this reads its areas past the agency filter, because the background job places by every agency's.
/// </param>
internal sealed class AreaPlacer(IApplicationDbContext db, AreaLayerVersion version)
{
    /// <summary>Shapes are read this many at a time: a city's are megabytes.</summary>
    private const int ShapesAtOnce = 100;

    private readonly Dictionary<Guid, AreaShape> _shapes = [];
    private readonly Guid _versionId = version.Id;
    private List<BoxedArea>? _areas;
    private string? _agencyState;

    private sealed record BoxedArea(Guid Id, string Code, double South, double West, double North, double East)
    {
        public bool MayHold(AreaPlace place) =>
            place.Latitude >= South && place.Latitude <= North && place.Longitude >= West && place.Longitude <= East;
    }

    /// <summary>Where each of the places is, in their order.</summary>
    public async Task<IReadOnlyList<AreaPlacement>> PlaceAsync(IReadOnlyList<AreaPlace> places, CancellationToken cancellationToken)
    {
        var streets = places.Where(p => p.StreetNumber is not null).Select(p => p.StreetKey).OfType<string>().Distinct().ToList();
        var ranges = (streets.Count == 0
                ? []
                : await db.AreaAddressRanges.IgnoreQueryFilters([QueryFilterNames.Agency])
                    .Where(r => r.VersionId == _versionId && streets.Contains(r.StreetKey))
                    .Select(r => new AreaRange(r.StreetKey, r.FromNumber, r.ToNumber, r.Side, r.CityKey, r.Zip, r.AreaCode))
                    .ToListAsync(cancellationToken))
            .ToLookup(r => r.StreetKey);
        var elsewhere = ranges.Count == 0 ? [] : await InAnotherStateAsync(places, cancellationToken);

        _areas ??= await db.Areas.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.VersionId == _versionId && a.GeometryJson != null)
            .Select(a => new BoxedArea(a.Id, a.Code, a.South!.Value, a.West!.Value, a.North!.Value, a.East!.Value))
            .ToListAsync(cancellationToken);
        var around = places.Select(p => _areas.Where(a => a.MayHold(p)).ToList()).ToList();
        await ReadShapesAsync(around.SelectMany(a => a).Select(a => a.Id).Distinct().Where(id => !_shapes.ContainsKey(id)).ToList(), cancellationToken);

        return places.Zip(around, (place, near) => AreaAssigner.Assign(
            place,
            RangesFor(place),
            near.Select(a => new AreaWithShape(a.Code, _shapes[a.Id])))).ToList();

        IEnumerable<AreaRange> RangesFor(AreaPlace place)
        {
            if (place.StreetKey is not { } street)
                return [];
            if (!elsewhere.Contains(place.LocationId))
                return ranges[street];
            return LocationMatchProfile.Zip5Of(place.Zip) is { } zip ? ranges[street].Where(r => r.Zip == zip) : [];
        }
    }

    /// <summary>The places recorded in a state that is known and is not the agency's.</summary>
    private async Task<HashSet<Guid>> InAnotherStateAsync(IReadOnlyList<AreaPlace> places, CancellationToken cancellationToken)
    {
        var stateIds = places.Select(p => p.StateId).OfType<Guid>().Distinct().ToList();
        if (stateIds.Count == 0)
            return [];
        _agencyState ??= (await AgencySettings.ReadAsync(db, version.AgencyId, cancellationToken)).State.Code;
        if (UsStates.Normalize(_agencyState) is not { } own)
            return [];
        // By its code: each agency has picklist items of its own, and any of them may have recorded the location.
        var others = (await db.PicklistItems.AsNoTracking().Where(p => stateIds.Contains(p.Id)).Select(p => new { p.Id, p.Value }).ToListAsync(cancellationToken))
            .Where(p => UsStates.Normalize(p.Value) is { } state && state != own)
            .Select(p => p.Id)
            .ToHashSet();
        return places.Where(p => p.StateId is { } id && others.Contains(id)).Select(p => p.LocationId).ToHashSet();
    }

    private async Task ReadShapesAsync(IReadOnlyList<Guid> areaIds, CancellationToken cancellationToken)
    {
        foreach (var ids in areaIds.Chunk(ShapesAtOnce))
        {
            var shapes = await db.Areas.IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(a => a.VersionId == _versionId && ids.Contains(a.Id))
                .Select(a => new { a.Id, a.GeometryJson })
                .ToListAsync(cancellationToken);
            foreach (var shape in shapes)
                _shapes[shape.Id] = AreaShape.Parse(shape.GeometryJson!);
        }
    }
}
