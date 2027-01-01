using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Types in, from the court's paper, the details of an order that the check after a restored backup wrote again (roadmap 1.20 PR 6b and PR 10e): the carried-out journal
/// has its number, its kind and its records alone. Done once (<see cref="CourtOrder.LacksDetails"/>).
/// </summary>
/// <param name="Version">The order as the caller was shown it: what is entered here cannot be corrected, as no detail of an order that is carried out can.</param>
/// <param name="SubjectName">
/// Somebody whom the caller is shown on one of the order's records now (<see cref="CourtOrderPeopleOut.LinesWithAsync"/>). A later order can have taken the person out of them
/// with nothing here to say that it was them, and then the register may not name them again. The refusal gives no reason.
/// </param>
/// <remarks>
/// Only for whoever may open every record of the order (<see cref="CourtOrderDetailsAgain.MayEnterAsync"/>). To anybody else it is not there: with one line kept from them
/// they could type names until one is taken, and learn who is on that record.
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record EnterCourtOrderDetailsCommand(
    Guid Id,
    Guid Version,
    [property: AuditRedact(AuditMask.Omit)] string? Court,
    [property: AuditRedact(AuditMask.Omit)] string? CauseNumber,
    [property: AuditRedact(AuditMask.Omit)] string? County,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SignedOn,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? FinalOn,
    [property: AuditRedact(AuditMask.Omit)] string SubjectName,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? SubjectDateOfBirth,
    DateOnly ReceivedOn,
    string ReceivedFrom,
    string ReceivedBy,
    [property: AuditRedact(AuditMask.Omit)] string? Authority = null) : IRequest;

public sealed class EnterCourtOrderDetailsValidator : AbstractValidator<EnterCourtOrderDetailsCommand>
{
    public EnterCourtOrderDetailsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
        CourtOrderValidation.Details(this, x => x.Court, x => x.CauseNumber, x => x.County, x => x.SubjectName, x => x.Authority);
        RuleFor(x => x.ReceivedOn).NotEmpty();
        CourtOrderValidation.Receipt(this, x => x.ReceivedFrom, x => x.ReceivedBy);
    }
}

internal static class CourtOrderDetailsAgain
{
    /// <summary>
    /// Whether the caller may type in the details of this order: they may be asked whether its person is on a record (<see cref="CourtOrderPeopleOut.MayBeAskedAsync"/>), a
    /// sealing order is a custodian's, and no line of it is kept from them.
    /// </summary>
    public static async Task<bool> MayEnterAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, CancellationToken cancellationToken) =>
        await CourtOrderPeopleOut.MayBeAskedAsync(db, user, access, cancellationToken)
        && MayEnter(access, order, await CourtOrderRules.ReadableLinesAsync(db, user, access, order, cancellationToken));

    /// <summary>The same for a caller who may be asked, by the lines they read.</summary>
    public static bool MayEnter(RecordAccess access, CourtOrder order, IReadOnlySet<Guid> readable) =>
        CourtOrderPeopleOut.IsAskedOf(access, order) && order.ScopeLines.All(l => readable.Contains(l.Id));

    /// <summary>The orders whose details this caller may type in (<see cref="CourtOrder.LacksDetails"/>).</summary>
    public static async Task<IReadOnlyList<Guid>> ToEnterAsync(IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken)
    {
        if (!await CourtOrderPeopleOut.MayBeAskedAsync(db, user, access, cancellationToken))
            return [];
        var orders = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .Where(o => o.CarriedOutAtUtc != null && o.SubjectName == string.Empty && o.Court == null && !o.IsReduced && o.PersonForgottenAtUtc == null).ToListAsync(cancellationToken);
        var entered = new List<Guid>();
        foreach (var order in orders.Where(o => o.LacksDetails))
            if (MayEnter(access, order, await CourtOrderRules.ReadableLinesAsync(db, user, access, order, cancellationToken)))
                entered.Add(order.Id);
        return entered;
    }
}

public sealed class EnterCourtOrderDetailsHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<EnterCourtOrderDetailsCommand>
{
    public async Task Handle(EnterCourtOrderDetailsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        if (!await CourtOrderDetailsAgain.MayEnterAsync(db, currentUser, db.Access, order, cancellationToken))
            throw new InvalidOperationException(CourtOrderRules.NotFound);
        order.EnsureVersion(request.Version);
        order.EnsureLacksDetails();

        // No order takes a person out of a record between the look at who is on this order's records and the save: nothing would tell this order of it.
        using var noCarryOut = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "An order is being carried out, or the read models are being rebuilt. Nothing was entered. Try again when that is done.");
        var on = await CourtOrderPeopleOut.LinesWithAsync(db, db.Access, order, request.SubjectName, request.SubjectDateOfBirth, cancellationToken);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        order.EnterDetails(
            CourtOrderRules.Details(request.Court, request.CauseNumber, request.County, request.SignedOn, request.FinalOn,
                request.SubjectName, request.SubjectDateOfBirth, request.Authority, returnOnly: false),
            new CourtOrderReceipt(request.ReceivedOn, request.ReceivedFrom, request.ReceivedBy), on, settings.TargetDays,
            CourtOrderRules.Today(zones, agencyId, now), CourtOrderRules.Today(zones, agencyId, order.CarriedOutAtUtc!.Value));
        // A line of whose record the person could not be found is left for somebody to say, which the journal has to know (PR 10c).
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), now, cancellationToken);
    }
}
