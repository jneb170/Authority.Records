using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;

[RequiresPermission(Permissions.ArrestRead)]
public sealed record GetArrestByRecordNumberQuery(long RecordNumber) : IRequest<ArrestDto?>;
