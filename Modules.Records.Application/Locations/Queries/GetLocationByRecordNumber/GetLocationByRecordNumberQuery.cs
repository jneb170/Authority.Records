using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;

[RequiresPermission(Permissions.LocationRead)]
public sealed record GetLocationByRecordNumberQuery(long RecordNumber) : IRequest<LocationDto?>;
