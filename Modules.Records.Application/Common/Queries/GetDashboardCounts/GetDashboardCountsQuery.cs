using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetDashboardCounts;

/// <summary>
/// Real record counts for the dashboard tiles in the active agency (issue #100): records created since
/// <see cref="SinceUtc"/>, plus how many incidents in the agency are Open now, whenever they were created
/// (issue #135, decided in #196). The tiles used to
/// count rows by type within the 20-item activity feed, so they always added up to 20 or less.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record GetDashboardCountsQuery(DateTime SinceUtc) : IRequest<DashboardCountsDto>;

/// <summary>
/// The dashboard's counts. A count of a record type the reader cannot read (its module switched off, or its read
/// permission missing) is null, never 0: it is withheld, not "none" (roadmap 1.3).
/// </summary>
public sealed record DashboardCountsDto(
    int? NewIncidents,
    int? OpenIncidents,
    int? NewArrests,
    int? NewCitations,
    int? CitationsNeedingCorrection = 0);
