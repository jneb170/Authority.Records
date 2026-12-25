using System.Linq.Expressions;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// What of a location says which area it is in: its recorded street, number, city, ZIP code, state and point, which every reader of the
/// location is shown. Never a name of the place, its description or a comment, which can hold a protected person's name.
/// </summary>
/// <param name="StreetKey">The street's match key, as an address range has it; so is <paramref name="CityKey"/>.</param>
/// <param name="StateId">The state's picklist item, of whichever agency recorded it (<see cref="AreaPlacer"/> reads its code).</param>
/// <param name="ContentVersion">Which save of the location this is, which a report placed by it keeps (<see cref="ReportAreaStamp"/>).</param>
public sealed record AreaPlace(
    Guid LocationId, string? StreetKey, int? StreetNumber, string? CityKey, string? Zip, double? Latitude, double? Longitude, Guid? StateId = null,
    Guid ContentVersion = default)
{
    /// <summary>Read from the location's row.</summary>
    public static readonly Expression<Func<Location, AreaPlace>> OfLocation = l =>
        new AreaPlace(l.Id, l.StreetKey, l.StreetNumberValue, l.CityKey, l.Zip, l.Latitude, l.Longitude, l.StateId, l.ContentVersion);
}

/// <summary>The numbers of a street that are in an area, as <see cref="AreaAddressRange"/> holds them.</summary>
public sealed record AreaRange(string StreetKey, int FromNumber, int ToNumber, string Side, string? CityKey, string? Zip, string AreaCode);

/// <summary>An area known by its shape.</summary>
public sealed record AreaWithShape(string Code, AreaShape Shape);

/// <summary>
/// Which area of a boundary version a place is in (roadmap 1.12, D18): the one whose address range has its street and number, else the one
/// whose shape holds its point, else none, and why. Pure: the same answer every time.
/// </summary>
public static class AreaAssigner
{
    /// <param name="ranges">The version's address ranges, at least all of the place's street.</param>
    /// <param name="areas">The version's shapes, at least all whose box holds the place's point.</param>
    public static AreaPlacement Assign(AreaPlace place, IEnumerable<AreaRange> ranges, IEnumerable<AreaWithShape> areas)
    {
        if (CodeByAddress(place, ranges) is { } code)
            return AreaPlacement.ByAddress(code);
        if (place is not { Latitude: { } latitude, Longitude: { } longitude })
            return AreaPlacement.NoCoordinates;
        return AreaGeometry.FirstHolding(areas, a => a.Code, a => a.Shape, latitude, longitude) is { } area
            ? AreaPlacement.ByPoint(area.Code)
            : AreaPlacement.OutsideAreas;
    }

    /// <summary>
    /// The area of the ranges that have the number and agree best with where the place says it is. Null when none does, and when those that
    /// agree equally well name different areas, as when a street's numbers are in one area in each of two ZIP codes and the place gives no
    /// ZIP code: one of them would be a guess.
    /// </summary>
    private static string? CodeByAddress(AreaPlace place, IEnumerable<AreaRange> ranges)
    {
        if (place is not { StreetKey: { } street, StreetNumber: { } number })
            return null;
        var zip = LocationMatchProfile.Zip5Of(place.Zip);
        var best = ranges
            .Where(r => r.StreetKey == street && r.FromNumber <= number && number <= r.ToNumber && AddressRangeSides.Has(r.Side, number))
            .GroupBy(r => Agreement(r, place.CityKey, zip), r => r.AreaCode)
            .Where(g => g.Key > 0)
            .MaxBy(g => g.Key);
        return best?.Distinct(StringComparer.Ordinal).Take(2).ToList() is [var only] ? only : null;
    }

    /// <summary>
    /// How well a range and a place agree on the town: 0 when they say different things or nothing alike, else 1 for the city alone, 2 for
    /// the ZIP code alone, which is the smaller of the two, and 3 for both. This settles a table that gives one address by its city on one
    /// line and by its ZIP code on another.
    /// </summary>
    private static int Agreement(AreaRange range, string? cityKey, string? zip)
    {
        var (byCity, byZip) = (Of(range.CityKey, cityKey), Of(range.Zip, zip));
        return byCity is false || byZip is false ? 0 : (byCity is true ? 1 : 0) + (byZip is true ? 2 : 0);

        static bool? Of(string? one, string? other) => one is null || other is null ? null : one == other;
    }
}
