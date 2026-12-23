using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Region;

/// <summary>Every picklist the region may publish, and which it does (roadmap 3.11, D31).</summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record GetRegionPicklistsQuery : IRequest<IReadOnlyList<RegionPicklistSummaryDto>>;

/// <param name="Published">Whether the region publishes it now.</param>
/// <param name="AgenciesWithout">How many agencies' lists a publish could not be saved in, or have changed since under a lock.</param>
public sealed record RegionPicklistSummaryDto(
    string Type, string Name, string Description, string GroupKey, string GroupName, bool Published, bool Locked,
    int ItemCount, int AgenciesWithout);

/// <summary>
/// One picklist as the region publishes it, or, where it never has, the product's defaults to start from, with what each
/// agency has of it. Null for a type no region publishes.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record GetRegionPicklistQuery(string PicklistType) : IRequest<RegionPicklistDto?>;

/// <param name="Edition">Named by a publish, so that one made from an older list is refused. 0 until the first.</param>
/// <param name="Agencies">The region's active agencies: what publishing the list as it stands would still do to each, and what each keeps of its own.</param>
public sealed record RegionPicklistDto(
    string Type, string Name, string Description, bool Published, bool Locked, int Edition,
    IReadOnlyList<RegionPicklistItemDto> Items, IReadOnlyList<RegionPicklistAgencyDto> Agencies);

/// <param name="Published">Whether it is in a list the region has published, so it can be switched off but not taken out.</param>
/// <param name="CannotBeSwitchedOff">An item the application's rules read by its code.</param>
public sealed record RegionPicklistItemDto(string Value, string Label, bool IsActive, bool Published, bool CannotBeSwitchedOff);

public sealed record RegionPicklistAgencyDto(Guid AgencyId, string Name, RegionPicklistEffect Effect);

/// <summary>What publishing <paramref name="Items"/>, locked or not, would do to each agency's list, changing nothing.</summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record PreviewRegionPicklistQuery(
    string PicklistType,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<RegionPicklistEntry>? Items,
    bool? Locked) : IRequest<IReadOnlyList<RegionPicklistAgencyDto>>;

public sealed class PreviewRegionPicklistValidator : AbstractValidator<PreviewRegionPicklistQuery>
{
    public PreviewRegionPicklistValidator()
    {
        RuleFor(x => x.PicklistType).IsPublishable();
        // No items: what withdrawing the list would do.
        When(x => x.Items is not null, () =>
        {
            RuleFor(x => x.Items!).AreAList();
            RuleFor(x => x.Locked).NotNull().WithMessage("Say whether the list would be locked.");
        });
        RuleFor(x => x.Locked).NotEqual(true).When(x => x.Items is null).WithMessage("A list that is withdrawn can't be locked.");
    }
}

public sealed class RegionPicklistQueriesHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory) :
    IRequestHandler<GetRegionPicklistsQuery, IReadOnlyList<RegionPicklistSummaryDto>>,
    IRequestHandler<GetRegionPicklistQuery, RegionPicklistDto?>,
    IRequestHandler<PreviewRegionPicklistQuery, IReadOnlyList<RegionPicklistAgencyDto>>
{
    public async Task<IReadOnlyList<RegionPicklistSummaryDto>> Handle(GetRegionPicklistsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var lists = await db.JurisdictionPicklists.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Include(l => l.Items)
            .Where(l => l.JurisdictionId == jurisdictionId)
            .ToDictionaryAsync(l => l.PicklistType, StringComparer.Ordinal, cancellationToken);
        List<Guid> agencies = lists.Count == 0 ? [] : [.. (await directory.ListActiveAsync(jurisdictionId, cancellationToken)).Select(a => a.Id)];

        var plans = await RegionPicklists.PlanAsync(
            db, jurisdictionId, agencies, lists.ToDictionary(l => l.Key, l => RegionList.Of(l.Value), StringComparer.Ordinal), cancellationToken);

        var summaries = new List<RegionPicklistSummaryDto>();
        foreach (var type in RegionPicklists.Publishable
                     .OrderBy(t => PicklistAdminMetadata.GetGroupOrder(PicklistAdminMetadata.GetGroupKey(t)))
                     .ThenBy(PicklistAdminMetadata.GetDisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var list = lists.GetValueOrDefault(type);
            var without = agencies.Count(a => plans.TryGetValue((type, a), out var plan) && plan.ChangesItems);
            var group = PicklistAdminMetadata.GetGroupKey(type);
            var published = list is { IsDeleted: false };
            summaries.Add(new RegionPicklistSummaryDto(
                type, PicklistAdminMetadata.GetDisplayName(type), PicklistAdminMetadata.GetDescription(type), group,
                PicklistAdminMetadata.GetGroupName(group), published, published && list!.Locked,
                published ? list!.Items.Count(i => i.IsActive) : 0, without));
        }
        return summaries;
    }

    public async Task<RegionPicklistDto?> Handle(GetRegionPicklistQuery request, CancellationToken cancellationToken)
    {
        var type = request.PicklistType;
        if (!RegionPicklists.Publishable.Contains(type))
            return null;
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var list = await db.JurisdictionPicklists.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Include(l => l.Items)
            .FirstOrDefaultAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == type, cancellationToken);
        RegionPicklistItemDto Item(string value, string label, bool isActive) =>
            new(value, label, isActive, Published: list is not null, PicklistItem.IsAlwaysOn(type, value));
        var published = list is { IsDeleted: false };
        var agencies = await directory.ListActiveAsync(jurisdictionId, cancellationToken);
        return new RegionPicklistDto(
            type, PicklistAdminMetadata.GetDisplayName(type), PicklistAdminMetadata.GetDescription(type), published, published && list!.Locked,
            list?.Edition ?? 0,
            list is null
                ? [.. (await DefaultsAsync(jurisdictionId, type, agencies, cancellationToken)).Select(d => Item(d.Value, d.Label, isActive: true))]
                : [.. list.Items.OrderBy(i => i.SortOrder).Select(i => Item(i.Value, i.Label, i.IsActive))],
            list is null
                ? [.. agencies.Select(a => new RegionPicklistAgencyDto(a.Id, a.Name, Nothing))]
                : await AgenciesAsync(jurisdictionId, type, RegionList.Of(list), agencies, cancellationToken));
    }

    /// <summary>
    /// What a region that never published the list starts from: the defaults its agencies started with. A region can hold
    /// agencies of two states, and then has both states' items, each of which reaches only the agencies it is for (D9,
    /// <see cref="PicklistDefaults.IsForState"/>), in an order that is each state's own: published as it stands, the list
    /// leaves an agency that never changed its own with the same items, wording and order.
    /// </summary>
    private async Task<IEnumerable<(string Value, string Label)>> DefaultsAsync(
        Guid jurisdictionId, string type, IReadOnlyList<AgencyListing> agencies, CancellationToken cancellationToken)
    {
        if (!PicklistDefaults.StateDependent.Contains(type))
            return PicklistDefaults.For(type);
        if (agencies.Count == 0)
            return PicklistDefaults.For(type, StateProfile.Unknown);
        var settings = await AgencySettings.ReadAgenciesAsync(
            db, agencies.Select(a => a.Id), [ConfigurationKeys.AgencyState], anyJurisdiction: false, cancellationToken);
        return InEachOnesOrder(
            agencies.Select(a => settings.For(jurisdictionId, a.Id).State).DistinctBy(s => s.Code).Select(s => PicklistDefaults.For(type, s)));
    }

    /// <summary>The lists as one, each item once. One that a later list adds stands before the item that follows it there, so "Other" stays last.</summary>
    private static List<(string Value, string Label)> InEachOnesOrder(IEnumerable<IReadOnlyList<(string Value, string Label)>> lists)
    {
        var all = new List<(string Value, string Label)>();
        foreach (var list in lists)
        {
            var next = all.Count;
            foreach (var item in list.Reverse())
            {
                var place = all.FindIndex(d => d.Value == item.Value);
                if (place < 0)
                    all.Insert(next, item);
                else
                    next = place;
            }
        }
        return all;
    }

    public async Task<IReadOnlyList<RegionPicklistAgencyDto>> Handle(PreviewRegionPicklistQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var region = request.Items is null
            ? RegionList.None
            : new RegionList([.. request.Items.Select((i, place) => new RegionListItem(i.Value, i.Label, place, i.IsActive))], request.Locked == true);
        return await AgenciesAsync(jurisdictionId, request.PicklistType, region, await directory.ListActiveAsync(jurisdictionId, cancellationToken), cancellationToken);
    }

    private static readonly RegionPicklistEffect Nothing = new(true, [], [], [], [], [], [], [], [], 0, 0, 0);

    private async Task<IReadOnlyList<RegionPicklistAgencyDto>> AgenciesAsync(
        Guid jurisdictionId, string type, RegionList region, IReadOnlyList<AgencyListing> agencies, CancellationToken cancellationToken)
    {
        var plans = await RegionPicklists.PlanAsync(
            db, jurisdictionId, [.. agencies.Select(a => a.Id)], new Dictionary<string, RegionList> { [type] = region }, cancellationToken);
        return [.. agencies.Select(a => new RegionPicklistAgencyDto(a.Id, a.Name, plans[(type, a.Id)].Effect))];
    }
}

/// <summary>
/// What the region gave the signed-in agency's list, for its Picklists page (roadmap 3.11, acceptance criterion 2): whether
/// the region publishes the list, whether it is locked, and each item it gave beside the region's label. Null for a type
/// that is not a picklist.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyRegionPicklistQuery(string PicklistType) : IRequest<AgencyRegionPicklistDto?>;

public sealed record AgencyRegionPicklistDto(bool Published, bool Locked, IReadOnlyList<AgencyRegionItemDto> Items);

/// <param name="Label">The region's label, which the agency's own may differ from.</param>
/// <param name="IsActive">Whether the region has it switched on.</param>
/// <param name="OwnLabel">The agency's own label, out of use while the lock stands.</param>
public sealed record AgencyRegionItemDto(Guid ItemId, string Label, bool IsActive, string? OwnLabel);

public sealed class GetAgencyRegionPicklistHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetAgencyRegionPicklistQuery, AgencyRegionPicklistDto?>
{
    public async Task<AgencyRegionPicklistDto?> Handle(GetAgencyRegionPicklistQuery request, CancellationToken cancellationToken)
    {
        if (!PicklistTypes.All.Contains(request.PicklistType))
            return null;
        var (jurisdictionId, agencyId) = (tenant.GetJurisdictionId(), tenant.GetAgencyId());
        var list = await db.JurisdictionPicklists.AsNoTracking()
            .FirstOrDefaultAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == request.PicklistType, cancellationToken);
        if (list is null)
            return new AgencyRegionPicklistDto(false, false, []);
        var given = await db.JurisdictionPicklistCopies.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.PicklistType == request.PicklistType && c.GivenLabel != null)
            .Select(c => new AgencyRegionItemDto(c.PicklistItemId, c.GivenLabel!, c.GivenIsActive == true, c.OwnLabel))
            .ToListAsync(cancellationToken);
        return new AgencyRegionPicklistDto(true, list.Locked, given);
    }
}
