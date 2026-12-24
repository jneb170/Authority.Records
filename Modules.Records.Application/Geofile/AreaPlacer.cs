using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// Places locations by one boundary version, reading of it only what they need: the ranges of their streets, and the shapes whose box holds
/// one of their points, each read and parsed once however many locations are placed.
/// </summary>
/// <param name="versionId">
/// A version the caller may use: this reads its areas past the agency filter, because the background job places by every agency's.
/// </param>
internal sealed class AreaPlacer(IApplicationDbContext db, Guid versionId)
{
    /// <summary>Shapes are read this many at a time: a city's are megabytes.</summary>
    private const int ShapesAtOnce = 100;

    private readonly Dictionary<Guid, AreaShape> _shapes = [];
    private List<BoxedArea>? _areas;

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
                    .Where(r => r.VersionId == versionId && streets.Contains(r.StreetKey))
                    .Select(r => new AreaRange(r.StreetKey, r.FromNumber, r.ToNumber, r.Side, r.CityKey, r.Zip, r.AreaCode))
                    .ToListAsync(cancellationToken))
            .ToLookup(r => r.StreetKey);

        _areas ??= await db.Areas.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(a => a.VersionId == versionId && a.GeometryJson != null)
            .Select(a => new BoxedArea(a.Id, a.Code, a.South!.Value, a.West!.Value, a.North!.Value, a.East!.Value))
            .ToListAsync(cancellationToken);
        var around = places.Select(p => _areas.Where(a => a.MayHold(p)).ToList()).ToList();
        await ReadShapesAsync(around.SelectMany(a => a).Select(a => a.Id).Distinct().Where(id => !_shapes.ContainsKey(id)).ToList(), cancellationToken);

        return places.Zip(around, (place, near) => AreaAssigner.Assign(
            place, place.StreetKey is { } street ? ranges[street] : [], near.Select(a => new AreaWithShape(a.Code, _shapes[a.Id])))).ToList();
    }

    private async Task ReadShapesAsync(IReadOnlyList<Guid> areaIds, CancellationToken cancellationToken)
    {
        foreach (var ids in areaIds.Chunk(ShapesAtOnce))
        {
            var shapes = await db.Areas.IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(a => a.VersionId == versionId && ids.Contains(a.Id))
                .Select(a => new { a.Id, a.GeometryJson })
                .ToListAsync(cancellationToken);
            foreach (var shape in shapes)
                _shapes[shape.Id] = AreaShape.Parse(shape.GeometryJson!);
        }
    }
}
