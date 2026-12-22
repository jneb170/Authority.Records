using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Takes away, once, the agency rows held under the seven settings that were the region's alone until roadmap 3.11 PR 5: the
/// four shortcuts, name auto-linking and the two close rules. No page, command or import has written one since 1.26, and
/// nothing read them, so such a row is older or was put in by hand. PR 5 lets an agency hold its own value of most of them;
/// without this step an old row would come into use with nobody having chosen it.
/// <para>
/// Each is reset as the settings page resets one: soft-deleted, with its change row, by the system, in the agency's own log.
/// Once (<see cref="CompletedDataStep"/>, through <see cref="OneTimeDataStep"/>), so a value an agency sets from now on stays.
/// Like the region's copy (<see cref="RegionSettingsCopy"/>) a failure stops the start: a close rule that switched itself on,
/// or off, is worse than an upgrade that does not start. No schema change, and the previous image never read these rows.
/// </para>
/// </summary>
public static class StrayRegionSettingRows
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "3.11/stray-region-setting-rows";

    /// <summary>The settings an agency could not set before PR 5. A fixed list: what the step cleans is history, not the catalog's to change.</summary>
    internal static readonly IReadOnlyList<string> Keys =
    [
        ConfigurationKeys.HotkeyNew,
        ConfigurationKeys.HotkeyModify,
        ConfigurationKeys.HotkeySave,
        ConfigurationKeys.HotkeyRelease,
        ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier,
        ConfigurationKeys.MustCloseAllArrests,
        ConfigurationKeys.MustCloseAllCitations,
    ];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default) =>
        OneTimeDataStep.RunAsync(
            services, logger, StepKey, "Taking away agencies' unused rows of the region's settings (roadmap 3.11)",
            async (db, tenant, token) =>
            {
                foreach (var row in await RemoveAsync(db, tenant, token))
                    logger.LogWarning(
                        "Agency {AgencyId} held a row under {Key} that was never in use; it was reset (roadmap 3.11 PR 5).", row.AgencyId, row.Key);
                return [];
            },
            cancellationToken,
            required: true);

    /// <summary>
    /// Resets the rows and returns them. Each jurisdiction's are saved under it through <paramref name="tenant"/>, so their
    /// change rows go to that jurisdiction. The caller holds the transaction.
    /// </summary>
    internal static async Task<IReadOnlyList<AgencyConfiguration>> RemoveAsync(
        AppDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        // Past every filter: no user is signed in, and the step covers every jurisdiction.
        var rows = await db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => !c.IsDeleted && Keys.Contains(c.Key))
            .OrderBy(c => c.JurisdictionId).ThenBy(c => c.AgencyId).ThenBy(c => c.Key)
            .ToListAsync(cancellationToken);
        foreach (var jurisdiction in rows.GroupBy(r => r.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var row in jurisdiction)
                row.SoftDelete(Guid.Empty);
            await db.SaveChangesAsync(cancellationToken);
        }
        return rows;
    }
}
