using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;

[RequiresPermission(Permissions.IncidentRead)]
public sealed record GetIncidentByRecordNumberQuery(long RecordNumber) : IRequest<IncidentDto?>;
