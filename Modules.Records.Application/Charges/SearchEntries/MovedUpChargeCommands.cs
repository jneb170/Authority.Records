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
        // Twice the limit, not the limit: two people who move up the last one at the same moment leave one over, and that list
        // must still be ordered. The handler takes only the list as it stands.
        RuleFor(c => c.EntryIds)
            .NotNull()
            .Must(ids => ids is not null && ids.Count <= 2 * ChargeSearchEntry.MaxMovedUp && ids.Distinct().Count() == ids.Count && !ids.Contains(Guid.Empty))
            .WithMessage("Name each charge moved up once.");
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

/// <summary>
/// A line is kept by its charge's code, or its statute and name, so a change of an agency's own row would leave it naming no
/// charge: the line goes with the row, in the save that changes it.
/// </summary>
internal static class MovedUpCharges
{
    /// <param name="previousKey">The row's <see cref="ChargeKey"/> before it changed.</param>
    /// <param name="charge">The row as changed, not yet saved.</param>
    public static async Task FollowAsync(
        IApplicationDbContext db, string previousKey, Charge charge, ChargeSearchChangeRows rows, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var key = ChargeKey.Of(charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName);
        if (key == previousKey)
            return;
        var lines = await db.ChargeSearchEntries
            .Where(e => e.AgencyId == charge.AgencyId && e.Kind == ChargeSearchEntryKind.MovedUp && (e.Key == previousKey || e.Key == key))
            .ToListAsync(cancellationToken);
        // Where the charge it became is moved up already, the older line stays as it is, for the page to show.
        if (lines is not [var line] || line.Key != previousKey)
            return;
        // Another row may still be the charge the line names (the same name and statute under another NIBRS code).
        var namesakes = await db.Charges.AsNoTracking()
            .Where(c => c.JurisdictionId == charge.JurisdictionId && c.AgencyId == charge.AgencyId && c.State == charge.State && c.Id != charge.Id
                        && c.IsActive && c.EffectiveTo == null
                        && (c.OffenseName == line.OffenseName || (line.StateCode != null && c.DpsOffenseCode == line.StateCode)))
            .Select(c => new { c.DpsOffenseCode, c.StatuteCode, c.StatuteCitation, c.OffenseName })
            .ToListAsync(cancellationToken);
        if (namesakes.Any(c => ChargeKey.Of(c.DpsOffenseCode, c.StatuteCode, c.StatuteCitation, c.OffenseName) == previousKey))
            return;
        var previousName = line.OffenseName;
        line.Follow(charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName, nowUtc);
        db.AuditLogReadModels.Add(rows.Followed(line, previousName));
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
