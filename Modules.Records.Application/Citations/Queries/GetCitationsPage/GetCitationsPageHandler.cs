using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsPage;

public sealed class GetCitationsPageHandler : IRequestHandler<GetCitationsPageQuery, PagedResult<CitationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetCitationsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<PagedResult<CitationDto>> Handle(GetCitationsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereAgencyScoped(_tenantProvider.GetAgencyId())
            .Where(c => c.JurisdictionId == jurisdictionId);

        if (!string.IsNullOrWhiteSpace(request.DescriptionContains))
        {
            var term = request.DescriptionContains.Trim().ToLower();
            query = query.Where(c => c.Description.ToLower().Contains(term));
        }

        if (request.IssuedFrom.HasValue)
        {
            var from = request.IssuedFrom.Value.Date;
            query = query.Where(c => c.IssueDate >= from);
        }

        if (request.IssuedTo.HasValue)
        {
            var toExclusive = request.IssuedTo.Value.Date.AddDays(1);
            query = query.Where(c => c.IssueDate < toExclusive);
        }

        if (request.IsIssued.HasValue)
            query = query.Where(c => c.IsIssued == request.IsIssued.Value);

        if (request.NeedsCorrection)
        {
            var needingCorrection = CitationIssueReadiness.IssuedNeedingCorrection(_dbContext);
            query = query.Where(c => c.IsIssued && needingCorrection.Contains(c.Id));
        }

        var (page, totalCount, pageNumber) = await Sort(query, request.SortField, request.SortDescending)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var dtos = await CitationDtoMapper.ToDtosAsync(page, _dbContext, cancellationToken);
        return new PagedResult<CitationDto>(dtos, totalCount, pageNumber, request.PageSize);
    }

    private static IOrderedQueryable<CitationReadModel> Sort(IQueryable<CitationReadModel> query, string field, bool descending)
    {
        IOrderedQueryable<CitationReadModel> ordered = (field, descending) switch
        {
            (CitationListSortFields.CitationNum, false) => query.OrderBy(c => c.CitationNum),
            (CitationListSortFields.CitationNum, true)  => query.OrderByDescending(c => c.CitationNum),
            (CitationListSortFields.Description, false) => query.OrderBy(c => c.Description),
            (CitationListSortFields.Description, true)  => query.OrderByDescending(c => c.Description),
            (CitationListSortFields.IssueDate,   false) => query.OrderBy(c => c.IssueDate),
            (CitationListSortFields.IssueDate,   true)  => query.OrderByDescending(c => c.IssueDate),
            (CitationListSortFields.Issued,      false) => query.OrderBy(c => c.IsIssued),
            (CitationListSortFields.Issued,      true)  => query.OrderByDescending(c => c.IsIssued),
            (_,                                  false) => query.OrderBy(c => c.RecordNumber),
            _                                           => query.OrderByDescending(c => c.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(c => c.RecordNumber).ThenBy(c => c.Id)
            : ordered.ThenBy(c => c.RecordNumber).ThenBy(c => c.Id);
    }
}
