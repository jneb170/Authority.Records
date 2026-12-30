using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Asks for the lift of a carried-out order of nondisclosure (roadmap 1.20 PR 6b, D20), or of one that sealed (PR 7b-2, B11): a later order vacates it.
/// Nothing changes until a second person confirms it (<see cref="ConfirmCourtOrderLiftCommand"/>). Asked again while one waits, it takes that one's place.
/// An order that sealed is a custodian's of records alone once it is carried out (D21), so only a custodian asks for its lift, takes it back or confirms it:
/// two of them, or one where the agency lets the same person confirm.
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
/// another order still restricts. Under an order that sealed, its records are open again to whoever could open them before, but for one that another
/// order in force still seals; the names on them get back what the seal emptied, where nothing was entered since and no record still sealed names them;
/// and each shows again the description that no record still sealed gave (B11). <paramref name="Version"/> is the order's version on the page that showed the lift: one asked for again since, by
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
        RequireCustodianOfSeal(db.Access, order);
        if (!EveryLineIsRead(order, await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken)))
            throw new DomainException("court-order.scope.unreadable", $"This order's scope holds a record you cannot open, so you cannot {what}.");
        return order;
    }

    /// <summary>The caller reads every line the lift changes something for: not one whose record another order removed (B11 (4)), which holds nothing any more.</summary>
    internal static bool EveryLineIsRead(CourtOrder order, IReadOnlySet<Guid> readable) =>
        order.ScopeLines.All(l => l.IsEndedAsRemoved || readable.Contains(l.Id));

    /// <summary>
    /// An order that sealed is found only by a custodian of records once it is carried out (D21, <c>WhereVisibleTo</c>). Asked here as well, of the lift
    /// itself: to anybody else the order is not there, in the same words.
    /// </summary>
    internal static void RequireCustodianOfSeal(RecordAccess access, CourtOrder order)
    {
        if (order.Effect == CourtOrders.Seal && access.SealedRecordsHidden)
            throw new InvalidOperationException(CourtOrderRules.NotFound);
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
        CourtOrderLifts.RequireCustodianOfSeal(db.Access, order);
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
        if (order.Effect == CourtOrders.Seal)
        {
            await UnsealAsync(order, settings.RequiresAnotherUser, cancellationToken);
            return;
        }

        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        // Another order can keep one of the records under a mark that the caller knows nothing of: read whoever asks.
        using var system = SystemAccess.Begin();
        order.ConfirmLift(tenant.GetUserId(), settings.RequiresAnotherUser, await marking.TakeOffAsync(cancellationToken), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The lift of an order that sealed (PR 7b-2, B11). The seal comes off through the context, so that what stands beside each record (its report's counts,
    /// its case's clock and filing numbers, its photographs, the names only it held) is worked out again in the same save, with no read model rebuilt
    /// meanwhile (B15 h). That save writes no change row and no event of a record (B15 c): the order's own rows are the trail. The locks are left alone:
    /// the seal ended them.
    /// </summary>
    private async Task UnsealAsync(CourtOrder order, bool requiresAnotherUser, CancellationToken cancellationToken)
    {
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was lifted. Try again when that is done.");
        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        // Another order can seal one of the records, in another agency's hands a name: read whoever asks.
        using var system = SystemAccess.Begin();
        // A record that is gone since is passed over, so what stands in a line's way is not asked.
        await marking.HoldRecordsAsync(cancellationToken);
        var names = (await CourtOrderNameFieldReading.NamesAsync(db, order, cancellationToken))
            .Concat(order.ScopeLines.SelectMany(l => l.NameFields).Select(f => f.NameId)).Distinct().ToList();
        await marking.HoldNamesAsync(names, cancellationToken);
        var kept = await CourtOrderNameFieldReading.KeptAsync(db, order, cancellationToken);

        var done = await marking.LiftSealAsync(new CourtOrderUnsealWork(names, kept.PutBack), cancellationToken);
        foreach (var (other, lineId, field) in kept.TakenOver)
            other.KeepNameField(lineId, field.NameId, field.Field, field.Value);
        order.ConfirmLift(tenant.GetUserId(), requiresAnotherUser, done.JournalEntryId, DateTime.UtcNow);
        // B12: an order that lets somebody see these records has nothing sealed left to show, and closes with the lift.
        await CourtOrderInspections.CloseWhereSealLiftedAsync(db, order, tenant.GetUserId(), DateTime.UtcNow, cancellationToken);
        // The texts that were left as they were beside the seal (B8) are beside nothing now: the count goes with the seal.
        db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
        await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, done.Touched, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }
}
