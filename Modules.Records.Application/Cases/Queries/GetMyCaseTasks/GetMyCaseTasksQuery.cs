using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.ReadModels;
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
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetMyCaseTasksQuery, IReadOnlyList<CaseTaskListItemDto>>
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
        // Victim pseudonyms (roadmap 1.27): a task's instructions, its cancel reason and its incident's summary, with the
        // details of a victim with a pseudonym on the case's incident replaced for a caller who may not see them, as the
        // case screen shows them.
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, cases.Values.Select(c => (Guid?)c.IncidentId), cancellationToken);
        var summary = await ScreenPseudonyms.SummariesAsync(
            db, screens, cases.Values.Select(c => (c.IncidentId, (string?)c.IncidentSummary)), CaseReadModel.MaxSummaryLength, cancellationToken);

        return dtos
            .Where(t => cases.ContainsKey(t.CaseId))
            .Select(t =>
            {
                var c = cases[t.CaseId];
                var screen = screens.For(c.IncidentId);
                return new CaseTaskListItemDto(
                    t with { Instructions = screen.Text(t.Instructions) ?? t.Instructions, CancelReason = screen.Text(t.CancelReason) },
                    c.IncidentRecordNumber,
                    c.IncidentNum,
                    summary(c.IncidentId, c.IncidentSummary),
                    c.Status,
                    c.PrimaryInvestigatorUserId is { } id ? investigators.GetValueOrDefault(id) : null);
            })
            .ToList();
    }
}
