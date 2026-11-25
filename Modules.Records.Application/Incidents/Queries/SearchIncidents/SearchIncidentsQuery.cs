using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.SearchIncidents;

/// <summary>
/// Full-text incident search. Matches against record number, incident number,
/// description, CFS number, and local number.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
public sealed record SearchIncidentsQuery(string? Term) : IRequest<IReadOnlyList<IncidentDto>>;
