using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.SearchLocations;

/// <summary>
/// Flexible MLI search. All filter parameters are optional — provide any combination.
/// Text filters ignore case and mean what the Locations list's do (<c>GetLocationsPageQuery</c>).
/// </summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Search)]
public sealed record SearchLocationsQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? AddressContains   = null,
    [property: AuditRedact(AuditMask.FreeText)] string? City              = null,
    Guid?   StateId           = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Zip               = null,
    [property: AuditRedact(AuditMask.FreeText)] string? CommonPlaceName   = null) : IRequest<IReadOnlyList<LocationDto>>;
