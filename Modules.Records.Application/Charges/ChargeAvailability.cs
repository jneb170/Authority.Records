using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;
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
}
