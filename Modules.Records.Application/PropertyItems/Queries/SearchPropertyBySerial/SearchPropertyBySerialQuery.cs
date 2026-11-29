using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.Queries.SearchPropertyBySerial;

/// <summary>
/// Items whose serial or owner-applied number contains a fragment (a partly legible serial), in
/// their normal form, newest first, paged. The fragment needs at least
/// <see cref="PropertyNumbers.MinimumMatchLength"/> letters and digits so the search cannot page
/// through the jurisdiction's numbers. Only identifiable items. The fragment stays out of logs and
/// URLs.
/// </summary>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.Search)]
public sealed record SearchPropertyBySerialQuery(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string Fragment,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<PropertyItemListItemDto>>
{
    public override string ToString() => $"{nameof(SearchPropertyBySerialQuery)} {{ PageNumber = {PageNumber} }}";
}

public sealed class SearchPropertyBySerialQueryValidator : AbstractValidator<SearchPropertyBySerialQuery>
{
    public SearchPropertyBySerialQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Fragment)
            .MaximumLength(PropertyItem.SerialNumberAsMarkedMaxLength)
            .Must(f => PropertyNumbers.IsMatchable(PropertyNumbers.Normalize(f)))
            .WithMessage($"Enter at least {PropertyNumbers.MinimumMatchLength} letters and digits of the number.");
    }
}

public sealed class SearchPropertyBySerialHandler
    : IRequestHandler<SearchPropertyBySerialQuery, PagedResult<PropertyItemListItemDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public SearchPropertyBySerialHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<PropertyItemListItemDto>> Handle(
        SearchPropertyBySerialQuery request, CancellationToken cancellationToken)
    {
        var fragment = PropertyNumbers.Normalize(request.Fragment)!;
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.PropertyItemReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.IsIdentifiable)
            .Where(r => (r.SerialNumber != null && r.SerialNumber.Contains(fragment))
                     || (r.OwnerAppliedNumber != null && r.OwnerAppliedNumber.Contains(fragment)))
            .OrderByDescending(r => r.RecordNumber)
            .ThenBy(r => r.Id);

        var (rows, totalCount, page) = await query.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<PropertyItemListItemDto>(
            await GetPropertyItemsPageHandler.ToDtosAsync(_dbContext, _tenantProvider, _currentUser, rows, cancellationToken),
            totalCount, page, request.PageSize);
    }
}
