using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ProtectionOrders.Commands;

public sealed class RecordProtectionOrderServiceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification, IUserLookupService users)
    : IRequestHandler<RecordProtectionOrderServiceCommand, Guid>
{
    public async Task<Guid> Handle(RecordProtectionOrderServiceCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        var entry = request.Entry;

        if (entry.MethodId is { } methodId)
            await ProtectionOrderRules.EnsurePicklistItemAsync(db, tenant.GetAgencyId(), methodId,
                PicklistTypes.ProtectionOrderServiceMethod, "The service method", cancellationToken);

        // D16: "a user of the agency". The serving officer is usually the one recording it.
        if (entry.ServedByUserId is { } servedBy && servedBy != modification.UserId
            && await users.GetAgencyIdAsync(servedBy, cancellationToken) != order.AgencyId)
            throw ProtectionOrder.Invalid("Who served the order must be a user of the agency, or named in text.");

        var id = order.RecordService(entry, modification, agency.Today(DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class WithdrawProtectionOrderServiceHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<WithdrawProtectionOrderServiceCommand>
{
    public async Task Handle(WithdrawProtectionOrderServiceCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        order.WithdrawService(request.EntryId, request.Reason, modification);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RecordProtectionOrderModificationHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<RecordProtectionOrderModificationCommand, Guid>
{
    public async Task<Guid> Handle(RecordProtectionOrderModificationCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        var id = order.RecordModification(request.Modification, modification, agency.Today(DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class WithdrawProtectionOrderModificationHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<WithdrawProtectionOrderModificationCommand>
{
    public async Task Handle(WithdrawProtectionOrderModificationCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        order.WithdrawModification(request.ModificationId, request.Reason, modification);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ChangeProtectionOrderExpiryHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<ChangeProtectionOrderExpiryCommand, IReadOnlyList<ProtectionOrderAdvisoryDto>>
{
    public async Task<IReadOnlyList<ProtectionOrderAdvisoryDto>> Handle(ChangeProtectionOrderExpiryCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        order.ChangeExpiry(request.Change, modification, agency.Today(DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);

        var typeValue = await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == order.TypeId)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken);
        return ProtectionOrderRules.Advisories(order, agency.RuleFor(typeValue));
    }
}

public sealed class RecordProtectionOrderCustodyNoticeHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<RecordProtectionOrderCustodyNoticeCommand, Guid>
{
    public async Task<Guid> Handle(RecordProtectionOrderCustodyNoticeCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        var id = order.RecordCustodyNotice(request.Notice, modification, agency.Today(DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class WithdrawProtectionOrderCustodyNoticeHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<WithdrawProtectionOrderCustodyNoticeCommand>
{
    public async Task Handle(WithdrawProtectionOrderCustodyNoticeCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        order.WithdrawCustodyNotice(request.NoticeId, request.Reason, modification);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class TerminateProtectionOrderHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<TerminateProtectionOrderCommand, Guid>
{
    public async Task<Guid> Handle(TerminateProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        if (request.Termination.SupersedingOrderId is { } superseding && superseding != order.Id)
            await ProtectionOrderRules.EnsureOtherOrderAsync(db, superseding, cancellationToken);

        var id = order.Terminate(request.Termination, modification, agency.Today(DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class WithdrawProtectionOrderTerminationHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<WithdrawProtectionOrderTerminationCommand>
{
    public async Task Handle(WithdrawProtectionOrderTerminationCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        order.WithdrawTermination(request.TerminationId, request.Reason, modification);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class LinkRelatedProtectionOrderHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<LinkRelatedProtectionOrderCommand, Guid>
{
    public async Task<Guid> Handle(LinkRelatedProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        if (request.Link.OtherOrderId != order.Id)
            await ProtectionOrderRules.EnsureOtherOrderAsync(db, request.Link.OtherOrderId, cancellationToken);

        var id = order.LinkRelatedOrder(request.Link, modification);
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

public sealed class UnlinkRelatedProtectionOrderHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<UnlinkRelatedProtectionOrderCommand>
{
    public async Task Handle(UnlinkRelatedProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        order.UnlinkRelatedOrder(request.LinkId, modification);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class LinkProtectionOrderRecordsHandler(IApplicationDbContext db, IModificationContext modification, ICurrentUserContext user)
    : IRequestHandler<LinkProtectionOrderRecordsCommand>
{
    public async Task Handle(LinkProtectionOrderRecordsCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var access = db.Access;

        // Naming a record of a type the caller cannot read is refused ("visibility is in the query": a write that links
        // a record needs that record's read permission).
        if ((!access.CanReadIncidents && request.IncidentId is not null) || (!access.CanReadArrests && request.ArrestId is not null))
            throw new UnauthorizedAccessException("You don't have permission to do this.");

        // A link the caller cannot see is kept as it is, so it can be neither cleared nor replaced from a view that does
        // not show it: a type they may not read, or a record restricted from them or deleted, which the order's read shows
        // as null. Judged as the read judges it (LinkedRecords), so what a screen sends back never erases what it was not
        // shown, as a warrant's links are (#449).
        var shown = await LinkedRecords.LoadRecordLinksAsync(db, [order], cancellationToken);
        // So is one that a victim's pseudonym hides (roadmap 1.27).
        var (incidents, arrests) = await ProtectionOrderPseudonyms.LinksToChangeAsync(
            db, user, order, shown, request.IncidentId, request.ArrestId, cancellationToken);
        const string incidentNotFound = "The incident to link was not found.";
        const string arrestNotFound = "The arrest to link was not found.";
        var incidentId = Kept(order.IncidentId, incidents, request.IncidentId, incidentNotFound);
        var arrestId = Kept(order.ArrestId, arrests, request.ArrestId, arrestNotFound);

        // A record named anew must be one the caller may read; one already linked is not read again.
        if (incidentId is { } incident && incident != order.IncidentId
            && !await db.Incidents.WhereVisibleTo(access).AnyAsync(i => i.Id == incident, cancellationToken))
            throw new InvalidOperationException(incidentNotFound);
        if (arrestId is { } arrest && arrest != order.ArrestId
            && !await db.Arrests.WhereVisibleTo(access).AnyAsync(a => a.Id == arrest, cancellationToken))
            throw new InvalidOperationException(arrestNotFound);

        if (order.LinkRecords(incidentId, arrestId, modification))
            await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The link to save: the requested one, unless the current link is hidden from the caller, which is kept (sending
    /// null, or its id, keeps it). Naming another record while a hidden one stands is refused with the answer naming a
    /// record that cannot be read gets, so the refusal says nothing of the hidden record.
    /// </summary>
    private static Guid? Kept(Guid? current, IReadOnlyDictionary<Guid, long> shown, Guid? requested, string notFound)
    {
        if (current is not { } id || shown.ContainsKey(id))
            return requested;
        if (requested is not null && requested != id)
            throw new InvalidOperationException(notFound);
        return id;
    }
}
