using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Switches off every active item of the retired <c>OrganizationType</c> and <c>OrganizationInvolvementRole</c> lists
/// (roadmap 1.13, D4, A1, A2), in every agency, relabelled or not: no record reads either, and a "Gang" organization type in
/// every agency's picklists was a designation waiting for a screen. Items are switched off, never deleted.
/// <para>
/// Each item is switched off as the Picklists page switches one off (<see cref="PicklistItem.Deactivate"/>), so the
/// application writes the item's change row (by the system, in the item's agency and jurisdiction), which the row MAC
/// interceptor MACs. Not SQL in a migration: a row a migration inserts has no MAC and is reported as a break (the runbook's
/// migration rule 7, the owner's answer on #620).
/// </para>
/// <para>
/// At every start, with no done mark, unlike <see cref="OneTimeDataStep"/> (A2): it writes only where it finds an item on,
/// so an item an older image's Picklists page switched back on during a rollback goes off again at the next start, with its
/// change row, and a start that finds none writes nothing. One transaction; best effort: a failure is logged, startup
/// continues, nothing of the step is kept, and the next start tries again. Nothing reads the lists, so an item left on
/// meanwhile changes no record. No schema change, so the previous image runs on the result.
/// </para>
/// </summary>
public static class RetiredOrganizationPicklists
{
    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        try
        {
            using var system = SystemAccess.Begin();
            await using var scope = services.CreateAsyncScope();
            var switchedOff = await SwitchOffAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<ITenantProvider>(),
                cancellationToken);
            if (switchedOff.Count > 0)
                logger.LogWarning(
                    "Switched off {Count} items of the retired organization picklists (roadmap 1.13), in agencies {Agencies}.",
                    switchedOff.Count, string.Join(", ", switchedOff.Select(i => i.AgencyId).Distinct()));
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Switching off the items of the retired organization picklists failed. Continuing startup; nothing of it was kept, " +
                "and the next start tries again. Nothing reads those lists, so no record changes meanwhile.");
        }
    }

    /// <summary>
    /// Switches off each active item of <see cref="PicklistTypes.Retired.SwitchedOff"/> in one transaction, and returns them.
    /// <paramref name="tenant"/> is the context's tenant provider: each jurisdiction's items are saved under it, so their
    /// change rows go to that jurisdiction.
    /// </summary>
    internal static async Task<IReadOnlyList<PicklistItem>> SwitchOffAsync(
        AppDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var types = PicklistTypes.Retired.SwitchedOff.ToList();
        // Past every filter: no user is signed in, and the step covers every jurisdiction and agency.
        var active = await db.PicklistItems.IgnoreQueryFilters()
            .Where(i => types.Contains(i.PicklistType) && i.IsActive)
            .OrderBy(i => i.JurisdictionId).ThenBy(i => i.AgencyId).ThenBy(i => i.PicklistType).ThenBy(i => i.SortOrder)
            .ToListAsync(cancellationToken);
        if (active.Count == 0)
            return [];

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var jurisdiction in active.GroupBy(i => i.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var item in jurisdiction)
                item.Deactivate();
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return active;
    }
}
