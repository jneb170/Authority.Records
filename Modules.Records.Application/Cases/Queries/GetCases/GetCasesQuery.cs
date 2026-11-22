using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCases;

public enum CaseQueue
{
    /// <summary>Open cases where the signed-in user is primary investigator.</summary>
    Mine,
    /// <summary>Waiting for a supervisor to assign them, oldest first.</summary>
    Unassigned,
    /// <summary>Every open case: unassigned, active and pending.</summary>
    Open,
    /// <summary>
    /// Assigned, open cases with no activity or supplement in the agency's
    /// <c>CaseStalledAfterDays</c>, quietest first.
    /// </summary>
    Stalled,
    /// <summary>
    /// Open cases with a task past its due date, or active cases whose progress supplement is past
    /// due under the agency's <c>CaseSupplementIntervalDays</c>; longest overdue first.
    /// </summary>
    Overdue,
    Suspended,
    Closed,
    All,
    /// <summary>
    /// New cases waiting for the screening decision (unassigned, never assigned, not screened):
    /// felonies first, then the highest solvability score, then the oldest. Cases whose factors
    /// were never recorded come after scored ones.
    /// </summary>
    Screening,
    /// <summary>Suspension and closure requests waiting for a supervisor, oldest request first.</summary>
    Approvals,
}

/// <param name="InvestigatorUserId">With <see cref="CaseQueue.Open"/>, limits the list to one investigator's caseload.</param>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetCasesQuery(CaseQueue Queue, Guid? InvestigatorUserId = null, string? Search = null)
    : IRequest<IReadOnlyList<CaseListItemDto>>;

public sealed class GetCasesHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users) : IRequestHandler<GetCasesQuery, IReadOnlyList<CaseListItemDto>>
{
    private const int MaxRows = 500;

    public async Task<IReadOnlyList<CaseListItemDto>> Handle(GetCasesQuery request, CancellationToken cancellationToken)
    {
        var clock = await CaseCommandSupport.GetClockAsync(db, tenantProvider.GetAgencyId(), DateTime.UtcNow, cancellationToken);
        var screening = await CaseCommandSupport.GetScreeningSettingsAsync(db, tenantProvider.GetAgencyId(), cancellationToken);

        var query = CaseQueues.Filter(
            db.CaseReadModels.AsNoTracking()
                .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
                .WhereAgencyScoped(tenantProvider.GetAgencyId()),
            request.Queue,
            tenantProvider.GetUserId(),
            clock);

        if (request.InvestigatorUserId is { } investigator)
            query = query.Where(c => c.PrimaryInvestigatorUserId == investigator);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(c => c.IncidentNum.Contains(term) || c.IncidentSummary.Contains(term));
        }

        List<CaseReadModel> rows;
        if (request.Queue == CaseQueue.Stalled)
        {
            // Quietest first. "Quiet since" is the later of two columns, so sort after loading;
            // the filter has already narrowed this to cases nobody has touched in weeks.
            rows = (await query.ToListAsync(cancellationToken))
                .OrderBy(CaseListMapper.QuietSince)
                .Take(MaxRows)
                .ToList();
        }
        else if (request.Queue == CaseQueue.Overdue)
        {
            // Longest overdue first, by the earlier of the task and supplement due dates.
            rows = (await query.ToListAsync(cancellationToken))
                .OrderBy(r => CaseListMapper.OverdueSince(r, clock))
                .ThenBy(r => r.OpenedAtUtc)
                .Take(MaxRows)
                .ToList();
        }
        else if (request.Queue == CaseQueue.Screening)
        {
            // The score depends on the agency's weights, so sort after loading; seriousness first,
            // because most agencies assign every felony whatever its leads.
            var loaded = await query.ToListAsync(cancellationToken);
            var mapped = await CaseListMapper.MapAsync(db, users, loaded, clock, screening, cancellationToken);
            return mapped
                .OrderByDescending(c => c.IsFelony)
                .ThenBy(c => c.SolvabilityScore is null ? 1 : 0)
                .ThenByDescending(c => c.SolvabilityScore ?? 0)
                .ThenBy(c => c.OpenedAtUtc)
                .Take(MaxRows)
                .ToList();
        }
        else if (request.Queue == CaseQueue.Approvals)
        {
            rows = await query.OrderBy(c => c.PendingRequestedAtUtc).Take(MaxRows).ToListAsync(cancellationToken);
        }
        else
        {
            // Working queues show the oldest first so nothing ages unnoticed; finished ones, the latest first.
            query = request.Queue is CaseQueue.Suspended or CaseQueue.Closed or CaseQueue.All
                ? query.OrderByDescending(c => c.StatusChangedAtUtc)
                : query.OrderBy(c => c.OpenedAtUtc);
            rows = await query.Take(MaxRows).ToListAsync(cancellationToken);
        }

        return await CaseListMapper.MapAsync(db, users, rows, clock, screening, cancellationToken);
    }
}

/// <summary>Case counts for the queue tabs and the home page.</summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetCaseQueueCountsQuery : IRequest<CaseQueueCountsDto>;

public sealed class GetCaseQueueCountsHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetCaseQueueCountsQuery, CaseQueueCountsDto>
{
    public async Task<CaseQueueCountsDto> Handle(GetCaseQueueCountsQuery request, CancellationToken cancellationToken)
    {
        var userId = tenantProvider.GetUserId();
        var clock = await CaseCommandSupport.GetClockAsync(db, tenantProvider.GetAgencyId(), DateTime.UtcNow, cancellationToken);
        var cutoff = clock.StalledCutoffUtc;
        var screening = await CaseCommandSupport.GetScreeningSettingsAsync(db, tenantProvider.GetAgencyId(), cancellationToken);

        var rows = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereAgencyScoped(tenantProvider.GetAgencyId())
            .ToListAsync(cancellationToken);

        bool IsOpen(string s) => s != nameof(CaseStatus.Suspended) && s != nameof(CaseStatus.Closed);
        bool IsStalled(CaseReadModel c) =>
            IsOpen(c.Status) && c.Status != nameof(CaseStatus.Unassigned) &&
            (c.LastActivityAtUtc is null || c.LastActivityAtUtc < cutoff) && (c.AssignedAtUtc is null || c.AssignedAtUtc < cutoff);

        var myTaskDueDates = await CaseTaskQueries.OpenTasksFor(db, userId)
            .Select(t => t.DueOn)
            .ToListAsync(cancellationToken);

        return new CaseQueueCountsDto(
            Mine:       rows.Count(c => IsOpen(c.Status) && c.PrimaryInvestigatorUserId == userId),
            Unassigned: rows.Count(c => c.Status == nameof(CaseStatus.Unassigned)),
            Open:       rows.Count(c => IsOpen(c.Status)),
            Suspended:  rows.Count(c => c.Status == nameof(CaseStatus.Suspended)),
            Closed:     rows.Count(c => c.Status == nameof(CaseStatus.Closed)),
            Stalled:    rows.Count(IsStalled),
            StalledAfterDays: clock.StalledAfterDays,
            Overdue:    rows.Count(c => CaseListMapper.OverdueSince(c, clock) is not null),
            MyTasks:    myTaskDueDates.Count,
            MyOverdueTasks: myTaskDueDates.Count(d => d < clock.Today),
            SupplementIntervalDays: clock.SupplementIntervalDays,
            ToScreen:   rows.Count(c => c.AwaitingScreening),
            SolvabilityWeighted: screening.Weights.IsWeighted,
            AwaitingApproval: rows.Count(c => c.PendingRequestKind != null),
            MyReturnedRequests: rows.Count(c => c.RequestReturnedAtUtc != null && c.PrimaryInvestigatorUserId == userId));
    }
}

internal static class CaseQueues
{
    private static readonly string Suspended = nameof(CaseStatus.Suspended);
    private static readonly string Closed = nameof(CaseStatus.Closed);
    private static readonly string Unassigned = nameof(CaseStatus.Unassigned);
    private static readonly string Active = nameof(CaseStatus.Active);

    public static IQueryable<CaseReadModel> Filter(IQueryable<CaseReadModel> query, CaseQueue queue, Guid userId, CaseClock clock)
    {
        var stalledCutoffUtc = clock.StalledCutoffUtc;
        return queue switch
        {
            CaseQueue.Mine       => query.Where(c => c.PrimaryInvestigatorUserId == userId && c.Status != Suspended && c.Status != Closed),
            CaseQueue.Unassigned => query.Where(c => c.Status == Unassigned),
            CaseQueue.Open       => query.Where(c => c.Status != Suspended && c.Status != Closed),
            CaseQueue.Stalled    => query.Where(c =>
                                        c.Status != Suspended && c.Status != Closed && c.Status != Unassigned &&
                                        (c.LastActivityAtUtc == null || c.LastActivityAtUtc < stalledCutoffUtc) &&
                                        (c.AssignedAtUtc == null || c.AssignedAtUtc < stalledCutoffUtc)),
            CaseQueue.Overdue    => Overdue(query, clock),
            CaseQueue.Suspended  => query.Where(c => c.Status == Suspended),
            CaseQueue.Closed     => query.Where(c => c.Status == Closed),
            CaseQueue.Screening  => query.Where(c => c.AwaitingScreening),
            CaseQueue.Approvals  => query.Where(c => c.PendingRequestKind != null),
            _                    => query,
        };
    }

    /// <summary>
    /// The SQL form of <see cref="CaseListMapper.OverdueSince"/>: an open task due before today, or
    /// an active case whose supplement clock (latest of the move to Active, the assignment and the
    /// last supplement) started before the supplement cutoff.
    /// </summary>
    private static IQueryable<CaseReadModel> Overdue(IQueryable<CaseReadModel> query, CaseClock clock)
    {
        var today = clock.Today;
        var open = query.Where(c => c.Status != Suspended && c.Status != Closed);
        if (clock.SupplementCutoffUtc is not { } cutoff)
            return open.Where(c => c.NextTaskDueOn != null && c.NextTaskDueOn < today);

        return open.Where(c =>
            (c.NextTaskDueOn != null && c.NextTaskDueOn < today) ||
            (c.Status == Active &&
             c.StatusChangedAtUtc < cutoff &&
             (c.AssignedAtUtc == null || c.AssignedAtUtc < cutoff) &&
             (c.LastSupplementAtUtc == null || c.LastSupplementAtUtc < cutoff)));
    }
}
