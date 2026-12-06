using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsPage;

public sealed class GetIncidentsPageHandler : IRequestHandler<GetIncidentsPageQuery, IncidentsPage>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetIncidentsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public Task<IncidentsPage> Handle(GetIncidentsPageQuery request, CancellationToken cancellationToken) =>
        IncidentListReader.ReadAsync(_dbContext, _tenantProvider, deleted: false, request.Filter,
            request.SortField, request.SortDescending, request.PageNumber, request.PageSize, cancellationToken);
}

public sealed class GetDeletedIncidentsPageHandler : IRequestHandler<GetDeletedIncidentsPageQuery, IncidentsPage>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetDeletedIncidentsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public Task<IncidentsPage> Handle(GetDeletedIncidentsPageQuery request, CancellationToken cancellationToken) =>
        IncidentListReader.ReadAsync(_dbContext, _tenantProvider, deleted: true, request.Filter,
            request.SortField, request.SortDescending, request.PageNumber, request.PageSize, cancellationToken);
}

/// <summary>The query both Incidents list views share: current incidents, or deleted ones.</summary>
internal static class IncidentListReader
{
    public static async Task<IncidentsPage> ReadAsync(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        bool deleted,
        IncidentListFilter? filter,
        string sortField,
        bool sortDescending,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        // Soft-deleted incidents stay in the read model with IsDeleted = true.
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var access = dbContext.Access;
        var query = dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(access)
            .Where(i => i.JurisdictionId == jurisdictionId && i.IsDeleted == deleted);
        // The deleted list shows only the incidents the user's incident.delete reaches (roadmap 1.3, PR 5).
        if (deleted)
            query = query.WhereInScope(access, access.ScopeFor(Permissions.IncidentDelete), i => i.Id, i => i.OwningUnitId);

        filter ??= new IncidentListFilter();

        if (!string.IsNullOrWhiteSpace(filter.IncidentNumContains))
        {
            var term = filter.IncidentNumContains.Trim().ToLower();
            query = query.Where(i => i.IncidentNum.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(filter.StatusContains))
        {
            var status = filter.StatusContains.Trim().ToLower();
            query = query.Where(i => i.Status.ToLower().Contains(status));
        }

        if (filter.CreatedFrom.HasValue)
        {
            var from = filter.CreatedFrom.Value.Date;
            query = query.Where(i => i.CreatedAtUtc >= from);
        }

        if (filter.CreatedTo.HasValue)
        {
            var toExclusive = filter.CreatedTo.Value.Date.AddDays(1);
            query = query.Where(i => i.CreatedAtUtc < toExclusive);
        }

        var hiddenArchived = 0;
        if (!filter.IncludesArchived)
        {
            const string archived = nameof(RecordStatus.Archived);
            hiddenArchived = await query.CountAsync(i => i.Status == archived, cancellationToken);
            query = query.Where(i => i.Status != archived);
        }

        // A reader who cannot read arrests sees no arrest counts (roadmap 1.3), so the list must not be ordered by them
        // either: the order would tell which reports have arrests. The default order applies instead.
        if (sortField == IncidentListSortFields.Arrests && !access.CanReadArrests)
            sortField = string.Empty;

        var (items, totalCount, page) = await Sort(query, sortField, sortDescending)
            .ReadPageAsync(pageNumber, pageSize, cancellationToken);

        var dtos = items.Select(rm => rm.ToDto(access)).ToList();
        return new IncidentsPage(new PagedResult<IncidentDto>(dtos, totalCount, page, pageSize), hiddenArchived);
    }

    private static IOrderedQueryable<IncidentReadModel> Sort(IQueryable<IncidentReadModel> query, string field, bool descending)
    {
        IOrderedQueryable<IncidentReadModel> ordered = (field, descending) switch
        {
            (IncidentListSortFields.RecordNumber, false) => query.OrderBy(i => i.RecordNumber),
            (IncidentListSortFields.RecordNumber, true)  => query.OrderByDescending(i => i.RecordNumber),
            (IncidentListSortFields.IncidentNum,  false) => query.OrderBy(i => i.IncidentNum),
            (IncidentListSortFields.IncidentNum,  true)  => query.OrderByDescending(i => i.IncidentNum),
            (IncidentListSortFields.Description,  false) => query.OrderBy(i => i.Description),
            (IncidentListSortFields.Description,  true)  => query.OrderByDescending(i => i.Description),
            (IncidentListSortFields.Status,       false) => query.OrderBy(i => i.Status),
            (IncidentListSortFields.Status,       true)  => query.OrderByDescending(i => i.Status),
            (IncidentListSortFields.Arrests,      false) => query.OrderBy(i => i.ArrestCount),
            (IncidentListSortFields.Arrests,      true)  => query.OrderByDescending(i => i.ArrestCount),
            (_,                                   false) => query.OrderBy(i => i.CreatedAtUtc),
            _                                            => query.OrderByDescending(i => i.CreatedAtUtc),
        };

        return descending
            ? ordered.ThenByDescending(i => i.RecordNumber).ThenBy(i => i.Id)
            : ordered.ThenBy(i => i.RecordNumber).ThenBy(i => i.Id);
    }
}
