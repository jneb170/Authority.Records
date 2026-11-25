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
}
