using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The court orders that list a record, by its type and number (the owner's decision of 31 December 2026; roadmap 1.20 PR 10e): how a clerk finds an order whose person
/// the register has forgotten when a court's later paper arrives. Newest first, in the shape of the queue.
/// </summary>
/// <param name="RecordType">One of <see cref="CourtOrders.NumberedRecordTypes"/>. A case has no number: its report leads to the order.</param>
/// <param name="RecordNumber">The record's number, or for a name record that of one merged with it.</param>
/// <remarks>
/// <b>The number is looked up among the records the caller can open now, and never among the numbers that the lines of an order keep</b>: that would say of a record that is
/// gone that an order took it. An order is found where its own page shows the caller a line on that record (<see cref="CourtOrderRules.ReadableLinesAsync"/>). So a number
/// that is nobody's, a sealed record, one that an order destroyed, one on an order they may not find and one on a line kept from them have one answer, an empty list. The
/// trail has the orders that were found and neither the type nor the number: beside an order they would say which record it is about (D25).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.Search)]
public sealed record SearchCourtOrdersByRecordQuery(
    [property: AuditRedact(AuditMask.Omit)] string RecordType,
    [property: AuditRedact(AuditMask.Omit)] long RecordNumber) : IRequest<IReadOnlyList<CourtOrderListItemDto>>;

public sealed class SearchCourtOrdersByRecordValidator : AbstractValidator<SearchCourtOrdersByRecordQuery>
{
    public SearchCourtOrdersByRecordValidator()
    {
        RuleFor(x => x.RecordType).Must(t => CourtOrders.NumberedRecordTypes.Contains(t))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.NumberedRecordTypes)}.");
        RuleFor(x => x.RecordNumber).GreaterThan(0);
    }
}

public sealed class SearchCourtOrdersByRecordHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IRecordsCustodians custodians, ICurrentUserContext currentUser)
    : IRequestHandler<SearchCourtOrdersByRecordQuery, IReadOnlyList<CourtOrderListItemDto>>
{
    public async Task<IReadOnlyList<CourtOrderListItemDto>> Handle(SearchCourtOrdersByRecordQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var (type, ids) = (request.RecordType, await CourtOrderRules.ReadableIdsOfNumberAsync(db, access, request.RecordType, request.RecordNumber, cancellationToken));
        var orders = ids.Count == 0
            ? []
            : await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
                .Where(o => o.ScopeLines.Any(l => l.RecordType == type && ids.Contains(l.RecordId)))
                .OrderByDescending(o => o.Year).ThenByDescending(o => o.Number).ToListAsync(cancellationToken);
        var shown = new List<CourtOrder>();
        foreach (var order in orders)
        {
            var on = order.ScopeLines.Where(l => l.RecordType == type && ids.Contains(l.RecordId) && CourtOrderViews.NamesItsRecord(order, l)).Select(l => l.Id).ToList();
            if (on.Count > 0 && (await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken)).Overlaps(on))
                shown.Add(order);
        }
        return await CourtOrderViews.RowsAsync(
            db, tenant, zones, custodians, agencyId, shown, await CourtOrderWaits.ReadAsync(db, currentUser, cancellationToken), cancellationToken);
    }
}
