using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;

/// <summary>
/// One page of the jurisdiction's property index, filtered, sorted and paged in the database. Text
/// filters ignore case. No serial or owner-applied number filter: those searches take a request body
/// (<c>FindPropertyMatchesQuery</c>), because numbers never travel in a URL. Items that cannot be told
/// apart are left out unless <paramref name="IdentifiableOnly"/> is false, and then only the caller's
/// agency's own are listed (D6).
/// </summary>
/// <param name="PropertyDescriptionCode">NIBRS DE 15 code, exact.</param>
/// <param name="ArticleTypeCode">NCIC article type code, exact.</param>
/// <param name="Make">Contains on the make.</param>
/// <param name="Model">Contains on the model.</param>
/// <param name="DescriptionContains">Contains on the description.</param>
/// <param name="OwnerNameId">
/// Items whose involvements on the caller's agency's reports name this owner (D11), the agency's
/// own items that cannot be told apart included whatever <paramref name="IdentifiableOnly"/> says.
/// Another agency's reports never answer: the owner is what each report recorded.
/// </param>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.List)]
public sealed record GetPropertyItemsPageQuery(
    [property: AuditKeep] string? PropertyDescriptionCode = null,
    [property: AuditKeep] string? ArticleTypeCode = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Make = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Model = null,
    [property: AuditRedact(AuditMask.FreeText)] string? DescriptionContains = null,
    bool IdentifiableOnly = true,
    [property: AuditKeep] string SortField = PropertyListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    Guid? OwnerNameId = null) : IRequest<PagedResult<PropertyItemListItemDto>>;

/// <summary>The columns the property list sorts by.</summary>
public static class PropertyListSortFields
{
    public const string RecordNumber = "num";
    public const string Description = "description";
    public const string Make = "make";
    public const string Created = "created";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, Description, Make, Created };
}

public sealed class GetPropertyItemsPageQueryValidator : AbstractValidator<GetPropertyItemsPageQuery>
{
    public GetPropertyItemsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField).Must(PropertyListSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.PropertyDescriptionCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.ArticleTypeCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.Make).MaximumLength(PropertyItem.MakeMaxLength);
        RuleFor(x => x.Model).MaximumLength(PropertyItem.ModelMaxLength);
        RuleFor(x => x.DescriptionContains).MaximumLength(200);
    }
}

public sealed class GetPropertyItemsPageHandler
    : IRequestHandler<GetPropertyItemsPageQuery, PagedResult<PropertyItemListItemDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetPropertyItemsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<PropertyItemListItemDto>> Handle(
        GetPropertyItemsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.PropertyItemReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId);

        // A search by owner lists the agency's own items that cannot be told apart too (cash, loose
        // drugs): its reports name their owner, and the agency filter keeps other agencies' out.
        if (request.IdentifiableOnly && request.OwnerNameId is null)
            query = query.Where(r => r.IsIdentifiable);
        if (Code(request.PropertyDescriptionCode) is { } description)
            query = query.Where(r => r.PropertyDescriptionCode == description);
        if (Code(request.ArticleTypeCode) is { } article)
            query = query.Where(r => r.ArticleTypeCode == article);
        if (Lower(request.Make) is { } make)
            query = query.Where(r => r.Make != null && r.Make.ToLower().Contains(make));
        if (Lower(request.Model) is { } model)
            query = query.Where(r => r.Model != null && r.Model.ToLower().Contains(model));
        if (Lower(request.DescriptionContains) is { } text)
            query = query.Where(r => r.Description != null && r.Description.ToLower().Contains(text));
        if (request.OwnerNameId is { } owner)
        {
            // Through the agency filter: only the caller's agency's reports say who owns what, and only
            // the report types the caller can read (a report they cannot read tells them nothing), and
            // none at all for a caller who cannot read names, since the owner is a name record.
            var access = _dbContext.Access;
            var readable = access.CanReadNames ? access.ReadableReportTypes : [];
            // Nor a report the caller may not see (roadmap 1.3: a restricted report tells them nothing), nor an owner whose
            // name record is hidden from them (D15: only a juvenile subject).
            var owned = _dbContext.PropertyInvolvements.AsNoTracking()
                .Where(x => x.OwnerNameId == owner && readable.Contains(x.OwnerType))
                .WhereRestrictionsAllow(access, x => x.OwnerId)
                .WhereInReadScope(access, x => x.OwnerType, x => x.OwnerId)
                .WhereNameAllows(access, x => x.OwnerNameId!.Value);
            // Nor a report that shows this owner to the caller by a pseudonym (roadmap 1.27; the owner's ruling of 23 December 2026 on a
            // victim's vehicle): what it lists of theirs, found by their name, would say who the pseudonym is.
            var reports = (await owned.Select(x => new { x.OwnerType, x.OwnerId }).Distinct().ToListAsync(cancellationToken)).Select(x => (x.OwnerType, x.OwnerId));
            var hiding = (await ScreenPseudonyms.ReportsHidingPersonAsync(_dbContext, _currentUser, owner, reports, cancellationToken))
                .Select(x => x.OwnerId).ToList();
            if (hiding.Count > 0)
                owned = owned.Where(x => !hiding.Contains(x.OwnerId));
            var items = owned.Select(x => x.PropertyItemId);
            query = query.Where(r => items.Contains(r.Id));
        }

        var (rows, totalCount, page) = await Sort(query, request.SortField, request.SortDescending)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        return new PagedResult<PropertyItemListItemDto>(
            await ToDtosAsync(_dbContext, _tenantProvider, _currentUser, rows, cancellationToken), totalCount, page, request.PageSize);
    }

    /// <summary>The rows, each with the vehicle it names when the reader may see that vehicle (D24).</summary>
    internal static async Task<List<PropertyItemListItemDto>> ToDtosAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser,
        IReadOnlyList<PropertyItemReadModel> rows, CancellationToken cancellationToken)
    {
        var vehicles = await PropertyVehicleSummaries.ForAsync(db, tenantProvider, currentUser, rows.Select(r => r.VehicleId), cancellationToken);
        return rows.Select(r =>
        {
            var vehicle = r.VehicleId is { } id ? vehicles.GetValueOrDefault(id) : null;
            return ToDto(r) with { VehicleId = vehicle?.Id, Vehicle = vehicle, VehicleWithheld = PropertyItemRules.IsWithheld(r.VehicleId, vehicles) };
        }).ToList();
    }

    private static PropertyItemListItemDto ToDto(PropertyItemReadModel r) => new(
        r.Id,
        r.RecordNumber,
        r.PropertyDescriptionCode,
        PropertyItemRules.DescriptionLabel(r.PropertyDescriptionCode),
        r.IsIdentifiable,
        r.ArticleTypeCode,
        r.Make,
        r.Model,
        r.SerialNumberState,
        r.SerialNumberAsMarked,
        r.Color,
        r.IsLocked);

    private static string? Code(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private static string? Lower(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLower();

    private static IOrderedQueryable<PropertyItemReadModel> Sort(
        IQueryable<PropertyItemReadModel> query, string field, bool descending)
    {
        IOrderedQueryable<PropertyItemReadModel> ordered = (field, descending) switch
        {
            (PropertyListSortFields.Description, false) => query.OrderBy(r => r.PropertyDescriptionCode),
            (PropertyListSortFields.Description, true)  => query.OrderByDescending(r => r.PropertyDescriptionCode),
            (PropertyListSortFields.Make,        false) => query.OrderBy(r => r.Make).ThenBy(r => r.Model),
            (PropertyListSortFields.Make,        true)  => query.OrderByDescending(r => r.Make).ThenByDescending(r => r.Model),
            (PropertyListSortFields.Created,     false) => query.OrderBy(r => r.CreatedAtUtc),
            (PropertyListSortFields.Created,     true)  => query.OrderByDescending(r => r.CreatedAtUtc),
            (_,                                  false) => query.OrderBy(r => r.RecordNumber),
            _                                           => query.OrderByDescending(r => r.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(r => r.RecordNumber).ThenBy(r => r.Id)
            : ordered.ThenBy(r => r.RecordNumber).ThenBy(r => r.Id);
    }
}
