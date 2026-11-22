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
    Suspended,
    Closed,
    All,
}

/// <param name="InvestigatorUserId">With <see cref="CaseQueue.Open"/>, limits the list to one investigator's caseload.</param>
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
        var query = CaseQueues.Filter(
            db.CaseReadModels.AsNoTracking()
                .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
                .WhereAgencyScoped(tenantProvider.GetAgencyId()),
            request.Queue,
            tenantProvider.GetUserId());

        if (request.InvestigatorUserId is { } investigator)
            query = query.Where(c => c.PrimaryInvestigatorUserId == investigator);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(c => c.IncidentNum.Contains(term) || c.IncidentSummary.Contains(term));
        }

        // Working queues show the oldest first so nothing ages unnoticed; finished ones, the latest first.
        query = request.Queue is CaseQueue.Suspended or CaseQueue.Closed or CaseQueue.All
            ? query.OrderByDescending(c => c.StatusChangedAtUtc)
            : query.OrderBy(c => c.OpenedAtUtc);

        var rows = await query.Take(MaxRows).ToListAsync(cancellationToken);
        return await CaseListMapper.MapAsync(db, users, rows, DateTime.UtcNow, cancellationToken);
    }
}

/// <summary>Case counts for the queue tabs and the home page.</summary>
public sealed record GetCaseQueueCountsQuery : IRequest<CaseQueueCountsDto>;

public sealed class GetCaseQueueCountsHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetCaseQueueCountsQuery, CaseQueueCountsDto>
{
    public async Task<CaseQueueCountsDto> Handle(GetCaseQueueCountsQuery request, CancellationToken cancellationToken)
    {
        var userId = tenantProvider.GetUserId();
        var statuses = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereAgencyScoped(tenantProvider.GetAgencyId())
            .Select(c => new { c.Status, c.PrimaryInvestigatorUserId })
            .ToListAsync(cancellationToken);

        bool IsOpen(string s) => s != nameof(CaseStatus.Suspended) && s != nameof(CaseStatus.Closed);

        return new CaseQueueCountsDto(
            Mine:       statuses.Count(c => IsOpen(c.Status) && c.PrimaryInvestigatorUserId == userId),
            Unassigned: statuses.Count(c => c.Status == nameof(CaseStatus.Unassigned)),
            Open:       statuses.Count(c => IsOpen(c.Status)),
            Suspended:  statuses.Count(c => c.Status == nameof(CaseStatus.Suspended)),
            Closed:     statuses.Count(c => c.Status == nameof(CaseStatus.Closed)));
    }
}

internal static class CaseQueues
{
    private static readonly string Suspended = nameof(CaseStatus.Suspended);
    private static readonly string Closed = nameof(CaseStatus.Closed);
    private static readonly string Unassigned = nameof(CaseStatus.Unassigned);

    public static IQueryable<CaseReadModel> Filter(IQueryable<CaseReadModel> query, CaseQueue queue, Guid userId) => queue switch
    {
        CaseQueue.Mine       => query.Where(c => c.PrimaryInvestigatorUserId == userId && c.Status != Suspended && c.Status != Closed),
        CaseQueue.Unassigned => query.Where(c => c.Status == Unassigned),
        CaseQueue.Open       => query.Where(c => c.Status != Suspended && c.Status != Closed),
        CaseQueue.Suspended  => query.Where(c => c.Status == Suspended),
        CaseQueue.Closed     => query.Where(c => c.Status == Closed),
        _                    => query,
    };
}
