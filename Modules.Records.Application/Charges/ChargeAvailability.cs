using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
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

        var date = DateOnly.FromDateTime(occurred);
        var firstListDate = charges.Any(c => c.DpsListVersion is not null)
            ? await ChargeEffectivePeriods.FirstListDateAsync(db, incident.AgencyId, cancellationToken)
            : null;
        if (charges.FirstOrDefault(c => !ChargeEffectivePeriods.IsEffectiveOn(c.EffectiveFrom, c.EffectiveTo,
                ChargeEffectivePeriods.StartKnown(c.DpsListVersion, c.EffectiveFrom, firstListDate), date)) is { } outside)
        {
            throw new DomainException("charge.not-in-effect",
                $"\"{outside.OffenseName}\" was in effect {Period(outside)}, not on {date:yyyy-MM-dd}, the date of the incident. "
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
