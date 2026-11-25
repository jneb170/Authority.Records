using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;

/// <summary>Lists the narratives linked to a given owner (e.g. an Incident), ordered for display.</summary>
[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetNarrativesByOwnerQuery(string OwnerType, Guid OwnerId)
    : IRequest<IReadOnlyList<NarrativeDto>>;
