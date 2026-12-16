using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Queries.GetNamesPage;

public sealed class GetNamesPageHandler : IRequestHandler<GetNamesPageQuery, PagedResult<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly TimeProvider _time;

    /// <param name="time">The clock that dates the agency's today, which bounds a typed date or year of birth.</param>
    public GetNamesPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, TimeProvider? time = null)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _time           = time ?? TimeProvider.System;
    }

    public async Task<PagedResult<NameDto>> Handle(GetNamesPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var match = request.Criteria.NeedsMatcher()
            ? await NameMatchContext.ReadAsync(_dbContext, jurisdictionId, _time, cancellationToken)
            : null;
        var query = _dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
            .ApplySearch(request.Criteria, match);

        var (rows, totalCount, page) = await Sort(query, request.SortField, request.SortDescending)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        return new PagedResult<NameDto>(rows.Select(r => r.ToDto()).ToList(), totalCount, page, request.PageSize);
    }

    private static IOrderedQueryable<NameReadModel> Sort(IQueryable<NameReadModel> query, string field, bool descending)
    {
        IOrderedQueryable<NameReadModel> ordered = (field, descending) switch
        {
            (NameListSortFields.NameType,    false) => query.OrderBy(n => n.NameType),
            (NameListSortFields.NameType,    true)  => query.OrderByDescending(n => n.NameType),
            (NameListSortFields.LastName,    false) => query.OrderBy(n => n.LastOrBusinessName).ThenBy(n => n.FirstName),
            (NameListSortFields.LastName,    true)  => query.OrderByDescending(n => n.LastOrBusinessName).ThenByDescending(n => n.FirstName),
            (NameListSortFields.FirstName,   false) => query.OrderBy(n => n.FirstName).ThenBy(n => n.LastOrBusinessName),
            (NameListSortFields.FirstName,   true)  => query.OrderByDescending(n => n.FirstName).ThenByDescending(n => n.LastOrBusinessName),
            (NameListSortFields.DateOfBirth, false) => query.OrderBy(n => n.DateOfBirth),
            (NameListSortFields.DateOfBirth, true)  => query.OrderByDescending(n => n.DateOfBirth),
            // Older date of birth means greater age.
            (NameListSortFields.Age,         false) => query.OrderByDescending(n => n.DateOfBirth),
            (NameListSortFields.Age,         true)  => query.OrderBy(n => n.DateOfBirth),
            (_,                              false) => query.OrderBy(n => n.RecordNumber),
            _                                       => query.OrderByDescending(n => n.RecordNumber),
        };

        // Tie-breakers so every row has one place in the order and pages never overlap.
        return descending
            ? ordered.ThenByDescending(n => n.RecordNumber).ThenBy(n => n.Id)
            : ordered.ThenBy(n => n.RecordNumber).ThenBy(n => n.Id);
    }
}
