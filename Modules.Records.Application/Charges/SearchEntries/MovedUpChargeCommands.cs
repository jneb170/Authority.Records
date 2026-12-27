using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.SearchEntries;

/// <summary>
/// Moves a charge up the agency's pickers, after the charges it uses most and before the starting order (post-MVP item 11).
/// It goes to the end of the charges already moved up. The charge is kept by its state code, or its statute and name, so it
/// stays moved up when a new state list replaces its row.
/// </summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.Charge, SubjectKey = nameof(ChargeId))]
public sealed record MoveChargeUpCommand(Guid ChargeId) : IRequest<Guid>;

/// <summary>Puts the charges the agency moved up in a new order: every one of them, first place first.</summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record OrderMovedUpChargesCommand(IReadOnlyList<Guid> EntryIds) : IRequest, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.ChargeSearchEntry, EntryIds);
}

public sealed class MoveChargeUpCommandValidator : AbstractValidator<MoveChargeUpCommand>
{
    public MoveChargeUpCommandValidator() => RuleFor(c => c.ChargeId).NotEmpty();
}

public sealed class OrderMovedUpChargesCommandValidator : AbstractValidator<OrderMovedUpChargesCommand>
{
    public OrderMovedUpChargesCommandValidator()
    {
        RuleFor(c => c.EntryIds)
            .NotNull()
            .Must(ids => ids is not null && ids.Count <= ChargeSearchEntry.MaxMovedUp && ids.Distinct().Count() == ids.Count && !ids.Contains(Guid.Empty))
            .WithMessage($"Name each charge moved up once, at most {ChargeSearchEntry.MaxMovedUp}.");
    }
}

public sealed class MoveChargeUpHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    : IRequestHandler<MoveChargeUpCommand, Guid>
{
    public async Task<Guid> Handle(MoveChargeUpCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        // What a picker would offer: the agency's own catalog, its state's law, switched on.
        var charge = await db.Charges.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.ChargeId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(ChargeAvailability.NotFoundMessage);
        await ChargeAvailability.EnsureOfferedAsync(db, agencyId, [charge], cancellationToken);
        if (!charge.IsActive)
            throw new InvalidOperationException("This charge is switched off, so no picker offers it. Switch it on first.");

        var key = ChargeKey.Of(charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName);
        var movedUp = await db.ChargeSearchEntries
            .Where(e => e.AgencyId == agencyId && e.Kind == ChargeSearchEntryKind.MovedUp)
            .Select(e => new { e.Key, e.Place })
            .ToListAsync(cancellationToken);
        var alreadyThere = $"\"{charge.OffenseName}\" is already moved up.";
        if (movedUp.Any(e => e.Key == key))
            throw new InvalidOperationException(alreadyThere);
        if (movedUp.Count >= ChargeSearchEntry.MaxMovedUp)
            throw new InvalidOperationException($"An agency moves up at most {ChargeSearchEntry.MaxMovedUp} charges. Take one off first.");

        var entry = ChargeSearchEntry.MovedUp(
            jurisdictionId, agencyId, charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName,
            movedUp.Count == 0 ? 1 : movedUp.Max(e => e.Place) + 1, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        db.ChargeSearchEntries.Add(entry);
        db.AuditLogReadModels.Add(new ChargeSearchChangeRows(tenant, tokenizer).Added(entry));
        await ChargeSearchSaves.SaveNewAsync(db, entry, alreadyThere, cancellationToken);
        return entry.Id;
    }
}

public sealed class OrderMovedUpChargesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    : IRequestHandler<OrderMovedUpChargesCommand>
{
    public async Task Handle(OrderMovedUpChargesCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var movedUp = await db.ChargeSearchEntries
            .Where(e => e.AgencyId == agencyId && e.Kind == ChargeSearchEntryKind.MovedUp)
            .ToListAsync(cancellationToken);
        // Every one, once: a list somebody else changed meanwhile is refused, not half applied.
        if (movedUp.Count != request.EntryIds.Count || movedUp.Any(e => !request.EntryIds.Contains(e.Id)))
            throw new InvalidOperationException("The charges moved up have changed. Load the list again and order it then.");

        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var byId = movedUp.ToDictionary(e => e.Id);
        var inOrder = request.EntryIds.Select(id => byId[id]).ToList();
        if (inOrder.Where((e, i) => e.Place != i + 1).Any())
        {
            for (var i = 0; i < inOrder.Count; i++)
                inOrder[i].MoveTo(i + 1, now);
            db.AuditLogReadModels.Add(new ChargeSearchChangeRows(tenant, tokenizer).Ordered(inOrder));
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
