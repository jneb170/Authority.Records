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
    Suspended,
    Closed,
    All,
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
        var now = DateTime.UtcNow;
        var stalledAfterDays = await CaseCommandSupport.GetStalledAfterDaysAsync(db, tenantProvider.GetAgencyId(), cancellationToken);

        var query = CaseQueues.Filter(
            db.CaseReadModels.AsNoTracking()
                .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
                .WhereAgencyScoped(tenantProvider.GetAgencyId()),
            request.Queue,
            tenantProvider.GetUserId(),
            now.AddDays(-stalledAfterDays));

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
        else
        {
            // Working queues show the oldest first so nothing ages unnoticed; finished ones, the latest first.
            query = request.Queue is CaseQueue.Suspended or CaseQueue.Closed or CaseQueue.All
                ? query.OrderByDescending(c => c.StatusChangedAtUtc)
                : query.OrderBy(c => c.OpenedAtUtc);
            rows = await query.Take(MaxRows).ToListAsync(cancellationToken);
        }

        return await CaseListMapper.MapAsync(db, users, rows, now, stalledAfterDays, cancellationToken);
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
        var stalledAfterDays = await CaseCommandSupport.GetStalledAfterDaysAsync(db, tenantProvider.GetAgencyId(), cancellationToken);
        var cutoff = DateTime.UtcNow.AddDays(-stalledAfterDays);

        var rows = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereAgencyScoped(tenantProvider.GetAgencyId())
            .Select(c => new { c.Status, c.PrimaryInvestigatorUserId, c.LastActivityAtUtc, c.AssignedAtUtc })
            .ToListAsync(cancellationToken);

        bool IsOpen(string s) => s != nameof(CaseStatus.Suspended) && s != nameof(CaseStatus.Closed);
        bool IsStalled(string s, DateTime? last, DateTime? assigned) =>
            IsOpen(s) && s != nameof(CaseStatus.Unassigned) &&
            (last is null || last < cutoff) && (assigned is null || assigned < cutoff);

        return new CaseQueueCountsDto(
            Mine:       rows.Count(c => IsOpen(c.Status) && c.PrimaryInvestigatorUserId == userId),
            Unassigned: rows.Count(c => c.Status == nameof(CaseStatus.Unassigned)),
            Open:       rows.Count(c => IsOpen(c.Status)),
            Suspended:  rows.Count(c => c.Status == nameof(CaseStatus.Suspended)),
            Closed:     rows.Count(c => c.Status == nameof(CaseStatus.Closed)),
            Stalled:    rows.Count(c => IsStalled(c.Status, c.LastActivityAtUtc, c.AssignedAtUtc)),
            StalledAfterDays: stalledAfterDays);
    }
}

internal static class CaseQueues
{
    private static readonly string Suspended = nameof(CaseStatus.Suspended);
    private static readonly string Closed = nameof(CaseStatus.Closed);
    private static readonly string Unassigned = nameof(CaseStatus.Unassigned);

    /// <param name="stalledCutoffUtc">For <see cref="CaseQueue.Stalled"/>: nothing logged, written or assigned since this time.</param>
    public static IQueryable<CaseReadModel> Filter(IQueryable<CaseReadModel> query, CaseQueue queue, Guid userId, DateTime stalledCutoffUtc) => queue switch
    {
        CaseQueue.Mine       => query.Where(c => c.PrimaryInvestigatorUserId == userId && c.Status != Suspended && c.Status != Closed),
        CaseQueue.Unassigned => query.Where(c => c.Status == Unassigned),
        CaseQueue.Open       => query.Where(c => c.Status != Suspended && c.Status != Closed),
        CaseQueue.Stalled    => query.Where(c =>
                                    c.Status != Suspended && c.Status != Closed && c.Status != Unassigned &&
                                    (c.LastActivityAtUtc == null || c.LastActivityAtUtc < stalledCutoffUtc) &&
                                    (c.AssignedAtUtc == null || c.AssignedAtUtc < stalledCutoffUtc)),
        CaseQueue.Suspended  => query.Where(c => c.Status == Suspended),
        CaseQueue.Closed     => query.Where(c => c.Status == Closed),
        _                    => query,
    };
}
