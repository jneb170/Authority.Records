using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsPage;

public sealed class GetArrestsPageHandler : IRequestHandler<GetArrestsPageQuery, PagedResult<ArrestDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyTimeZoneProvider? _timeZones;
    private readonly TimeProvider _clock;

    public GetArrestsPageHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyTimeZoneProvider? timeZones = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<ArrestDto>> Handle(GetArrestsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var arrests = _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(a => a.JurisdictionId == jurisdictionId);

        if (request.StopDataMissing)
        {
            var missing = await StopRecords.MissingDataAsync(_dbContext, InvolvementOwnerTypes.Arrest, cancellationToken);
            arrests = arrests.Where(a => missing.Contains(a.Id));
        }

        if (request.TrackingMissing)
        {
            var lacking = await ArrestsLackingNumber.QueryAsync(_dbContext, cancellationToken);
            arrests = arrests.Where(a => lacking.Contains(a.Id));
        }

        if (request.MagistrateDue)
        {
            var due = await ArrestsHeld.MagistrateDueAsync(_dbContext, _clock.GetUtcNow().UtcDateTime, cancellationToken);
            arrests = arrests.Where(a => due.Contains(a.Id));
        }

        if (request.PastCustodyLimit)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var past = await ArrestsHeld.PastALimitAsync(_dbContext, now, cancellationToken);
            var juveniles = await JuvenileCustody.PastProcessingAsync(_dbContext, now, cancellationToken);
            arrests = arrests.Where(a => past.Contains(a.Id) || juveniles.Contains(a.Id));
        }

        if (request.JuvenileDue)
        {
            var due = await JuvenileCustody.NeedingSomeoneAsync(_dbContext, _clock.GetUtcNow().UtcDateTime, cancellationToken);
            arrests = arrests.Where(a => due.Contains(a.Id));
        }

        // The date range is on each arrest's own calendar: the wall-clock column holds the same local time as the
        // #134 instant plus its stored offset, so "arrests on 3 March" means 3 March where each was made.
        if (request.ArrestedFrom.HasValue)
        {
            var from = request.ArrestedFrom.Value.Date;
            arrests = arrests.Where(a => a.ArrestedAt >= from);
        }

        if (request.ArrestedTo.HasValue)
        {
            var toExclusive = request.ArrestedTo.Value.Date.AddDays(1);
            arrests = arrests.Where(a => a.ArrestedAt < toExclusive);
        }

        if (!string.IsNullOrWhiteSpace(request.StatusContains))
        {
            var status = request.StatusContains.Trim().ToLower();
            arrests = arrests.Where(a => a.Status.ToLower().Contains(status));
        }

        // The suspect's name lives on the name read model; join it so the suspect filter and
        // sort run in the database too. An arrest with no linked name keeps its row. A reader who cannot read names
        // filters and sorts on the arrest's own record of the person, the name the list shows them (roadmap 1.3):
        // the index's current name, searched letter by letter, would tell what the answer withholds.
        var rows = _dbContext.Access.CanReadNames
            ? from a in arrests
              join n in _dbContext.NameReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access) on a.NameId equals (Guid?)n.Id into linked
              from n in linked.DefaultIfEmpty()
              select new ArrestRow
              {
                  Arrest = a,
                  SuspectLast = n == null ? null : n.LastOrBusinessName,
                  SuspectFirst = n == null ? null : n.FirstName
              }
            : from a in arrests
              join s in _dbContext.ArrestNameSnapshots.AsNoTracking() on a.Id equals s.ArrestId into snapshots
              from s in snapshots.DefaultIfEmpty()
              select new ArrestRow
              {
                  Arrest = a,
                  SuspectLast = s == null ? null : s.LastOrBusinessName,
                  SuspectFirst = s == null ? null : s.FirstName
              };

        if (!string.IsNullOrWhiteSpace(request.SuspectContains))
        {
            var term = request.SuspectContains.Trim().ToLower();
            rows = rows.Where(r =>
                (r.SuspectLast != null && r.SuspectLast.ToLower().Contains(term)) ||
                (r.SuspectFirst != null && r.SuspectFirst.ToLower().Contains(term)) ||
                (r.SuspectLast != null && r.SuspectFirst != null &&
                    (r.SuspectLast + ", " + r.SuspectFirst).ToLower().Contains(term)));
        }

        var (page, totalCount, pageNumber) = await Sort(rows, request.SortField, request.SortDescending, LegacyUtcShiftMinutes(_tenantProvider.GetAgencyId()))
            .Select(r => r.Arrest)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var dtos = await ArrestDtoMapper.ToDtosAsync(page, _dbContext, _currentUser, cancellationToken);
        // Post-MVP item 1, PR 2: the list's Officer column (the arresting officer).
        var officers = await OfficersOfRecordReader.ForArrestsAsync(_dbContext, dtos.Select(a => a.Id).ToList(), cancellationToken);
        dtos = [.. dtos.Select(a => officers.TryGetValue(a.Id, out var named) ? a with { Officers = named } : a)];
        return new PagedResult<ArrestDto>(dtos, totalCount, pageNumber, request.PageSize);
    }

    /// <remarks>
    /// "Arrested at" sorts by the instant, computed from the wall-clock column: less its stored #134 offset, which is
    /// <c>ArrestedAtUtc</c> (<c>Arrest.RecordArrestTime</c> keeps the two naming the same instant), or moved by the
    /// agency's offset on a row the backfill has not reached. Coalescing <c>ArrestedAtUtc</c> with the wall-clock
    /// column instead puts timestamp with and without time zone in one expression, which PostgreSQL refuses (roadmap
    /// 1.6D). The one difference: a time saved before #134 inside a spring-forward gap, which did not exist, keeps its
    /// wall clock and sorts an hour before its instant, among that hour's arrests.
    /// </remarks>
    private static IOrderedQueryable<ArrestRow> Sort(IQueryable<ArrestRow> rows, string field, bool descending, double legacyUtcShiftMinutes)
    {
        IOrderedQueryable<ArrestRow> ordered = (field, descending) switch
        {
            (ArrestListSortFields.ArrestNum,  false) => rows.OrderBy(r => r.Arrest.ArrestNum),
            (ArrestListSortFields.ArrestNum,  true)  => rows.OrderByDescending(r => r.Arrest.ArrestNum),
            (ArrestListSortFields.Suspect,    false) => rows.OrderBy(r => r.SuspectLast).ThenBy(r => r.SuspectFirst),
            (ArrestListSortFields.Suspect,    true)  => rows.OrderByDescending(r => r.SuspectLast).ThenByDescending(r => r.SuspectFirst),
            (ArrestListSortFields.ArrestedAt, false) => rows.OrderBy(r => r.Arrest.ArrestedAt.AddMinutes(r.Arrest.ArrestedAtOffsetMinutes != null ? -r.Arrest.ArrestedAtOffsetMinutes.Value : legacyUtcShiftMinutes)),
            (ArrestListSortFields.ArrestedAt, true)  => rows.OrderByDescending(r => r.Arrest.ArrestedAt.AddMinutes(r.Arrest.ArrestedAtOffsetMinutes != null ? -r.Arrest.ArrestedAtOffsetMinutes.Value : legacyUtcShiftMinutes)),
            (ArrestListSortFields.Status,     false) => rows.OrderBy(r => r.Arrest.Status),
            (ArrestListSortFields.Status,     true)  => rows.OrderByDescending(r => r.Arrest.Status),
            (_,                               false) => rows.OrderBy(r => r.Arrest.RecordNumber),
            _                                        => rows.OrderByDescending(r => r.Arrest.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(r => r.Arrest.RecordNumber).ThenBy(r => r.Arrest.Id)
            : ordered.ThenBy(r => r.Arrest.RecordNumber).ThenBy(r => r.Arrest.Id);
    }

    private sealed class ArrestRow
    {
        public required ArrestReadModel Arrest { get; init; }
        public string? SuspectLast { get; init; }
        public string? SuspectFirst { get; init; }
    }

    /// <summary>
    /// #134: minutes to add to the wall-clock column of a row the startup backfill has not reached yet, so it sorts
    /// among the UTC instants: the agency zone's offset now, which is the row's own offset unless it falls in the
    /// other daylight-saving season, and then within an hour of it.
    /// </summary>
    private double LegacyUtcShiftMinutes(Guid agencyId)
        => -(_timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null)).GetUtcOffset(DateTime.UtcNow).TotalMinutes;
}
