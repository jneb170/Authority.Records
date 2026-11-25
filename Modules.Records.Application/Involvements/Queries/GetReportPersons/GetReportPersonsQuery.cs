using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Involvements.Queries.GetReportPersons;

/// <summary>
/// The persons section of a report: everyone linked to it in a role, ordered by role and
/// number, with the report's copy of each; and, for an incident, the arrestees and cited people
/// of its linked arrests and citations. Another agency's report returns nothing (issue #118).
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetReportPersonsQuery(string OwnerType, Guid OwnerId) : IRequest<ReportPersonsDto>;
