using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Queries.GetMyCaseTasks;

/// <summary>
/// The signed-in user's open tasks on every case in the agency, overdue and soonest due first.
/// Includes tasks on cases someone else investigates: that is how a patrol officer sees the
/// canvass an investigator handed them.
/// </summary>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.List)]
public sealed record GetMyCaseTasksQuery : IRequest<IReadOnlyList<CaseTaskListItemDto>>;

public sealed class GetMyCaseTasksHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users) : IRequestHandler<GetMyCaseTasksQuery, IReadOnlyList<CaseTaskListItemDto>>
{
    private const int MaxRows = 500;

    public async Task<IReadOnlyList<CaseTaskListItemDto>> Handle(GetMyCaseTasksQuery request, CancellationToken cancellationToken)
    {
        CaseCommandSupport.EnsureCanReadCases(db.Access);
        var agencyId = tenantProvider.GetAgencyId();
        var tasks = await CaseTaskQueries.OpenTasksFor(db, tenantProvider.GetUserId())
            .OrderBy(t => t.DueOn)
            .ThenBy(t => t.AssignedOnUtc)
            .Take(MaxRows)
            .ToListAsync(cancellationToken);
        if (tasks.Count == 0)
            return [];

        var caseIds = tasks.Select(t => t.CaseId).Distinct().ToList();
        var cases = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereVisibleTo(db.Access)
            .Listed()
            .Where(c => caseIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        var investigators = await users.GetDisplayNamesAsync(
            cases.Values.Where(c => c.PrimaryInvestigatorUserId.HasValue).Select(c => c.PrimaryInvestigatorUserId!.Value),
            cancellationToken);

        var clock = await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, cancellationToken);
        var dtos = await CaseTaskQueries.ToDtosAsync(db, users, tasks, agencyId, clock, cancellationToken);

        return dtos
            .Where(t => cases.ContainsKey(t.CaseId))
            .Select(t =>
            {
                var c = cases[t.CaseId];
                return new CaseTaskListItemDto(
                    t,
                    c.IncidentRecordNumber,
                    c.IncidentNum,
                    c.IncidentSummary,
                    c.Status,
                    c.PrimaryInvestigatorUserId is { } id ? investigators.GetValueOrDefault(id) : null);
            })
            .ToList();
    }
}
