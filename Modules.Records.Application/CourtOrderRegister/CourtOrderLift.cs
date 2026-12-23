using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Asks for the lift of a carried-out order of nondisclosure (roadmap 1.20 PR 6b, D20): a later order vacates it. Nothing changes until a second
/// person confirms it (<see cref="ConfirmCourtOrderLiftCommand"/>). Asked again while one waits, it takes that one's place.
/// </summary>
/// <param name="Authority">The later order, as the agency cites it. It names nobody.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record LiftCourtOrderCommand(
    Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Authority) : IRequest;

/// <summary>Takes back a lift that waits for its confirmation.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CancelCourtOrderLiftCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>
/// A second person confirms the lift they were shown (D20, D32), and the order's records are open to the public's outputs again, but for one that
/// another order still restricts. <paramref name="Version"/> is the order's version on the page that showed the lift: one asked for again since, by
/// somebody else or under another authority, is refused and not confirmed unseen.
/// </summary>
[RequiresPermission(Permissions.CourtOrderConfirm)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderLiftCommand(Guid Id, Guid Version) : IRequest;

/// <summary>What asks for the orders whose marks count.</summary>
public static class CourtOrderLifts
{
    /// <summary>
    /// Without the orders that were lifted (D20). Everything that asks what an order of nondisclosure keeps from the public asks through this: a
    /// lifted one keeps nothing. What reads the orders' lines for other reasons as well asks <see cref="CourtOrder.Lift"/> itself
    /// (<c>ArrestForBookingReader</c>).
    /// </summary>
    public static IQueryable<CourtOrder> WhereNotLifted(this IQueryable<CourtOrder> orders) =>
        orders.Where(o => o.Lift == null || o.Lift.ConfirmedAtUtc == null);

    /// <summary>
    /// The order, for somebody who may open every record on it: whoever asks for a lift, or confirms one, opens those records to the public (D20).
    /// What was set aside from the order is not touched by its lift, and is not asked about.
    /// </summary>
    internal static async Task<CourtOrder> FindAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid id, string what, CancellationToken cancellationToken)
    {
        if (currentUser.IsDemoUser)
            throw new DomainException(CourtOrderRules.DemoCode, "A court order cannot be lifted in the demo: every visitor shares its records.");
        var order = await CourtOrderRules.FindAsync(db, id, cancellationToken);
        if ((await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken)).Count != order.ScopeLines.Count)
            throw new DomainException("court-order.scope.unreadable", $"This order's scope holds a record you cannot open, so you cannot {what}.");
        return order;
    }
}

public sealed class LiftCourtOrderValidator : AbstractValidator<LiftCourtOrderCommand>
{
    public LiftCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Authority).NotEmpty().MaximumLength(CourtOrders.LiftAuthorityMaxLength);
    }
}

public sealed class CancelCourtOrderLiftValidator : AbstractValidator<CancelCourtOrderLiftCommand>
{
    public CancelCourtOrderLiftValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class ConfirmCourtOrderLiftValidator : AbstractValidator<ConfirmCourtOrderLiftCommand>
{
    public ConfirmCourtOrderLiftValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class LiftCourtOrderHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<LiftCourtOrderCommand>
{
    public async Task Handle(LiftCourtOrderCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderLifts.FindAsync(db, currentUser, request.Id, "ask for its lift", cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.AskLift(request.Authority, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CancelCourtOrderLiftHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<CancelCourtOrderLiftCommand>
{
    public async Task Handle(CancelCourtOrderLiftCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.CancelLift();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ConfirmCourtOrderLiftHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<ConfirmCourtOrderLiftCommand>
{
    public async Task Handle(ConfirmCourtOrderLiftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderLifts.FindAsync(db, currentUser, request.Id, "confirm its lift", cancellationToken);
        order.EnsureVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        order.EnsureLiftCanBeConfirmed(tenant.GetUserId(), settings.RequiresAnotherUser);

        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        // Another order can keep one of the records under a mark that the caller knows nothing of: read whoever asks.
        using var system = SystemAccess.Begin();
        order.ConfirmLift(tenant.GetUserId(), settings.RequiresAnotherUser, await marking.TakeOffAsync(cancellationToken), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }
}
