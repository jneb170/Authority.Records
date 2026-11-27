using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges;

/// <summary>
/// An agency links only charges that follow its own state's law (<see cref="Charge.IsOfferedIn"/>). Rows of
/// another state stay in the catalog after the agency changes <see cref="ConfigurationKeys.AgencyState"/>, for the
/// records already linked to them, but are not offered for new links. Pickers hide them
/// (<c>SearchChargesQuery.IncludeOtherStates</c>); the link handlers check here so the rule holds without the UI.
/// </summary>
internal static class ChargeAvailability
{
    public static async Task EnsureOfferedAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Charge> charges, CancellationToken cancellationToken)
    {
        if (charges.Count == 0)
            return;

        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        if (charges.FirstOrDefault(c => !c.IsOfferedIn(state)) is { } other)
            throw new InvalidOperationException(
                $"\"{other.OffenseName}\" follows {UsStates.NameOf(other.State)} law, and this agency's state is {state.Name} " +
                $"(setting {ConfigurationKeys.AgencyState}). Choose a {state.Name} charge.");
    }

    /// <summary>
    /// The charges a new record is created with (1.25 PR 8: an arrest's create) are held to what the charge picker
    /// offers (<see cref="Queries.SearchCharges.SearchChargesHandler"/>): the agency's own catalog in its jurisdiction
    /// (D32), active, following the agency's state (<see cref="EnsureOfferedAsync"/>), and in effect on the offense
    /// date. A charge from another catalog is "not found", as the picker would never have shown it.
    /// </summary>
    public static async Task EnsureLinkableToNewRecordAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyCollection<Guid> chargeIds, DateOnly offenseDate,
        CancellationToken cancellationToken)
    {
        if (chargeIds.Count == 0)
            return;

        var catalog = db.Charges.AsNoTracking().Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId);
        var charges = await catalog.Where(c => chargeIds.Contains(c.Id)).ToListAsync(cancellationToken);
        if (charges.Count != chargeIds.Count)
            throw new InvalidOperationException("One or more charges were not found.");
        if (charges.Any(c => !c.IsActive))
            throw new InvalidOperationException("Only active charges can be linked.");
        await EnsureOfferedAsync(db, agencyId, charges, cancellationToken);
        await EnsureInEffectAsync(db, jurisdictionId, agencyId, charges, offenseDate, cancellationToken);
    }

    /// <summary>
    /// Each newly linked charge was in effect on the offense date (<see cref="Charge.IsEffectiveOn"/>), read as the charge
    /// picker reads it (<see cref="EffectiveDateAsync"/>): a DPS row closed before the offense, or opened after it, is
    /// not the law that applied. A charge already linked is not checked again.
    /// </summary>
    public static async Task EnsureInEffectAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyCollection<Charge> charges, DateOnly offenseDate,
        CancellationToken cancellationToken)
    {
        if (charges.Count == 0)
            return;

        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State.Code;
        var catalog = db.Charges.AsNoTracking().Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.State == state);
        var on = await EffectiveDateAsync(catalog, offenseDate, cancellationToken);
        if (charges.FirstOrDefault(c => !c.IsEffectiveOn(on)) is { } outOfEffect)
            throw new InvalidOperationException(
                $"\"{outOfEffect.OffenseName}\" was not in effect on {offenseDate:yyyy-MM-dd}, the date of the offense. Choose the charge in effect that day.");
    }

    /// <summary>
    /// The date a charge must be in effect on to be offered for an offense on <paramref name="offenseDate"/>: that
    /// date, or for an offense older than every DPS list loaded the oldest list's start, since there is nothing better
    /// than that list. <paramref name="catalog"/> is the agency's catalog as the picker reads it.
    /// </summary>
    public static async Task<DateOnly> EffectiveDateAsync(IQueryable<Charge> catalog, DateOnly offenseDate, CancellationToken cancellationToken)
    {
        var oldest = await catalog
            .Where(c => c.EffectiveFrom != null)
            .MinAsync(c => c.EffectiveFrom, cancellationToken);
        return oldest is { } o && offenseDate < o ? o : offenseDate;
    }
}
