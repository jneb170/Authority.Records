using System.Linq.Expressions;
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
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Names.Queries.GetNamesPage;

/// <summary>
/// One page of the Names list (and so of its export and the name pickers that read it): a victim who has a pseudonym in
/// force is left out for a caller who may not see the true name before the page is counted, and a holder's view of one is
/// recorded (roadmap 1.14, D12, D13, A1: <see cref="NameSearchScreen"/>). A caller working in no agency is listed no name.
/// </summary>
public sealed class GetNamesPageHandler : IRequestHandler<GetNamesPageQuery, PagedResult<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly TimeProvider _time;

    /// <param name="time">The clock that dates the agency's today, which bounds a typed date or year of birth.</param>
    public GetNamesPageHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, TimeProvider? time = null)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
        _time           = time ?? TimeProvider.System;
    }

    public async Task<PagedResult<NameDto>> Handle(GetNamesPageQuery request, CancellationToken cancellationToken)
    {
        var screen = await ScreenPseudonyms.ForNameSearchAsync(_dbContext, _currentUser, cancellationToken);
        if (screen.ListsNoName)
            return new PagedResult<NameDto>([], 0, 1, request.PageSize);
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var match = request.Criteria.NeedsMatcher()
            ? await NameMatchContext.ReadAsync(_dbContext, jurisdictionId, _time, cancellationToken)
            : null;
        var identifierNameIds = await request.Criteria.IdentifierNameIdsAsync(_dbContext, jurisdictionId, cancellationToken);
        var query = screen.Findable(_dbContext.NameReadModels
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null))
            .ApplySearch(request.Criteria, match, identifierNameIds);

        var (rows, totalCount, page) = await Sort(query, request.SortField, request.SortDescending, request.Criteria.SoundsLikeOnly(match))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        await screen.ShownAsync(rows.Select(r => r.Id).ToList(), cancellationToken);
        return new PagedResult<NameDto>(rows.Select(r => r.ToDto()).ToList(), totalCount, page, request.PageSize);
    }

    /// <param name="soundsLikeOnly">With a name typed, the sounds-like matches, listed after the others (D5).</param>
    private static IOrderedQueryable<NameReadModel> Sort(
        IQueryable<NameReadModel> query, string field, bool descending, Expression<Func<NameReadModel, bool>>? soundsLikeOnly)
    {
        var head = soundsLikeOnly is null ? null : query.OrderBy(soundsLikeOnly);
        IOrderedQueryable<NameReadModel> Asc<TKey>(Expression<Func<NameReadModel, TKey>> key) =>
            head is null ? query.OrderBy(key) : head.ThenBy(key);
        IOrderedQueryable<NameReadModel> Desc<TKey>(Expression<Func<NameReadModel, TKey>> key) =>
            head is null ? query.OrderByDescending(key) : head.ThenByDescending(key);

        IOrderedQueryable<NameReadModel> ordered = (field, descending) switch
        {
            (NameListSortFields.NameType,    false) => Asc(n => n.NameType),
            (NameListSortFields.NameType,    true)  => Desc(n => n.NameType),
            (NameListSortFields.LastName,    false) => Asc(n => n.LastOrBusinessName).ThenBy(n => n.FirstName),
            (NameListSortFields.LastName,    true)  => Desc(n => n.LastOrBusinessName).ThenByDescending(n => n.FirstName),
            (NameListSortFields.FirstName,   false) => Asc(n => n.FirstName).ThenBy(n => n.LastOrBusinessName),
            (NameListSortFields.FirstName,   true)  => Desc(n => n.FirstName).ThenByDescending(n => n.LastOrBusinessName),
            (NameListSortFields.DateOfBirth, false) => Asc(n => n.DateOfBirth),
            (NameListSortFields.DateOfBirth, true)  => Desc(n => n.DateOfBirth),
            // Older date of birth means greater age.
            (NameListSortFields.Age,         false) => Desc(n => n.DateOfBirth),
            (NameListSortFields.Age,         true)  => Asc(n => n.DateOfBirth),
            (_,                              false) => Asc(n => n.RecordNumber),
            _                                       => Desc(n => n.RecordNumber),
        };

        // Tie-breakers so every row has one place in the order and pages never overlap.
        return descending
            ? ordered.ThenByDescending(n => n.RecordNumber).ThenBy(n => n.Id)
            : ordered.ThenBy(n => n.RecordNumber).ThenBy(n => n.Id);
    }
}
