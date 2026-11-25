using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;

[RequiresPermission(Permissions.CitationRead)]
public sealed record GetCitationByRecordNumberQuery(long RecordNumber) : IRequest<CitationDto?>;
