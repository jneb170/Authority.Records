using Modules.Records.Domain.Common;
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
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetCitationsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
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

        // The date range is on each citation's own calendar: the wall-clock column holds the same local time as the
        // #134 instant plus its stored offset.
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

        var (page, totalCount, pageNumber) = await Sort(query, request.SortField, request.SortDescending, LegacyUtcShiftMinutes(_tenantProvider.GetAgencyId()))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var dtos = await CitationDtoMapper.ToDtosAsync(page, _dbContext, cancellationToken);
        return new PagedResult<CitationDto>(dtos, totalCount, pageNumber, request.PageSize);
    }

    private static IOrderedQueryable<CitationReadModel> Sort(IQueryable<CitationReadModel> query, string field, bool descending, double legacyUtcShiftMinutes)
    {
        IOrderedQueryable<CitationReadModel> ordered = (field, descending) switch
        {
            (CitationListSortFields.CitationNum, false) => query.OrderBy(c => c.CitationNum),
            (CitationListSortFields.CitationNum, true)  => query.OrderByDescending(c => c.CitationNum),
            (CitationListSortFields.Description, false) => query.OrderBy(c => c.Description),
            (CitationListSortFields.Description, true)  => query.OrderByDescending(c => c.Description),
            (CitationListSortFields.IssueDate,   false) => query.OrderBy(c => c.IssuedAtUtc ?? c.IssueDate.AddMinutes(legacyUtcShiftMinutes)),
            (CitationListSortFields.IssueDate,   true)  => query.OrderByDescending(c => c.IssuedAtUtc ?? c.IssueDate.AddMinutes(legacyUtcShiftMinutes)),
            (CitationListSortFields.Issued,      false) => query.OrderBy(c => c.IsIssued),
            (CitationListSortFields.Issued,      true)  => query.OrderByDescending(c => c.IsIssued),
            (_,                                  false) => query.OrderBy(c => c.RecordNumber),
            _                                           => query.OrderByDescending(c => c.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(c => c.RecordNumber).ThenBy(c => c.Id)
            : ordered.ThenBy(c => c.RecordNumber).ThenBy(c => c.Id);
    }

    /// <summary>
    /// #134: minutes to add to the wall-clock column of a row the startup backfill has not reached yet, so it sorts
    /// among the UTC instants: the agency zone's offset now, which is the row's own offset unless it falls in the
    /// other daylight-saving season, and then within an hour of it.
    /// </summary>
    private double LegacyUtcShiftMinutes(Guid agencyId)
        => -(_timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null)).GetUtcOffset(DateTime.UtcNow).TotalMinutes;
}
