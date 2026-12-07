using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCasesPage;

/// <summary>
/// One page of a case queue (1.25 slice D): the Cases page's queues, with the same filter and the same order as
/// <see cref="GetCasesQuery"/>, paged instead of capped.
/// </summary>
/// <param name="Queue">The queue, as the Cases page's tabs name them.</param>
/// <param name="InvestigatorUserId">Only the cases whose primary investigator this user is.</param>
/// <param name="Search">Contains, on the incident number and the incident's summary.</param>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.List)]
public sealed record GetCasesPageQuery(
    CaseQueue Queue = CaseQueue.Open,
    Guid? InvestigatorUserId = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Search = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<CaseListItemDto>>;

public sealed class GetCasesPageQueryValidator : AbstractValidator<GetCasesPageQuery>
{
    public GetCasesPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Queue).IsInEnum().WithMessage("Unknown queue.");
        RuleFor(x => x.Search).MaximumLength(200);
    }
}

public sealed class GetCasesPageHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetCasesPageQuery, PagedResult<CaseListItemDto>>
{
    public async Task<PagedResult<CaseListItemDto>> Handle(GetCasesPageQuery request, CancellationToken cancellationToken)
    {
        var (items, total, page) = await CaseQueueReader.ReadPageAsync(
            db, tenantProvider, users, currentUser, request.Queue, request.InvestigatorUserId, request.Search,
            request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<CaseListItemDto>(items, total, page, request.PageSize);
    }
}
