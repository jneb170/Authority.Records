using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Locations.Queries;

/// <summary>
/// What the filters of the location searches mean (roadmap 1.12, D13), written once. Text ignores case; a street is compared by
/// its match key (D31), so "north main street" finds N Main St. A location whose keys are not filled yet is found by its text.
/// </summary>
internal static partial class LocationFilters
{
    /// <summary>
    /// The address box: the street, "number street", either street of an intersection, both of them ("K Ave &amp; 15th St", in either
    /// order), or one of the place's names.
    /// </summary>
    public static Expression<Func<LocationReadModel, bool>> Address(IApplicationDbContext db, string typed, PlaceNameScreen screen)
    {
        var text = SearchText.Lower(typed.Trim());
        List<Expression<Func<LocationReadModel, bool>>> branches =
        [
            l => l.StreetAddress.ToLower().Contains(text),
            l => l.StreetNumber != null && (l.StreetNumber + " " + l.StreetAddress).ToLower().Contains(text),
            OnStreet(typed),
            AnyName(db, typed, screen),
        ];
        if (Between().Split(typed.Trim()) is [{ Length: > 0 } first, { Length: > 0 } second])
            branches.Add(SearchPredicates.Both(OnStreet(first), OnStreet(second)));
        return SearchPredicates.Any(branches);
    }

    /// <summary>A location on the street, an intersection by either of its two: one that has what was typed from the start of a word on.</summary>
    public static Expression<Func<LocationReadModel, bool>> OnStreet(string typed)
    {
        var branches = new List<Expression<Func<LocationReadModel, bool>>>();
        foreach (var street in LocationMatchKeyBuilder.TypedStreet(typed))
        {
            var (start, inside) = (SearchText.StartsWith(street), "% " + SearchText.StartsWith(street));
            branches.Add(l => l.StreetKey != null
                && (EF.Functions.Like(l.StreetKey, start, SearchText.Escape) || EF.Functions.Like(l.StreetKey, inside, SearchText.Escape)));
            branches.Add(l => l.CrossStreetKey != null
                && (EF.Functions.Like(l.CrossStreetKey, start, SearchText.Escape) || EF.Functions.Like(l.CrossStreetKey, inside, SearchText.Escape)));
        }
        return branches.Count == 0 ? _ => false : SearchPredicates.Any(branches);
    }

    /// <summary>An intersection with the street as either of its two.</summary>
    public static Expression<Func<LocationReadModel, bool>> Crossing(string typed) =>
        SearchPredicates.Both(l => l.Kind == LocationKinds.Intersection, OnStreet(typed));

    /// <summary>The text in the first of the place's names, the one every list shows.</summary>
    public static Expression<Func<LocationReadModel, bool>> FirstName(string typed, PlaceNameScreen screen)
    {
        var text = SearchText.Lower(typed.Trim());
        return screen.ByFirstName(
            l => l.CommonPlaceName != null && l.CommonPlaceName.ToLower().Contains(text),
            shownFirst => SearchText.Lower(shownFirst).Contains(text, StringComparison.Ordinal));
    }

    /// <summary>The text in any of the place's names, whatever their punctuation and accents.</summary>
    public static Expression<Func<LocationReadModel, bool>> AnyName(IApplicationDbContext db, string typed, PlaceNameScreen screen)
    {
        var first = FirstName(typed, screen);
        if (LocationMatchKeyBuilder.Text(typed) is not { } key)
            return first;
        var names = screen.Names(db).Where(n => n.NameKey != null && n.NameKey.Contains(key));
        return SearchPredicates.Any([first, l => names.Any(n => n.LocationId == l.Id)]);
    }

    /// <summary>
    /// Within the distance of the point: a box, which leaves few rows to measure, then the distance. Plain arithmetic, because no
    /// database this runs on has a spatial type (D15). A circle that crosses the 180th meridian stops at it.
    /// </summary>
    public static Expression<Func<LocationReadModel, bool>> Within(double latitude, double longitude, int radiusMeters)
    {
        var (north, east) = MetersPerDegree(latitude);
        double south = latitude - radiusMeters / north, top = latitude + radiusMeters / north;
        double west = longitude - radiusMeters / east, right = longitude + radiusMeters / east;
        var limit = (double)radiusMeters * radiusMeters;
        var squared = SquaredDistance(latitude, longitude);
        return SearchPredicates.Both(
            l => l.Latitude >= south && l.Latitude <= top && l.Longitude >= west && l.Longitude <= right,
            Expression.Lambda<Func<LocationReadModel, bool>>(
                Expression.LessThanOrEqual(squared.Body, Expression.Constant(limit)), squared.Parameters));
    }

    /// <summary>
    /// The square of the distance from the point in meters, for comparing and ordering: on a flat map true at the point, which over
    /// the few kilometers a search reaches is off by less than a coordinate is.
    /// </summary>
    public static Expression<Func<LocationReadModel, double>> SquaredDistance(double latitude, double longitude)
    {
        var (north, east) = MetersPerDegree(latitude);
        return l => ((l.Latitude ?? 0) - latitude) * north * (((l.Latitude ?? 0) - latitude) * north)
                    + ((l.Longitude ?? 0) - longitude) * east * (((l.Longitude ?? 0) - longitude) * east);
    }

    internal static (double Latitude, double Longitude) MetersPerDegree(double latitude)
    {
        const double meters = Reports.Queries.HotSpotGrid.MetersPerDegree;
        // Never zero, so that a point at a pole can be asked about.
        return (meters, meters * Math.Max(Math.Cos(latitude * Math.PI / 180), 1e-6));
    }

    /// <summary>What stands between the two streets of an intersection typed as one text.</summary>
    [GeneratedRegex(@"\s*[&@/]\s*|\s+(?:and|at)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Between();
}
