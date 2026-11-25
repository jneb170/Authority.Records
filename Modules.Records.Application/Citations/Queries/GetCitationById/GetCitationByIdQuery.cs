using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationById;

[RequiresPermission(Permissions.CitationRead)]
public sealed record GetCitationByIdQuery(Guid CitationId) : IRequest<CitationDto?>;
