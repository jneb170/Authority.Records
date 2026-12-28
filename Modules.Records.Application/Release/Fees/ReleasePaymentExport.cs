using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Fees;

/// <summary>
/// The payments, deposits and refunds of one month on the agency's records requests, by the day they were paid (roadmap 3.4,
/// part "Fees"): what the finance office's file is made of (<see cref="ExportReleasePaymentsCommand"/>). It names the request
/// and the receipt, and neither the requester, who paid, nor a note.
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.List)]
public sealed record GetReleasePaymentsQuery(
    int Year, int Month, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<ReleasePaymentListItemDto>>;

/// <summary>One entry of the month.</summary>
/// <param name="CountedCents">What the entry adds to the money received: less than nothing for a refund, nothing once reversed.</param>
public sealed record ReleasePaymentListItemDto(
    Guid Id, Guid RequestId, string RequestNumber, int Sequence, string Kind, long AmountCents, long CountedCents, DateOnly PaidOn, string Method,
    string? ReceiptNumber, DateTime CreatedAtUtc, string? ByName, DateTime? ReversedAtUtc) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ReleaseRequest, RequestId);
}

public sealed class GetReleasePaymentsValidator : AbstractValidator<GetReleasePaymentsQuery>
{
    public GetReleasePaymentsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100);
        RuleFor(x => x.Month).InclusiveBetween(1, 12);
    }
}

public sealed class GetReleasePaymentsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetReleasePaymentsQuery, PagedResult<ReleasePaymentListItemDto>>
{
    public async Task<PagedResult<ReleasePaymentListItemDto>> Handle(GetReleasePaymentsQuery request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        var first = new DateOnly(request.Year, request.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var requests = db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access);
        var (rows, total, page) = await FeeRules.Payments(db).AsNoTracking()
            .Where(p => p.PaidOn >= first && p.PaidOn <= last)
            .Join(requests, p => p.RequestId, r => r.Id, (p, r) => new { Payment = p, r.Year, r.Number })
            .OrderBy(x => x.Payment.PaidOn).ThenBy(x => x.Year).ThenBy(x => x.Number).ThenBy(x => x.Payment.Sequence).ThenBy(x => x.Payment.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var userIds = rows.Select(x => x.Payment.CreatedByUserId).Distinct().ToList();
        // Names only, never the e-mail address a user with no name set would fall back to.
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(userIds, tenant.GetJurisdictionId(), cancellationToken);
        var items = rows.Select(x => new ReleasePaymentListItemDto(
            x.Payment.Id, x.Payment.RequestId, ReleaseRequests.FormatNumber(x.Year, x.Number), x.Payment.Sequence, x.Payment.Kind,
            x.Payment.AmountCents, x.Payment.SignedCents, x.Payment.PaidOn, x.Payment.Method, x.Payment.ReceiptNumber,
            x.Payment.CreatedAtUtc, names.GetValueOrDefault(x.Payment.CreatedByUserId), x.Payment.ReversedAtUtc)).ToList();
        return new PagedResult<ReleasePaymentListItemDto>(items, total, page, request.PageSize);
    }
}

/// <summary>
/// Exports a month's payments on records requests to CSV for the finance office (roadmap 3.4), as every list is exported
/// (1.7): the month's own page query, sent page by page, so the file needs <c>release.read</c> as well and holds no request
/// the caller cannot read. Amounts are numbers. A reversed entry stays in the file and counts as nothing.
/// </summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportReleasePaymentsCommand(int Year, int Month) : IRequest<CsvExport>;

public sealed class ExportReleasePaymentsValidator : AbstractValidator<ExportReleasePaymentsCommand>
{
    public ExportReleasePaymentsValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100);
        RuleFor(x => x.Month).InclusiveBetween(1, 12);
    }
}

public sealed class ExportReleasePaymentsHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportReleasePaymentsCommand, CsvExport>
{
    private static readonly IReadOnlyList<string> Headers =
        ["Paid on", "Request", "Entry", "How paid", "Receipt", "Amount", "Counts as", "Written down on", "Written down by", "Reversed on"];

    /// <summary>"Amount" and "Counts as": the server writes both, and a refund counts below zero.</summary>
    private static readonly IReadOnlySet<int> Amounts = new HashSet<int> { 5, 6 };

    public async Task<CsvExport> Handle(ExportReleasePaymentsCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var month = new DateOnly(request.Year, request.Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        return await Exporter.ExportAsync(Shape(Context),
            (s, page, ct) => s.Send(new GetReleasePaymentsQuery(request.Year, request.Month, page, ListPaging.MaxPageSize), ct),
            $"paid in {month}; oldest first", cancellationToken,
            notes:
            [
                $"Payments, deposits and refunds on records requests paid in {month}. An entry reversed as a mistake stays in the file and counts as 0.00, so a file made later for the same month can differ.",
            ]);
    }

    private static ExportShape<ReleasePaymentListItemDto> Shape(ExportContextHolder c) => new(
        RecordOutputs.ReleasePaymentList, AuditSubjects.ReleaseRequest, "records-request-payments", Headers,
        p =>
        [
            p.PaidOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.RequestNumber, p.Kind,
            ReleasePayments.MethodLabel(p.Method), p.ReceiptNumber, Amount(p.AmountCents), Amount(p.CountedCents),
            c.Value.AgencyDate(p.CreatedAtUtc), p.ByName, p.ReversedAtUtc is { } reversed ? c.Value.AgencyDate(reversed) : null,
        ],
        p => new ExportedRecord(AuditSubjects.ReleaseRequest, p.RequestId, null),
        RowId: p => p.Id, NumericColumns: Amounts);

    /// <summary>Whole cents as a number with two decimals: 1234.50, or -12.50.</summary>
    private static string Amount(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
}
