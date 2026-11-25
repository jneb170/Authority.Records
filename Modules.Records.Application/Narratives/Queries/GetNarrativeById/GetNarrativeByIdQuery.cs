using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativeById;

[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetNarrativeByIdQuery(Guid Id) : IRequest<NarrativeDto?>;
