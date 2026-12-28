using Modules.Records.Application.Common;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders.Queries;

/// <summary>One order of the caller's agency, without its confidential details (D11).</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record GetProtectionOrderByIdQuery(Guid ProtectionOrderId) : IRequest<ProtectionOrderDto?>;

/// <summary>One order of the caller's agency by its record number.</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(RecordNumber))]
public sealed record GetProtectionOrderByRecordNumberQuery(long RecordNumber) : IRequest<ProtectionOrderDto?>;

/// <summary>
/// The confidential details of an order (D11): the protected people's contact details and the places' descriptions.
/// Needs <see cref="Permissions.ProtectionOrderRead"/> as well, checked in the handler. Its own request, so each view is
/// its own audit row ("who looked at the victim's address").
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderConfidential)]
[Audited(AuditKind.View, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record GetProtectionOrderConfidentialDetailsQuery(Guid ProtectionOrderId) : IRequest<ProtectionOrderConfidentialDetailsDto?>;

/// <summary>
/// One page of the agency's orders. <paramref name="Statuses"/> filters by status on today's date in the agency's
/// calendar (any of them); <paramref name="Search"/> matches the record number or the court's case number, ignoring case;
/// <paramref name="Served"/> true keeps the orders served as they now stand (the latest standing version has a standing
/// served entry, <c>ProtectionOrder.ServiceState</c>), false the rest.
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.List)]
public sealed record GetProtectionOrdersPageQuery(
    IReadOnlyList<ProtectionOrderStatusFilter>? Statuses = null,
    Guid? TypeId = null,
    ProtectionOrderSource? ReceivedFrom = null,
    Guid? NameId = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    DateOnly? ReceivedFromDate = null,
    DateOnly? ReceivedToDate = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Search = null,
    [property: AuditKeep] string SortField = ProtectionOrderSortFields.Expires,
    bool SortDescending = false,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    bool? Served = null) : IRequest<PagedResult<ProtectionOrderListItemDto>>;

/// <summary>The columns the order list sorts by.</summary>
public static class ProtectionOrderSortFields
{
    public const string Expires = "expires";
    public const string Issued = "issued";
    public const string Received = "received";
    public const string RecordNumber = "num";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Expires, Issued, Received, RecordNumber };
}

/// <summary>
/// The orders of the caller's agency that name a person, for the section on their name record: in force first. Needs
/// <see cref="Permissions.NameRead"/> as well (checked in the handler). Follows the person's merges, so an order on a
/// name merged into this one is shown too. Null when the name is not there for the caller (another jurisdiction's, none,
/// or deleted, unless they may see deleted names and it has orders): told apart here rather than by reading the name,
/// which would add a View of the person to the access trail for every empty section (as for warrants, Fixes F1). The
/// HTTP route answers null with a 404; the classic page, which shows a name it has already read, says none is on record.
/// The orders in force that name a person hidden from the caller by D15 whose name matches this one as the duplicate check
/// on create would stop on are one restricted item, first, which names none of them (roadmap 1.3, decision 6c:
/// <see cref="HiddenNameMatches"/>); the access row names each by its id.
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.Search, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetProtectionOrdersForNameQuery(Guid NameId) : IRequest<IReadOnlyList<ProtectionOrderOnNameDto>?>;

/// <summary>The lists an order form offers, filtered by the agency's state (D8), and the expiring-soon window.</summary>
[RequiresPermission(Permissions.ProtectionOrderRead)]
[Audited(AuditKind.Reference)]
public sealed record GetProtectionOrderOptionsQuery : IRequest<ProtectionOrderOptionsDto>;

public sealed class GetProtectionOrdersPageQueryValidator : AbstractValidator<GetProtectionOrdersPageQuery>
{
    public GetProtectionOrdersPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField).Must(ProtectionOrderSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.Search).MaximumLength(ProtectionOrder.CourtCaseNumberMaxLength);
        RuleForEach(x => x.Statuses).IsInEnum();
        RuleFor(x => x.ReceivedFrom).IsInEnum().When(x => x.ReceivedFrom is not null);
    }
}

public sealed class GetProtectionOrderHandlers :
    IRequestHandler<GetProtectionOrderByIdQuery, ProtectionOrderDto?>,
    IRequestHandler<GetProtectionOrderByRecordNumberQuery, ProtectionOrderDto?>,
    IRequestHandler<GetProtectionOrderConfidentialDetailsQuery, ProtectionOrderConfidentialDetailsDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ICurrentUserContext _user;

    public GetProtectionOrderHandlers(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user)
    {
        _db = db;
        _tenant = tenant;
        _user = user;
    }

    public Task<ProtectionOrderDto?> Handle(GetProtectionOrderByIdQuery request, CancellationToken cancellationToken) =>
        ReadAsync(o => o.Id == request.ProtectionOrderId, cancellationToken);

    public Task<ProtectionOrderDto?> Handle(GetProtectionOrderByRecordNumberQuery request, CancellationToken cancellationToken) =>
        ReadAsync(o => o.RecordNumber == request.RecordNumber, cancellationToken);

    public async Task<ProtectionOrderConfidentialDetailsDto?> Handle(
        GetProtectionOrderConfidentialDetailsQuery request, CancellationToken cancellationToken)
    {
        ProtectionOrderRules.EnsurePermission(_user, Permissions.ProtectionOrderRead);
        var order = await _db.ProtectionOrders.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .FirstOrDefaultAsync(o => o.Id == request.ProtectionOrderId, cancellationToken);
        if (order is null)
            return null;

        var contacts = order.GetProtectedParties()
            .Select(p => order.ProtectedContacts.FirstOrDefault(c => c.PartyId == p.Id) is { } c
                ? new ProtectedContactDto(p.Id, c.GetAddress(), c.Phone, c.WorkplaceName, c.GetWorkplaceAddress(), c.ChildCareOrSchool)
                : new ProtectedContactDto(p.Id, null, null, null, null, null))
            .ToList();
        var places = order.Places.Select(p => new ProtectedPlaceDescriptionDto(p.Id, p.Description)).ToList();

        // The juvenile mask holds here too (roadmap 1.3, PR 4c): the confidential details are a protected person's, not the
        // juvenile's, so the restrained address, the advisory naming it a protected person's (where the juvenile lives) and
        // a place of service at it are left out for a reader who may not see juvenile records.
        var agency = await ProtectionOrderAgency.ReadAsync(_db, order.AgencyId, cancellationToken);
        var masked = await ProtectionOrderRules.MasksJuvenileAsync(_db, agency, order, cancellationToken);
        var home = masked ? order.GetRestrainedAddress() : null;

        // D11: a shared residence (exclusive possession, PCO 03) is worth a second look.
        var advisories = new List<ProtectionOrderAdvisoryDto>();
        if (order.RestrainedAddressIsProtected() && !masked)
            advisories.Add(new("restrained-address-is-protected",
                "The restrained person's address on the order is a protected person's address, so it is withheld from the order's " +
                "other readers. Check the order (exclusive possession of the residence)."));

        var servicePlaces = order.ServiceEntries
            .Where(e => order.MentionsProtectedAddress(e.Place)
                        && !(home is { Street: not null } && PostalAddress.Mentions(e.Place, home)))
            .Select(e => new ProtectedServicePlaceDto(e.Id, e.Place!))
            .ToList();
        var restrainedAddress = masked ? null : order.GetRestrainedAddress();
        return new ProtectionOrderConfidentialDetailsDto(order.Id, contacts, places, advisories, restrainedAddress, servicePlaces);
    }

    private async Task<ProtectionOrderDto?> ReadAsync(
        System.Linq.Expressions.Expression<Func<ProtectionOrder, bool>> predicate, CancellationToken cancellationToken)
    {
        var order = await _db.ProtectionOrders.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .FirstOrDefaultAsync(predicate, cancellationToken);
        if (order is null)
            return null;

        var agency = await ProtectionOrderAgency.ReadAsync(_db, order.AgencyId, cancellationToken);
        var presenter = await ProtectionOrderPresenter.LoadAsync(_db, agency, [order], DateTime.UtcNow, _user, cancellationToken);
        return presenter.ToDto(order);
    }
}

public sealed class GetProtectionOrdersPageHandler : IRequestHandler<GetProtectionOrdersPageQuery, PagedResult<ProtectionOrderListItemDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public GetProtectionOrdersPageHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<PagedResult<ProtectionOrderListItemDto>> Handle(GetProtectionOrdersPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenant.GetAgencyId();
        var agency = await ProtectionOrderAgency.ReadAsync(_db, agencyId, cancellationToken);
        var today = agency.Today(DateTime.UtcNow);
        DateOnly? soonUntil = agency.ExpiringSoonDays > 0 ? today.AddDays(agency.ExpiringSoonDays) : null;
        var movableTypeIds = await MovableTypeIdsAsync(_db, agency, agencyId, cancellationToken);

        var query = _db.ProtectionOrders.AsNoTracking().WhereVisibleTo(_db.Access);

        if (request.Statuses is { Count: > 0 } statuses)
        {
            System.Linq.Expressions.Expression<Func<ProtectionOrder, bool>>? any = null;
            foreach (var status in statuses.Distinct())
            {
                var next = ProtectionOrderStatusFilters.For(status, today, soonUntil, movableTypeIds);
                any = any is null ? next : OrElse(any, next);
            }
            query = query.Where(any!);
        }

        if (request.Served is { } served)
            query = query.Where(served ? ProtectionOrderStatusFilters.Served : ProtectionOrderStatusFilters.NotServed);
        if (request.TypeId is { } typeId)
            query = query.Where(o => o.TypeId == typeId);
        if (request.ReceivedFrom is { } source)
            query = query.Where(o => o.ReceivedFrom == source);
        if (request.NameId is { } nameId)
            query = query.Where(o => o.Parties.Any(p => p.NameId == nameId));
        if (request.IssuedFrom is { } issuedFrom)
            query = query.Where(o => o.IssuedOn >= issuedFrom);
        if (request.IssuedTo is { } issuedTo)
            query = query.Where(o => o.IssuedOn <= issuedTo);
        if (request.ReceivedFromDate is { } receivedFrom)
            query = query.Where(o => o.ReceivedOn >= receivedFrom);
        if (request.ReceivedToDate is { } receivedTo)
            query = query.Where(o => o.ReceivedOn <= receivedTo);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = long.TryParse(term, out var number)
                ? query.Where(o => o.RecordNumber == number || (o.CourtCaseNumber != null && o.CourtCaseNumber.ToLower().Contains(term)))
                : query.Where(o => o.CourtCaseNumber != null && o.CourtCaseNumber.ToLower().Contains(term));
        }

        var ordered = (request.SortField, request.SortDescending) switch
        {
            (ProtectionOrderSortFields.Issued, false) => query.OrderBy(o => o.IssuedOn).ThenBy(o => o.RecordNumber),
            (ProtectionOrderSortFields.Issued, true) => query.OrderByDescending(o => o.IssuedOn).ThenByDescending(o => o.RecordNumber),
            (ProtectionOrderSortFields.Received, false) => query.OrderBy(o => o.ReceivedOn).ThenBy(o => o.RecordNumber),
            (ProtectionOrderSortFields.Received, true) => query.OrderByDescending(o => o.ReceivedOn).ThenByDescending(o => o.RecordNumber),
            (ProtectionOrderSortFields.RecordNumber, false) => query.OrderBy(o => o.RecordNumber),
            (ProtectionOrderSortFields.RecordNumber, true) => query.OrderByDescending(o => o.RecordNumber),
            // Expiry: orders with a date by date, then those without one (non-expiring, not stated).
            (_, false) => query.OrderBy(o => o.ExpiresOn == null).ThenBy(o => o.ExpiresOn).ThenBy(o => o.RecordNumber),
            (_, true) => query.OrderBy(o => o.ExpiresOn == null).ThenByDescending(o => o.ExpiresOn).ThenByDescending(o => o.RecordNumber),
        };

        var (rows, totalCount, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var presenter = await ProtectionOrderPresenter.LoadAsync(_db, agency, rows, DateTime.UtcNow, reader: null, cancellationToken);
        return new PagedResult<ProtectionOrderListItemDto>(rows.Select(presenter.ToListItem).ToList(), totalCount, page, request.PageSize);
    }

    /// <summary>The agency's order types whose state rule says the expiry can move by law (D7).</summary>
    internal static async Task<IReadOnlyCollection<Guid>> MovableTypeIdsAsync(
        IApplicationDbContext db, ProtectionOrderAgency agency, Guid agencyId, CancellationToken cancellationToken)
    {
        var types = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.ProtectionOrderType)
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        return types.Where(t => agency.RuleFor(t.Value)?.ExpiryMayMoveByLaw is not null).Select(t => t.Id).ToList();
    }

    private static System.Linq.Expressions.Expression<Func<T, bool>> OrElse<T>(
        System.Linq.Expressions.Expression<Func<T, bool>> left, System.Linq.Expressions.Expression<Func<T, bool>> right)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(T), "o");
        var body = System.Linq.Expressions.Expression.OrElse(
            new ParameterReplacer(left.Parameters[0], parameter).Visit(left.Body),
            new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body));
        return System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterReplacer(System.Linq.Expressions.ParameterExpression from, System.Linq.Expressions.ParameterExpression to)
        : System.Linq.Expressions.ExpressionVisitor
    {
        protected override System.Linq.Expressions.Expression VisitParameter(System.Linq.Expressions.ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}

public sealed class GetProtectionOrdersForNameHandler : IRequestHandler<GetProtectionOrdersForNameQuery, IReadOnlyList<ProtectionOrderOnNameDto>?>
{
    /// <summary>The longest chain of merges followed back (A into B, B into C ...), as <c>ActiveNames</c> follows forward.</summary>
    private const int MaxChain = 10;

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ICurrentUserContext _user;

    public GetProtectionOrdersForNameHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user)
    {
        _db = db;
        _tenant = tenant;
        _user = user;
    }

    public async Task<IReadOnlyList<ProtectionOrderOnNameDto>?> Handle(GetProtectionOrdersForNameQuery request, CancellationToken cancellationToken)
    {
        ProtectionOrderRules.EnsurePermission(_user, Permissions.NameRead);
        // A deleted name is not found for a reader who may not see deleted names (roadmap 1.3, D30), nor are the orders
        // that name it, as for its other links (GetNameLinks).
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_db, MasterIndexTypes.Name, request.NameId, cancellationToken))
            return null;
        var jurisdictionId = _tenant.GetJurisdictionId();

        // The person and every name merged into them (a backstop for D28: a merge moves the parties anyway).
        var nameIds = new HashSet<Guid> { request.NameId };
        var frontier = new List<Guid> { request.NameId };
        for (var i = 0; i < MaxChain && frontier.Count > 0; i++)
        {
            var current = frontier;
            frontier = await _db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && current.Contains(n.MergedIntoNameId.Value))
                .Select(n => n.Id)
                .ToListAsync(cancellationToken);
            frontier = frontier.Where(nameIds.Add).ToList();
        }

        var orders = await _db.ProtectionOrders.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .Where(o => o.Parties.Any(p => nameIds.Contains(p.NameId)))
            .ToListAsync(cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(_db, _tenant.GetAgencyId(), cancellationToken);
        // Roadmap 1.3, decision 6c: the orders in force on a hidden name (D15) that matches this one, so a duplicate created
        // for a hidden juvenile still shows that an order is on file.
        var pastD15 = await PastHiddenNamesAsync(agency, request.NameId, jurisdictionId, orders.Select(o => o.Id).ToList(), cancellationToken);
        if (orders.Count == 0 && pastD15.Count == 0)
            return await NameExistsAsync(request.NameId, jurisdictionId, cancellationToken) ? [] : null;

        var presenter = await ProtectionOrderPresenter.LoadAsync(_db, agency, orders, DateTime.UtcNow, _user, cancellationToken);
        var listed = orders
            // A person on both sides of an order (two names merged, D28) is shown as restrained: the safer reading for an
            // officer. The order's own agency is advised to correct it.
            .Select(o => presenter.ToOnName(o,
                o.Parties.Any(p => p.Role == ProtectionOrderPartyRole.Restrained && nameIds.Contains(p.NameId))
                    ? ProtectionOrderPartyRole.Restrained
                    : ProtectionOrderPartyRole.Protected,
                nameIds))
            .OrderByDescending(o => o.InForce)
            .ThenBy(o => o.ExpiresOn is null ? 0 : 1)
            .ThenByDescending(o => o.ExpiresOn)
            .ThenByDescending(o => o.RecordNumber)
            .ToList();
        // One restricted item stands for every order behind it, so the answer gives no count of them.
        return new ProtectionOrdersOnName(
            pastD15.Count == 0 ? listed : [ProtectionOrderPresenter.Restricted(pastD15[0]), .. listed], pastD15);
    }

    /// <summary>
    /// Roadmap 1.3, decision 6c (<see cref="HiddenNameMatches"/>): the agency's orders in force, other than those
    /// <paramref name="shown"/>, that name a person hidden from the caller by D15 whose name matches <paramref name="nameId"/>.
    /// Read to decide: only that one exists leaves the handler, never a fact of the order or of the hidden name.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> PastHiddenNamesAsync(
        ProtectionOrderAgency agency, Guid nameId, Guid jurisdictionId, IReadOnlyCollection<Guid> shown, CancellationToken cancellationToken)
    {
        var access = _db.Access;
        if (access.SeesEveryName || !access.CanReadProtectionOrders || access.AgencyId == Guid.Empty)
            return [];
        var agencyId = access.AgencyId;
        var movableTypeIds = await GetProtectionOrdersPageHandler.MovableTypeIdsAsync(_db, agency, agencyId, cancellationToken);
        var inForce = ProtectionOrderStatusFilters.For(ProtectionOrderStatusFilter.InForce, agency.Today(DateTime.UtcNow), null, movableTypeIds);
        var juvenileOnly = _db.JuvenileOnlyNameRecords.Select(j => j.NameId);
        // Few: the orders in force naming a juvenile-only name. Their parties are read with them (one query, on every provider).
        var onHidden = await _db.ProtectionOrders.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(inForce)
            .Where(o => !shown.Contains(o.Id) && o.Parties.Any(p => juvenileOnly.Contains(p.NameId)))
            .ToListAsync(cancellationToken);
        if (onHidden.Count == 0)
            return [];

        var matches = await HiddenNameMatches.FindAsync(
            _db, jurisdictionId, [nameId], onHidden.SelectMany(o => o.Parties.Select(p => p.NameId)).Distinct().ToList(), cancellationToken);
        return matches.TryGetValue(nameId, out var names)
            ? onHidden.Where(o => o.Parties.Any(p => names.Contains(p.NameId))).Select(o => o.Id).Order().ToList()
            : [];
    }

    /// <summary>
    /// For an empty answer: whether the name is in the caller's jurisdiction and not deleted, as reading it would find it
    /// (the name read keeps no deleted name). Read to decide: only that leaves this method, and the request's own row (a
    /// Search naming the person) is the only one written, never a View of the name.
    /// </summary>
    private Task<bool> NameExistsAsync(Guid nameId, Guid jurisdictionId, CancellationToken cancellationToken) =>
        _db.Names.AsNoTracking().AnyAsync(n => n.Id == nameId && n.JurisdictionId == jurisdictionId, cancellationToken);
}

public sealed class GetProtectionOrderOptionsHandler : IRequestHandler<GetProtectionOrderOptionsQuery, ProtectionOrderOptionsDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ISender _sender;

    public GetProtectionOrderOptionsHandler(IApplicationDbContext db, ITenantProvider tenant, ISender sender)
    {
        _db = db;
        _tenant = tenant;
        _sender = sender;
    }

    public async Task<ProtectionOrderOptionsDto> Handle(GetProtectionOrderOptionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenant.GetAgencyId();
        var agency = await ProtectionOrderAgency.ReadAsync(_db, agencyId, cancellationToken);
        string[] types =
        [
            PicklistTypes.ProtectionOrderType, PicklistTypes.ProtectionOrderCondition,
            PicklistTypes.ProtectionOrderRelationship, PicklistTypes.ProtectionOrderServiceMethod,
        ];
        // A list the agency has never used is seeded with its state's defaults, as every picklist is on first use.
        var held = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType))
            .Select(p => p.PicklistType)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var type in types.Except(held))
            await _sender.Send(new SeedDefaultPicklistItemsCommand(type), cancellationToken);

        var items = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.IsActive && types.Contains(p.PicklistType))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.Label })
            .ToListAsync(cancellationToken);

        // D8: another state's items are never offered, whatever the picklist holds.
        IReadOnlyList<ProtectionOrderOptionDto> Of(string type) => items
            .Where(i => i.PicklistType == type && StateMarkedValues.IsAvailableFor(i.Value, agency.State.Code))
            .Select(i => new ProtectionOrderOptionDto(i.Id, i.Value, i.Label,
                type == PicklistTypes.ProtectionOrderCondition ? NcicProtectionOrderConditions.NcicCodeFor(i.Value) : null))
            .ToList();

        return new ProtectionOrderOptionsDto(
            Of(PicklistTypes.ProtectionOrderType),
            Of(PicklistTypes.ProtectionOrderCondition),
            Of(PicklistTypes.ProtectionOrderRelationship),
            Of(PicklistTypes.ProtectionOrderServiceMethod),
            agency.ExpiringSoonDays);
    }
}
