using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.ProtectionOrders.Commands;

public sealed class CreateProtectionOrderHandler : IRequestHandler<CreateProtectionOrderCommand, CreateProtectionOrderResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public CreateProtectionOrderHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<CreateProtectionOrderResult> Handle(CreateProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = _tenant.GetAgencyId();
        var agency = await ProtectionOrderAgency.ReadAsync(_db, agencyId, cancellationToken);
        var (details, typeValue) = await ProtectionOrderRules.ResolveAsync(_db, _tenant, agency, request.Details, existing: null, cancellationToken);

        var order = new ProtectionOrderFactory().Create(
            _tenant.GetJurisdictionId(), agencyId, details, request.Expiry, agency.Today(DateTime.UtcNow), _tenant.GetUserId());
        order.SetRestrainedPersonIsJuvenile(await ProtectionOrderRules.RestrainedPersonIsJuvenileAsync(_db, agency, order, cancellationToken));

        _db.ProtectionOrders.Add(order);
        await _db.SaveChangesAsync(cancellationToken);

        return new CreateProtectionOrderResult(order.Id, order.RecordNumber, ProtectionOrderRules.Advisories(order, agency.RuleFor(typeValue)));
    }
}

public sealed class UpdateProtectionOrderHandler : IRequestHandler<UpdateProtectionOrderCommand, IReadOnlyList<ProtectionOrderAdvisoryDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly IModificationContext _modification;
    private readonly ICurrentUserContext _user;

    public UpdateProtectionOrderHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification, ICurrentUserContext user)
    {
        _db = db;
        _tenant = tenant;
        _modification = modification;
        _user = user;
    }

    public async Task<IReadOnlyList<ProtectionOrderAdvisoryDto>> Handle(UpdateProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion, "protection order");
        var agency = await ProtectionOrderAgency.ReadAsync(_db, order.AgencyId, cancellationToken);

        // The order's own view withholds a restrained address that is a protected person's (D11), or a juvenile's from a
        // reader who may not see juvenile records (roadmap 1.3), so an edit made from it sends none: that keeps the stored
        // address, never clears it. Replacing it with another address still works.
        var maskedBefore = await ProtectionOrderRules.MasksJuvenileAsync(_db, agency, order, cancellationToken);
        var input = request.Details.RestrainedAddress is null
                    && (order.RestrainedAddressIsProtected() || maskedBefore)
            ? request.Details with { RestrainedAddress = order.GetRestrainedAddress() }
            : request.Details;
        var (details, typeValue) = await ProtectionOrderRules.ResolveAsync(_db, _tenant, agency, input, order, cancellationToken);

        var withheld = order.SnapshotWithheldAddresses();
        var confidential = order.WithConfidentialDetails();
        await ProtectionOrderPseudonyms.ChangeAsync(_db, _user, order,
            () => order.Update(details, _modification, agency.Today(DateTime.UtcNow)), cancellationToken);
        // Nothing is saved by a refusal: the context is this handler's own.
        // Removing a protected person or place deletes their confidential details, so it is for someone who may see
        // them (D11). Refused whatever the details hold, so the refusal says nothing about them beyond that some exist.
        var remaining = order.WithConfidentialDetails();
        if (!_user.HasPermission(Permissions.ProtectionOrderConfidential) && !confidential.IsSubsetOf(remaining))
            throw Domain.Entities.ProtectionOrder.Invalid(ProtectionOrderRules.RemovalNeedsConfidentialMessage);
        // And no correction shows a withheld address to every reader: removing the protected person whose address it is
        // would (D11). Only a holder of the confidential details, who can read the address, gets this far with a removal.
        // Said without naming the address to a reader the juvenile mask applies to: that it is a protected person's is
        // withheld from them (where the juvenile lives, and with whom).
        if (order.ShowsWithheldSince(withheld))
            throw Domain.Entities.ProtectionOrder.Invalid(maskedBefore
                ? ProtectionOrderRules.WithheldDetailsMessage
                : ProtectionOrderRules.WithheldAddressShownMessage);
        order.SetRestrainedPersonIsJuvenile(await ProtectionOrderRules.RestrainedPersonIsJuvenileAsync(_db, agency, order, cancellationToken));
        // Nor does a correction lift the juvenile mask for the reader it applies to (another restrained person, a later issue
        // date): the address kept above, and the date of birth, would then show. Someone who may see juvenile records makes it.
        if (maskedBefore && !await ProtectionOrderRules.MasksJuvenileAsync(_db, agency, order, cancellationToken))
            throw Domain.Entities.ProtectionOrder.Invalid(ProtectionOrderRules.JuvenileMaskLiftedMessage);
        await _db.SaveChangesAsync(cancellationToken);

        return ProtectionOrderRules.Advisories(order, agency.RuleFor(typeValue));
    }
}

public sealed class UpdateProtectionOrderConfidentialDetailsHandler : IRequestHandler<UpdateProtectionOrderConfidentialDetailsCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _user;
    private readonly IModificationContext _modification;

    public UpdateProtectionOrderConfidentialDetailsHandler(IApplicationDbContext db, ICurrentUserContext user, IModificationContext modification)
    {
        _db = db;
        _user = user;
        _modification = modification;
    }

    public async Task Handle(UpdateProtectionOrderConfidentialDetailsCommand request, CancellationToken cancellationToken)
    {
        ProtectionOrderRules.EnsurePermission(_user, Permissions.ProtectionOrderWrite);
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        order.UpdateConfidentialDetails(request.Contacts, request.Places, _modification);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class SoftDeleteProtectionOrderHandler : IRequestHandler<SoftDeleteProtectionOrderCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly IModificationContext _modification;

    public SoftDeleteProtectionOrderHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    {
        _db = db;
        _tenant = tenant;
        _modification = modification;
    }

    public async Task Handle(SoftDeleteProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        // Not while someone else has it open: their save would follow a record that is gone.
        var timeout = await LockTimeoutResolver.ResolveAsync(_db, order.AgencyId, cancellationToken);
        if (order.IsLockedByAnother(_tenant.GetUserId(), timeout))
            throw new Domain.Common.Exceptions.DomainException("record.locked",
                "This order is being edited by another user. Try again when it is released.");

        order.SoftDelete(_tenant.GetUserId(), request.Reason);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RestoreProtectionOrderHandler : IRequestHandler<RestoreProtectionOrderCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public RestoreProtectionOrderHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task Handle(RestoreProtectionOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken, includeDeleted: true);
        order.Restore(_tenant.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>The edit lock on an order, as on an arrest: one agency's record, under that agency's lock timeout.</summary>
public sealed class ProtectionOrderLockHandlers :
    IRequestHandler<AcquireProtectionOrderLockCommand>,
    IRequestHandler<RenewProtectionOrderLockCommand>,
    IRequestHandler<ReleaseProtectionOrderLockCommand>,
    IRequestHandler<TakeOverProtectionOrderLockCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly IModificationContext _modification;
    private readonly ICurrentUserContext _user;
    private readonly IUserLookupService _users;

    public ProtectionOrderLockHandlers(
        IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification, ICurrentUserContext user,
        IUserLookupService users)
    {
        _db = db;
        _tenant = tenant;
        _modification = modification;
        _user = user;
        _users = users;
    }

    public async Task Handle(AcquireProtectionOrderLockCommand request, CancellationToken cancellationToken)
    {
        // Anyone who may change the order or record its service may hold the lock (D22).
        if (!_user.HasPermission(Permissions.ProtectionOrderWrite))
            ProtectionOrderRules.EnsurePermission(_user, Permissions.ProtectionOrderServe);

        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        var timeout = await LockTimeoutResolver.ResolveAsync(_db, order.AgencyId, cancellationToken);
        order.AcquireLock(_modification, timeout);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RenewProtectionOrderLockCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        order.RenewLock(_modification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ReleaseProtectionOrderLockCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        order.ReleaseLock(_modification);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Takes over another user's live lock once every check of <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has
    /// passed (the agency's takeover roles, the holder the caller was shown, the order's own rules), the checks
    /// <c>CanTakeOverRecordLockQuery</c> runs, so the advice and the takeover agree. An order is its agency's only, so
    /// the holder is always of the caller's agency.
    /// </summary>
    public async Task Handle(TakeOverProtectionOrderLockCommand request, CancellationToken cancellationToken)
    {
        var order = await ProtectionOrderRules.FindAsync(_db, request.ProtectionOrderId, cancellationToken);
        var grant = await LockTakeover.EnsureAllowedAsync(
            order, new LockTakeoverServices(_db, _tenant, _modification, _user, _users), request.ExpectedHolderUserId, cancellationToken);
        order.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);
        await LockTakeover.SaveAsync(_db, cancellationToken);
    }
}
