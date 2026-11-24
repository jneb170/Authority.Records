using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetDashboardCounts;

/// <summary>
/// Real record counts for the dashboard tiles in the active agency (issue #100): records created since
/// <see cref="SinceUtc"/>, plus how many of those new incidents are Open now (issue #135). The tiles used to
/// count rows by type within the 20-item activity feed, so they always added up to 20 or less.
/// </summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetDashboardCountsQuery(DateTime SinceUtc) : IRequest<DashboardCountsDto>;

public sealed record DashboardCountsDto(
    int NewIncidents,
    int NewIncidentsOpen,
    int NewArrests,
    int NewCitations);
