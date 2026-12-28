using System.Linq.Expressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Queries.GetDeletedArrestsPage;

/// <summary>
/// One page of the active agency's soft-deleted arrests, with the Arrests list's filters and sorts, so a holder of
/// <c>arrest.delete</c> can find a deleted arrest to restore (1.25 PR 8), as <c>GetDeletedIncidentsPageQuery</c> does
/// for incidents. A deleted record is seen only by holders of its type's delete permission (D30), and the page lists only
/// the deleted arrests that permission's scope reaches (roadmap 1.3, PR 5). Ties in the chosen sort are broken by
/// record number, then id.
/// </summary>
/// <param name="SuspectContains">Case-insensitive contains on the linked name's last or business name, first name, or "Last, First".</param>
/// <param name="ArrestedFrom">Arrests on or after this date (the time of day is ignored).</param>
/// <param name="ArrestedTo">Arrests on or before this date (the whole day is included).</param>
/// <param name="StatusContains">Case-insensitive contains on the status.</param>
[ScopeCheckedInHandler("Lists only the deleted arrests the user's arrest.delete scope covers.")]
[RequiresPermission(Permissions.ArrestDelete)]
[Audited(AuditKind.List)]
public sealed record GetDeletedArrestsPageQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? SuspectContains = null,
    DateTime? ArrestedFrom = null,
    DateTime? ArrestedTo = null,
    [property: AuditRedact(AuditMask.FreeText)] string? StatusContains = null,
    [property: AuditKeep] string SortField = ArrestListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<ArrestDto>>;

/// <summary>
/// Reads the deleted arrests themselves: a deleted arrest has no read-model row (<c>ArrestReadModelSync</c>), unlike a
/// deleted incident. The filters, the suspect's name and the sorts are the Arrests list's (<see cref="GetArrestsPageHandler"/>),
/// and each row is the <see cref="ArrestDto"/> the list gives, through the same mapping and its rules for a reader who
/// cannot read names or incidents. The row's <c>updatedAtUtc</c> and <c>modifiedBy</c> are the arrest's last change: its
/// delete, unless a name merge or unmerge moved the deleted arrest's name link since (the arrest keeps no column
/// of its own for the delete). No photo is given (<c>primaryMugshotUrl</c> is null).
/// </summary>
public sealed class GetDeletedArrestsPageHandler : IRequestHandler<GetDeletedArrestsPageQuery, PagedResult<ArrestDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetDeletedArrestsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyTimeZoneProvider? timeZones = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _timeZones = timeZones;
    }

    public async Task<PagedResult<ArrestDto>> Handle(GetDeletedArrestsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var access = _dbContext.Access;

        // Only the soft-delete filter is off. WhereVisibleTo keeps the agency, the restrictions and the read scope, and
        // lets a deleted arrest through only for a reader who may see deleted arrests (D30); the page then keeps those
        // the caller's arrest.delete reaches.
        var arrests = _dbContext.Arrests
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .WhereVisibleTo(access)
            .Where(a => a.JurisdictionId == jurisdictionId && a.IsDeleted)
            .WhereInScope(access, access.ScopeFor(Permissions.ArrestDelete), a => a.Id, a => a.OwningUnitId);

        // On each arrest's own calendar, as the list's date range.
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

        // The arrest stores its status as a number; the list matches the status's name, so the names that contain the
        // term are found here and the arrests with one of them kept.
        if (!string.IsNullOrWhiteSpace(request.StatusContains))
        {
            var term = request.StatusContains.Trim().ToLowerInvariant();
            var statuses = Enum.GetValues<RecordStatus>()
                .Where(s => s.ToString().ToLowerInvariant().Contains(term, StringComparison.Ordinal))
                .ToList();
            arrests = arrests.Where(a => statuses.Contains(a.Status));
        }

        // The suspect as the list has it: the name index's name for a reader who can read names, else the arrest's own
        // record of the person (roadmap 1.3).
        var rows = access.CanReadNames
            ? from a in arrests
              join n in _dbContext.NameReadModels.AsNoTracking().WhereVisibleTo(access) on a.NameId equals (Guid?)n.Id into linked
              from n in linked.DefaultIfEmpty()
              select new DeletedArrestRow
              {
                  Arrest = a,
                  SuspectLast = n == null ? null : n.LastOrBusinessName,
                  SuspectFirst = n == null ? null : n.FirstName
              }
            : from a in arrests
              join s in _dbContext.ArrestNameSnapshots.AsNoTracking() on a.Id equals s.ArrestId into snapshots
              from s in snapshots.DefaultIfEmpty()
              select new DeletedArrestRow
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

        // The row the list would give, copied from the arrest as the projection copies it, and mapped as the list maps
        // its rows; the mapper reads finality from current arrests only, so it is taken from the arrest here.
        var dtos = await ArrestDtoMapper.ToDtosAsync(
            page.Select(a => ArrestReadModel.From(a, primaryMugshotUrl: null)).ToList(), _dbContext, _currentUser, cancellationToken);
        var finalized = page.Where(a => a.IsFinalized).Select(a => a.Id).ToHashSet();
        return new PagedResult<ArrestDto>(
            dtos.Select(d => d with { IsFinalized = finalized.Contains(d.Id) }).ToList(), totalCount, pageNumber, request.PageSize);
    }

    /// <remarks>
    /// The list's orders (<see cref="GetArrestsPageHandler"/>), over the arrests themselves. "Arrested at" sorts by the
    /// instant as the list does; the status by its name, as the list's text column sorts, not by the number stored.
    /// </remarks>
    private static IOrderedQueryable<DeletedArrestRow> Sort(IQueryable<DeletedArrestRow> rows, string field, bool descending, double legacyUtcShiftMinutes)
    {
        IOrderedQueryable<DeletedArrestRow> ordered = (field, descending) switch
        {
            (ArrestListSortFields.ArrestNum,  false) => rows.OrderBy(r => r.Arrest.ArrestNum),
            (ArrestListSortFields.ArrestNum,  true)  => rows.OrderByDescending(r => r.Arrest.ArrestNum),
            (ArrestListSortFields.Suspect,    false) => rows.OrderBy(r => r.SuspectLast).ThenBy(r => r.SuspectFirst),
            (ArrestListSortFields.Suspect,    true)  => rows.OrderByDescending(r => r.SuspectLast).ThenByDescending(r => r.SuspectFirst),
            (ArrestListSortFields.ArrestedAt, false) => rows.OrderBy(r => r.Arrest.ArrestedAt.AddMinutes(r.Arrest.ArrestedAtOffsetMinutes != null ? -r.Arrest.ArrestedAtOffsetMinutes.Value : legacyUtcShiftMinutes)),
            (ArrestListSortFields.ArrestedAt, true)  => rows.OrderByDescending(r => r.Arrest.ArrestedAt.AddMinutes(r.Arrest.ArrestedAtOffsetMinutes != null ? -r.Arrest.ArrestedAtOffsetMinutes.Value : legacyUtcShiftMinutes)),
            (ArrestListSortFields.Status,     false) => rows.OrderBy(StatusNameOrder),
            (ArrestListSortFields.Status,     true)  => rows.OrderByDescending(StatusNameOrder),
            (_,                               false) => rows.OrderBy(r => r.Arrest.RecordNumber),
            _                                        => rows.OrderByDescending(r => r.Arrest.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(r => r.Arrest.RecordNumber).ThenBy(r => r.Arrest.Id)
            : ordered.ThenBy(r => r.Arrest.RecordNumber).ThenBy(r => r.Arrest.Id);
    }

    /// <summary>
    /// Each status's place among the statuses' names in alphabetical order (Archived, Closed, Draft, Open, Voided), as one
    /// <c>CASE</c> the database runs: the list sorts the status's name, and the arrest stores its number.
    /// </summary>
    private static readonly Expression<Func<DeletedArrestRow, int>> StatusNameOrder = BuildStatusNameOrder();

    private static Expression<Func<DeletedArrestRow, int>> BuildStatusNameOrder()
    {
        var row = Expression.Parameter(typeof(DeletedArrestRow), "r");
        var status = Expression.Property(Expression.Property(row, nameof(DeletedArrestRow.Arrest)), nameof(Arrest.Status));
        var byName = Enum.GetValues<RecordStatus>().OrderBy(s => s.ToString(), StringComparer.Ordinal).ToList();
        Expression body = Expression.Constant(byName.Count);
        for (var i = byName.Count - 1; i >= 0; i--)
            body = Expression.Condition(Expression.Equal(status, Expression.Constant(byName[i])), Expression.Constant(i), body);
        return Expression.Lambda<Func<DeletedArrestRow, int>>(body, row);
    }

    private sealed class DeletedArrestRow
    {
        public required Arrest Arrest { get; init; }
        public string? SuspectLast { get; init; }
        public string? SuspectFirst { get; init; }
    }

    /// <summary>The list's shift for a row the #134 startup backfill has not reached (<see cref="GetArrestsPageHandler"/>).</summary>
    private double LegacyUtcShiftMinutes(Guid agencyId)
        => -(_timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null)).GetUtcOffset(DateTime.UtcNow).TotalMinutes;
}

public sealed class GetDeletedArrestsPageQueryValidator : AbstractValidator<GetDeletedArrestsPageQuery>
{
    public GetDeletedArrestsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(ArrestListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.SuspectContains).MaximumLength(100);
        RuleFor(x => x.StatusContains).MaximumLength(50);
    }
}
