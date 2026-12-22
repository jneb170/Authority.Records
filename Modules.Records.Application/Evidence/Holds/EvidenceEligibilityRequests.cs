using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Evidence.Holds;

/// <summary>
/// The queue the evidence room works for disposal (roadmap 1.11, D13): the items the caller sees that are in storage, under no hold, and
/// whose keeping time has passed on the agency's calendar, the oldest intake first. It disposes of nothing: a disposition is asked for,
/// approved and carried out (PR 5a).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.List)]
public sealed record GetEligibleEvidenceQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<EligibleEvidenceDto>>;

/// <summary>An item of the queue, with why it is there.</summary>
public sealed record EligibleEvidenceDto(EvidenceItemListItemDto Item, EvidenceRetentionDto Retention) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => Item.GetAuditSubject();
}

/// <summary>How long an item is kept (roadmap 1.11, D12), as the rules, the law and the records stand now.</summary>
/// <param name="Rules">
/// The agency's rules it is kept by, each <c>Intake:n</c>, <c>ReportClosed:n</c> or <c>OnSignOff</c>: every one must have run.
/// </param>
/// <param name="Law">
/// What the state's law asks for its class besides, with the citation, and what the law of a state the agency left still does; empty
/// where none does.
/// </param>
/// <param name="EligibleOn">
/// The first day it may be looked at, on the agency's calendar; null while something that keeps it has not ended, when a report was closed
/// before its close was dated, when no passing of time is enough, or when a report the reader may not see decides it (D24): the queue can
/// so list an item without its day. A hold keeps it whatever this says, and a disposition that kept it, until the day it gave
/// (<c>reviewOn</c> of the item).
/// </param>
public sealed record EvidenceRetentionDto(IReadOnlyList<string> Rules, IReadOnlyList<string> Law, DateOnly? EligibleOn);

public sealed class GetEligibleEvidenceValidator : AbstractValidator<GetEligibleEvidenceQuery>
{
    public GetEligibleEvidenceValidator() => this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
}

public sealed class GetEligibleEvidenceHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : IRequestHandler<GetEligibleEvidenceQuery, PagedResult<EligibleEvidenceDto>>
{
    public async Task<PagedResult<EligibleEvidenceDto>> Handle(GetEligibleEvidenceQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var eligibility = await EvidenceEligibility.ReadAsync(db, timeZones, agencyId, cancellationToken);
        var query = eligibility.WhereEligible(EvidenceItemRules.Visible(db, agencyId).AsNoTracking());
        var (rows, totalCount, page) = await EvidenceItemViews.Ordered(query, EvidenceListSortFields.Intake, descending: false)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var shown = await EvidenceItemViews.VisibleReportsAsync(db, rows, cancellationToken);
        var kept = await eligibility.ForItemsAsync(rows, cancellationToken);
        return new PagedResult<EligibleEvidenceDto>(
            rows.Select(i => new EligibleEvidenceDto(EvidenceItemViews.ToListItem(i, shown), kept[i.Id])).ToList(), totalCount, page, request.PageSize);
    }
}
