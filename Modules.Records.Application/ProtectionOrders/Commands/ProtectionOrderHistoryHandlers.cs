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

public sealed class LinkProtectionOrderRecordsHandler(IApplicationDbContext db, IModificationContext modification)
    : IRequestHandler<LinkProtectionOrderRecordsCommand>
{
    public async Task Handle(LinkProtectionOrderRecordsCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(db, request.ProtectionOrderId, cancellationToken);
        var access = db.Access;

        // A link to a type the caller cannot read is kept, never cleared or replaced by them ("visibility is in the
        // query": a write that links a record needs that record's read permission), and naming one is refused.
        if ((!access.CanReadIncidents && request.IncidentId is not null) || (!access.CanReadArrests && request.ArrestId is not null))
            throw new UnauthorizedAccessException("You don't have permission to do this.");
        var incidentId = access.CanReadIncidents ? request.IncidentId : order.IncidentId;
        if (access.CanReadIncidents && incidentId is { } incident
            && !await db.Incidents.WhereVisibleTo(access).AnyAsync(i => i.Id == incident, cancellationToken))
            throw new InvalidOperationException("The incident to link was not found.");

        var arrestId = access.CanReadArrests ? request.ArrestId : order.ArrestId;
        if (access.CanReadArrests && arrestId is { } arrest
            && !await db.Arrests.WhereVisibleTo(access).AnyAsync(a => a.Id == arrest, cancellationToken))
            throw new InvalidOperationException("The arrest to link was not found.");

        if (order.LinkRecords(incidentId, arrestId, modification))
            await db.SaveChangesAsync(cancellationToken);
    }
}
