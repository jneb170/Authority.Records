using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.FieldContacts;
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
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetCitationsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<CitationDto>> Handle(GetCitationsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(c => c.JurisdictionId == jurisdictionId);

        if (!string.IsNullOrWhiteSpace(request.DescriptionContains))
        {
            var term = request.DescriptionContains.Trim().ToLower();
            query = query.Where(c => c.Description.ToLower().Contains(term));
        }

        string? numberTerm = null;
        if (!string.IsNullOrWhiteSpace(request.CitationNumber))
        {
            numberTerm = request.CitationNumber.Trim().ToLower();
            query = query.Where(c => c.CitationNum.ToLower().Contains(numberTerm));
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

        if (request.StopDataMissing)
        {
            var missing = await StopRecords.MissingDataAsync(_dbContext, InvolvementOwnerTypes.Citation, cancellationToken);
            query = query.Where(c => missing.Contains(c.Id));
        }

        if (request.NeedsCorrection)
        {
            var needingCorrection = CitationIssueReadiness.IssuedNeedingCorrection(_dbContext);
            query = query.Where(c => c.IsIssued && needingCorrection.Contains(c.Id));
        }

        var (page, totalCount, pageNumber) = await Sort(query, request.SortField, request.SortDescending, LegacyUtcShiftMinutes(_tenantProvider.GetAgencyId()), numberTerm)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var dtos = await CitationDtoMapper.ToDtosAsync(page, _dbContext, _currentUser, cancellationToken);
        return new PagedResult<CitationDto>(dtos, totalCount, pageNumber, request.PageSize);
    }

    /// <remarks>
    /// The issue date sorts by the instant, computed from the wall-clock column: less its stored #134 offset, which is
    /// <c>IssuedAtUtc</c> (the citation keeps the two naming the same instant), or moved by the agency's offset on a
    /// row the backfill has not reached. Coalescing <c>IssuedAtUtc</c> with the wall-clock column instead puts
    /// timestamp with and without time zone in one expression, which PostgreSQL refuses (roadmap 1.6D). The one
    /// difference: a time saved before #134 inside a spring-forward gap keeps its wall clock and sorts an hour early.
    /// </remarks>
    /// <param name="numberTerm">A typed citation number, lower-cased: the citation whose number it is first, then numbers
    /// starting with it, ahead of the chosen sort (as the incident and case searches rank a number).</param>
    private static IOrderedQueryable<CitationReadModel> Sort(
        IQueryable<CitationReadModel> query, string field, bool descending, double legacyUtcShiftMinutes, string? numberTerm = null)
    {
        IOrderedQueryable<CitationReadModel> By<TKey>(System.Linq.Expressions.Expression<Func<CitationReadModel, TKey>> key, bool desc)
        {
            if (numberTerm is null)
                return desc ? query.OrderByDescending(key) : query.OrderBy(key);
            var ranked = query.OrderBy(c => c.CitationNum.ToLower() == numberTerm ? 0 : c.CitationNum.ToLower().StartsWith(numberTerm) ? 1 : 2);
            return desc ? ranked.ThenByDescending(key) : ranked.ThenBy(key);
        }

        IOrderedQueryable<CitationReadModel> ordered = (field, descending) switch
        {
            (CitationListSortFields.CitationNum, var d) => By(c => c.CitationNum, d),
            (CitationListSortFields.Description, var d) => By(c => c.Description, d),
            (CitationListSortFields.IssueDate,   var d) => By(c => c.IssueDate.AddMinutes(c.IssuedAtOffsetMinutes != null ? -c.IssuedAtOffsetMinutes.Value : legacyUtcShiftMinutes), d),
            (CitationListSortFields.Issued,      var d) => By(c => c.IsIssued, d),
            (_,                                  var d) => By(c => c.RecordNumber, d),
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
