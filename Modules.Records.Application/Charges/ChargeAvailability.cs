using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges;

/// <summary>
/// An agency links only charges of its own catalog (<see cref="Charge.AgencyId"/>; roadmap 1.3, D32) that follow its
/// own state's law (<see cref="Charge.IsOfferedIn"/>). Charges are each agency's own list, imported or curated by it,
/// not state-wide reference data, so another agency's row of the same state is refused as if it did not exist. Rows of
/// another state stay in the catalog after the agency changes <see cref="ConfigurationKeys.AgencyState"/>, for the
/// records already linked to them, but are not offered for new links. Pickers hide both
/// (<c>SearchChargesQuery</c> lists the agency's own, <c>IncludeOtherStates</c>); every handler that links a charge
/// (incident, arrest and citation charges, and filings) checks here so the rule holds without the UI.
/// </summary>
internal static class ChargeAvailability
{
    /// <summary>The refusal for a charge of another agency's catalog: the same as for an id that does not exist.</summary>
    public const string NotFoundMessage = "Charge not found.";

    public static async Task EnsureOfferedAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Charge> charges, CancellationToken cancellationToken)
    {
        if (charges.Count == 0)
            return;

        // Another agency's catalog: not found, like a charge id that does not exist (D32). Checked before the state, so
        // the refusal says nothing of the other agency's row.
        if (charges.Any(c => c.AgencyId != agencyId))
            throw new InvalidOperationException(NotFoundMessage);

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
        string record, CancellationToken cancellationToken)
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
        await EnsureInEffectAsync(db, agencyId, charges, offenseDate, record, cancellationToken);
    }

    /// <summary>
    /// A charge newly linked to an incident must be in effect on the incident's agency-local
    /// occurrence date (roadmap 1.2, specification section 2A): an offense cannot be recorded under a
    /// statute not yet in force, or already repealed, on the day it happened, as far as the catalog
    /// knows (<see cref="ChargeEffectivePeriods"/>). An incident with no
    /// occurrence date yet takes any charge. Charges already linked keep their link (#221); the NIBRS
    /// view warns about them instead (RMS-008).
    /// </summary>
    public static async Task EnsureInEffectAsync(
        IApplicationDbContext db, Incident incident, IReadOnlyCollection<Charge> charges, CancellationToken cancellationToken)
    {
        if (charges.Count == 0 || await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken) is not { } occurred)
            return;

        await EnsureInEffectAsync(db, incident.AgencyId, charges, DateOnly.FromDateTime(occurred), "incident", cancellationToken);
    }

    /// <summary>
    /// A charge newly linked to a record is in effect on <paramref name="date"/>, the date of the offense it records
    /// (an incident's occurrence, an arrest's date: 1.25 PR 8), by the same rule (<see cref="ChargeEffectivePeriods"/>).
    /// <paramref name="record"/> names the record in the refusal.
    /// </summary>
    public static async Task EnsureInEffectAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Charge> charges, DateOnly date, string record,
        CancellationToken cancellationToken)
    {
        if (charges.Count == 0)
            return;

        var firstListDate = charges.Any(c => c.DpsListVersion is not null)
            ? await ChargeEffectivePeriods.FirstListDateAsync(db, agencyId, cancellationToken)
            : null;
        if (charges.FirstOrDefault(c => !ChargeEffectivePeriods.IsEffectiveOn(c, firstListDate, date)) is { } outside)
        {
            throw new DomainException("charge.not-in-effect",
                $"\"{outside.OffenseName}\" was in effect {Period(outside)}, not on {date:yyyy-MM-dd}, the date of the {record}. "
                + "Choose the charge in effect on that date.");
        }
    }

    /// <summary>"from 2023-09-01", "until 2023-08-31" or "from 2019-09-01 to 2023-08-31".</summary>
    public static string Period(Charge charge) => (charge.EffectiveFrom, charge.EffectiveTo) switch
    {
        ({ } from, { } to) => $"from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}",
        ({ } from, null) => $"from {from:yyyy-MM-dd}",
        (null, { } to) => $"until {to:yyyy-MM-dd}",
        _ => "always",
    };
}
