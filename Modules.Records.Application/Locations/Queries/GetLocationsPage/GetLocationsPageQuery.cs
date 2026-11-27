using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

/// <summary>
/// One page of the jurisdiction's Master Location Index for the Locations list, filtered, sorted
/// and paged in the database (issue #130). Text filters ignore case. Ties in the chosen sort are
/// broken by record number, then id.
/// </summary>
/// <param name="AddressContains">Contains on the street, "number street", or the common place name.</param>
/// <param name="City">Contains on the city.</param>
/// <param name="Zip">ZIP starts with.</param>
/// <param name="CommonPlaceName">Contains on the common place name.</param>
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
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<LocationDto>>;

/// <summary>The columns the Locations list sorts by. The values match the list's column keys.</summary>
public static class LocationListSortFields
{
    public const string RecordNumber = "num";
    public const string Address = "address";
    public const string City = "city";
    public const string Zip = "zip";
    public const string CommonPlace = "place";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, Address, City, Zip, CommonPlace };
}
