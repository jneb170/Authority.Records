using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.CreateLocation;

[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateLocationCommand(
    string StreetAddress,
    string City,
    string? StreetNumber = null,
    Guid? PreDirectionId = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? StateId = null,
    Guid? CountryId = null,
    string? Zip = null,
    string? AptSuite = null,
    string? Coordinates = null,
    string? CommonPlaceName = null,
    string? Comments = null,
    string? Address = null) : IRequest<long>, IRateLimitedCommand;
