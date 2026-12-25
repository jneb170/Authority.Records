using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

/// <summary>
/// One page of the jurisdiction's Master Location Index for the Locations list, filtered, sorted
/// and paged in the database (issue #130). Text filters ignore case. Ties in the chosen sort are
/// broken by record number, then id. What each filter means is <see cref="LocationFilters"/>.
/// </summary>
/// <param name="AddressContains">The street (either one of an intersection, or both: "15th St &amp; K Ave"), "number street", or any of
/// the place's names. With a range of street numbers, the street alone.</param>
/// <param name="City">Contains on the city.</param>
/// <param name="Zip">ZIP starts with.</param>
/// <param name="CommonPlaceName">Contains on the common place name, the first of a place's names.</param>
/// <param name="Kind">One of <c>LocationKinds</c>.</param>
/// <param name="StreetNumberFrom">The lowest street number, by the digits it begins with: "1234-1240" and "1234B" are 1234. A location
/// whose number begins with none is in no range.</param>
/// <param name="StreetNumberTo">The highest street number.</param>
/// <param name="PlaceName">Contains on any of the place's names.</param>
/// <param name="CrossStreetContains">Intersections with this street as either of their two.</param>
/// <param name="NearLatitude">With <paramref name="NearLongitude"/> and <paramref name="RadiusMeters"/>: locations that have a point within
/// that distance of this one, which <see cref="LocationListSortFields.Distance"/> then sorts by.</param>
/// <param name="AreaLayerId">With <paramref name="AreaCode"/>: the locations that are in that area of the agency's layer today (roadmap 1.12), by
/// the rows the background job keeps, so a location saved a moment ago may be missing for some seconds.</param>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.List)]
public sealed record GetLocationsPageQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? AddressContains = null,
    [property: AuditRedact(AuditMask.FreeText)] string? City = null,
    Guid? StateId = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Zip = null,
    [property: AuditRedact(AuditMask.FreeText)] string? CommonPlaceName = null,
    [property: AuditKeep] string SortField = LocationListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    [property: AuditKeep] string? Kind = null,
    int? StreetNumberFrom = null,
    int? StreetNumberTo = null,
    [property: AuditRedact(AuditMask.FreeText)] string? PlaceName = null,
    [property: AuditRedact(AuditMask.FreeText)] string? CrossStreetContains = null,
    double? NearLatitude = null,
    double? NearLongitude = null,
    int? RadiusMeters = null,
    Guid? AreaLayerId = null,
    [property: AuditKeep] string? AreaCode = null)
    : IRequest<PagedResult<LocationDto>>;

/// <summary>The columns the Locations list sorts by, whose values match the list's column keys, and the distance from the point asked about.</summary>
public static class LocationListSortFields
{
    public const string RecordNumber = "num";
    public const string Address = "address";
    public const string City = "city";
    public const string Zip = "zip";
    public const string CommonPlace = "place";
    public const string Distance = "distance";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, Address, City, Zip, CommonPlace, Distance };
}
