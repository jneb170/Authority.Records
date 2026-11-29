using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The court order queue (roadmap 1.20, decision D6): orders in the statuses asked for, by default every one with work
/// still to do, by the date each is worked to. The subject is not in the list: a queue row is a number, a kind and a date.
/// </summary>
/// <remarks>
/// The kind filter is left out of the audit row: the row names every order it listed, so a kept kind would tell the
/// trail which orders are expunctions (D25: the trail says an order was worked, not what kind it is).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.List)]
public sealed record GetCourtOrdersQuery(
    [property: AuditKeep] IReadOnlyList<string>? Statuses = null,
    [property: AuditRedact(AuditMask.Omit)] string? KindCode = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<CourtOrderListItemDto>>;

/// <summary>One order in the queue.</summary>
/// <param name="DueIsStatutory">True when the law sets <paramref name="DueOn"/>; false for an agency target.</param>
/// <param name="DaysLeft">Calendar days from today to <paramref name="DueOn"/>; negative when it has passed. Null once the order is closed.</param>
/// <param name="NoticeDueOn">The last day to tell the court the order cannot be matched or nothing is held, where the law sets one; null once the scope is declared.</param>
public sealed record CourtOrderListItemDto(
    Guid Id,
    string Number,
    string KindCode,
    string KindLabel,
    string Effect,
    string Status,
    string StatusLabel,
    DateOnly? ReceivedOn,
    DateOnly? DueOn,
    string? DueBasis,
    bool DueIsStatutory,
    int? DaysLeft,
    DateOnly? NoticeDueOn,
    bool OnHold,
    int ScopeLineCount,
    string Version) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.CourtOrder, Id);
}

/// <summary>One court order with its matters, its scope and where it stands.</summary>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderQuery(Guid Id) : IRequest<CourtOrderDto?>;

public sealed record CourtOrderMatterDto(
    Guid Id, string Description, DateOnly? ArrestOrConductOn, DateOnly? OffenseOn, string? CaseNumber, string? ArrestingAgency,
    string? StateTrackingNumber);

/// <param name="Readable">
/// False when the caller could not have put this record on the order (no read permission for its type, the record out
/// of their reach, or a person named and no read of name records): the line is counted and nothing of it is shown
/// (D8), so every other value but <paramref name="Id"/> and who added it is null or empty.
/// </param>
/// <param name="RecordType">Null on a line the caller cannot read, like the record, the disposition, the person and the note.</param>
/// <param name="RecordNumber">The record's number when it was put on the order; null for a case, which has none.</param>
/// <param name="AllowedDispositions">What this order may do to this record, for the screen's choice.</param>
public sealed record CourtOrderScopeLineDto(
    Guid Id,
    bool Readable,
    string? RecordType,
    Guid? RecordId,
    long? RecordNumber,
    string? Disposition,
    Guid? PersonNameId,
    string? Note,
    bool? RetainClosed,
    IReadOnlyList<string> AllowedDispositions,
    DateTime AddedAtUtc,
    string? AddedByName);

/// <summary>A step someone took on the order, for the page's hand-off line.</summary>
public sealed record CourtOrderStepDto(DateTime AtUtc, Guid ByUserId, string? ByName);

/// <param name="Authority">The law the order rests on: the kind's, or the one the clerk typed for a generic kind.</param>
/// <param name="ScopeVersion">Sent back when confirming, so the confirmation names the scope that was read (D32).</param>
/// <param name="CanBeConfirmedByCaller">
/// False when the agency requires another user and the caller declared the scope complete, or when the scope holds a
/// record the caller cannot open; the server refuses either way. It does not say whether the caller holds
/// <c>court-order.confirm</c>: a screen reads that from the session, as for every other action.
/// </param>
/// <param name="ProposedOutcome">A close without an effect that waits for a second person's confirmation (D6).</param>
public sealed record CourtOrderDto(
    Guid Id,
    string Number,
    string KindCode,
    string KindLabel,
    string Effect,
    string? Authority,
    string? Court,
    string? CauseNumber,
    string? County,
    DateOnly? SignedOn,
    DateOnly? FinalOn,
    string SubjectName,
    DateOnly? SubjectDateOfBirth,
    bool ReturnOnly,
    string? ReturnOnlyHelp,
    DateOnly? HearingOn,
    DateOnly? ReceivedOn,
    string? ReceivedFrom,
    string? ReceivedBy,
    DateOnly? StatutoryDueOn,
    DateOnly? DueOn,
    string? DueBasis,
    bool DueSetByHand,
    string? DueNote,
    int? DaysLeft,
    DateOnly? NoticeDueOn,
    string Status,
    string StatusLabel,
    string? HoldReason,
    string? HoldNote,
    CourtOrderStepDto Logged,
    CourtOrderStepDto? Scoped,
    CourtOrderStepDto? Confirmed,
    CourtOrderStepDto? Closed,
    string? ClosedNote,
    string? ProposedOutcome,
    string? ProposedNote,
    CourtOrderStepDto? Proposed,
    bool CloseCanBeConfirmedByCaller,
    IReadOnlyList<CourtOrderMatterDto> Matters,
    IReadOnlyList<CourtOrderScopeLineDto> ScopeLines,
    string ScopeVersion,
    bool CanBeConfirmedByCaller,
    string Version);

/// <summary>The kinds of court order the agency's state offers, for the entry form (decision D3).</summary>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCourtOrderKindsQuery : IRequest<IReadOnlyList<CourtOrderKindDto>>;

/// <param name="Authority">The law the kind rests on; null for a generic kind, whose authority the clerk types.</param>
/// <param name="DateRule">How the kind's date is counted, in words.</param>
public sealed record CourtOrderKindDto(
    string Code, string Label, string Effect, string? Authority, bool NeedsAuthority, string DateRule, bool DateIsStatutory,
    string? ReturnOnlyHelp);

public sealed class GetCourtOrdersValidator : AbstractValidator<GetCourtOrdersQuery>
{
    public GetCourtOrdersValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleForEach(x => x.Statuses).Must(s => CourtOrders.Statuses.Contains(s))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.Statuses)}.");
        RuleFor(x => x.KindCode).MaximumLength(CourtOrders.KindCodeMaxLength);
    }
}

public sealed class GetCourtOrderValidator : AbstractValidator<GetCourtOrderQuery>
{
    public GetCourtOrderValidator() => RuleFor(x => x.Id).NotEmpty();
}

internal static class CourtOrderViews
{
    public static string KindLabel(string code) => CourtOrderKinds.FindAny(code)?.Label ?? code;

    public static int? DaysLeft(CourtOrder order, DateOnly today) =>
        order.IsOpen && order.DueOn is { } due ? due.DayNumber - today.DayNumber : null;

    /// <summary>
    /// The last day for the cannot-identify and no-records answers, shown until the scope is declared (D9): both are
    /// open only to a received order whose scope is still open.
    /// </summary>
    public static DateOnly? NoticeDueOn(CourtOrder order) =>
        order.Status == CourtOrders.Received ? order.NoticeDueOn : null;

    public static string DateRuleText(CourtOrderDateRule rule, int targetDays) =>
        rule.Days is { } days
            ? $"{days} {(rule.BusinessDays ? "business days (Monday to Friday)" : "days")} after receipt ({rule.Basis})"
            : $"{CourtOrders.AgencyTargetBasis}: {targetDays} days after receipt. The law on file sets no number of days.";
}

public sealed class GetCourtOrdersHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<GetCourtOrdersQuery, PagedResult<CourtOrderListItemDto>>
{
    public async Task<PagedResult<CourtOrderListItemDto>> Handle(GetCourtOrdersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var statuses = request.Statuses is { Count: > 0 } asked ? asked : CourtOrders.OpenStatuses;

        var query = db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).Where(o => statuses.Contains(o.Status));
        if (!string.IsNullOrWhiteSpace(request.KindCode))
        {
            var kind = request.KindCode.Trim();
            query = query.Where(o => o.KindCode == kind);
        }

        var total = await query.CountAsync(cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);

        // Orders with a date first, soonest first; a petition notice has none yet and follows, oldest first.
        var rows = await query
            .OrderBy(o => o.DueOn == null ? 1 : 0).ThenBy(o => o.DueOn)
            .ThenBy(o => o.Year).ThenBy(o => o.Number)
            .Skip((page - 1) * request.PageSize).Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        var items = rows.Select(o => new CourtOrderListItemDto(
            o.Id, o.DisplayNumber, o.KindCode, CourtOrderViews.KindLabel(o.KindCode), o.Effect, o.Status,
            CourtOrders.StatusLabel(o.Status), o.ReceivedOn, o.DueOn, o.DueBasis, o.StatutoryDueOn is not null,
            CourtOrderViews.DaysLeft(o, today), CourtOrderViews.NoticeDueOn(o), o.IsOnHold, o.ScopeLines.Count,
            o.ContentVersion.ToString())).ToList();
        return new PagedResult<CourtOrderListItemDto>(items, total, page, request.PageSize);
    }
}

public sealed class GetCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserLookupService users)
    : IRequestHandler<GetCourtOrderQuery, CourtOrderDto?>
{
    public async Task<CourtOrderDto?> Handle(GetCourtOrderQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order is null)
            return null;

        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);

        var userIds = new[]
            {
                order.LoggedByUserId, order.ScopedByUserId ?? Guid.Empty, order.ConfirmedByUserId ?? Guid.Empty,
                order.ClosedByUserId ?? Guid.Empty, order.ProposedByUserId ?? Guid.Empty,
            }
            .Concat(order.ScopeLines.Select(l => l.AddedByUserId))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetDisplayNamesAsync(userIds, cancellationToken);

        CourtOrderStepDto? Step(DateTime? at, Guid? by) =>
            at is { } when && by is { } who ? new CourtOrderStepDto(when, who, names.GetValueOrDefault(who)) : null;

        var callerId = tenant.GetUserId();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, db.Access, order, cancellationToken);
        return new CourtOrderDto(
            order.Id, order.DisplayNumber, order.KindCode, kind?.Label ?? order.KindCode, order.Effect,
            kind?.Authority ?? order.Authority, order.Court, order.CauseNumber, order.County, order.SignedOn, order.FinalOn,
            order.SubjectName, order.SubjectDateOfBirth, order.ReturnOnly, kind?.ReturnOnlyHelp, order.HearingOn,
            order.ReceivedOn, order.ReceivedFrom, order.ReceivedBy, order.StatutoryDueOn, order.DueOn, order.DueBasis,
            order.DueSetByHand, order.DueNote, CourtOrderViews.DaysLeft(order, today), CourtOrderViews.NoticeDueOn(order),
            order.Status, CourtOrders.StatusLabel(order.Status), order.HoldReason, order.HoldNote,
            new CourtOrderStepDto(order.LoggedAtUtc, order.LoggedByUserId, names.GetValueOrDefault(order.LoggedByUserId)),
            Step(order.ScopedAtUtc, order.ScopedByUserId), Step(order.ConfirmedAtUtc, order.ConfirmedByUserId),
            Step(order.ClosedAtUtc, order.ClosedByUserId), order.ClosedNote,
            order.ProposedOutcome, order.ProposedNote, Step(order.ProposedAtUtc, order.ProposedByUserId),
            order.ProposedOutcome is not null && !(settings.RequiresAnotherUser && order.ProposedByUserId == callerId)
                && readable.Count == order.ScopeLines.Count,
            order.Matters.OrderBy(m => m.ArrestOrConductOn).ThenBy(m => m.Description).Select(m => new CourtOrderMatterDto(
                m.Id, m.Description, m.ArrestOrConductOn, m.OffenseOn, m.CaseNumber, m.ArrestingAgency, m.StateTrackingNumber)).ToList(),
            order.ScopeLines.OrderBy(l => l.AddedAtUtc).Select(l => readable.Contains(l.Id)
                ? new CourtOrderScopeLineDto(
                    l.Id, true, l.RecordType, l.RecordId, l.RecordNumber, l.Disposition, l.PersonNameId, l.Note, l.RetainClosed,
                    CourtOrders.AllowedDispositions(order.Effect, l.RecordType, order.ReturnOnly), l.AddedAtUtc,
                    names.GetValueOrDefault(l.AddedByUserId))
                : new CourtOrderScopeLineDto(
                    l.Id, false, null, null, null, null, null, null, null, [], l.AddedAtUtc,
                    names.GetValueOrDefault(l.AddedByUserId))).ToList(),
            order.ScopeVersion.ToString(),
            order.Status == CourtOrders.Scoped && !order.IsOnHold && !(settings.RequiresAnotherUser && order.ScopedByUserId == callerId)
                && readable.Count == order.ScopeLines.Count,
            order.ContentVersion.ToString());
    }
}

public sealed class GetCourtOrderKindsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetCourtOrderKindsQuery, IReadOnlyList<CourtOrderKindDto>>
{
    public async Task<IReadOnlyList<CourtOrderKindDto>> Handle(GetCourtOrderKindsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        return settings.State.CourtOrderKinds.Select(k => new CourtOrderKindDto(
            k.Code, k.Label, k.Effect, k.Authority, k.NeedsAuthority,
            CourtOrderViews.DateRuleText(k.DateRule, settings.TargetDays), k.DateRule.IsStatutory, k.ReturnOnlyHelp)).ToList();
    }
}
