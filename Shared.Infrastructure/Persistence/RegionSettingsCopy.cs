using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Copies seven of the region's values, once, from their old columns of <c>JurisdictionConfigurations</c> to rows of
/// <c>JurisdictionSettings</c> (roadmap 3.11 PR 4a, D12 and D14): the four shortcuts, name auto-linking and the two close
/// rules that are read. The Maps key stays a column (D13), and <c>MustCloseArrestsBeforeIncidentClose</c>, which nothing
/// reads, is not moved.
/// <para>
/// The columns are no longer in the model (PR 4b-1), so they are read by SQL, for an installation that comes here from a
/// version before PR 4a. PR 4b-2, which drops them, takes this step away. A database that version built has neither the
/// columns nor this step's mark, and this version still has to start on it if it is put back, so there it copies nothing.
/// </para>
/// <para>
/// A row is written only for a value that differs from the product's default (D36), so a region that chose nothing has no
/// row. A shortcut is copied exactly as stored, rules or no rules, because it is the one its officers press today. The
/// columns are not touched.
/// </para>
/// <para>
/// Unlike the other one-time steps, a failure stops the start (<see cref="OneTimeDataStep"/>, <c>required</c>). Every reader
/// has moved to the rows, so starting without them would switch a region's close rules and name linking off with nobody told.
/// A deploy then rolls back by itself, and nothing of the step is kept. What it cannot see is a change made after it ran on an
/// image from before PR 4a: that change is in the column alone, and is made again on its page. It takes such an image on a
/// database the step has marked: one put back by hand, a restore that failed, or <c>deploy.sh rollback</c> after the
/// same release was deployed twice (its snapshot is then from after the copy). Any other rollback restores a database from
/// before the copy, and the copy runs again with the next deploy.
/// </para>
/// <para>No change row: nothing changes for anyone, and the changes themselves were recorded when they were made.</para>
/// </summary>
public static class RegionSettingsCopy
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "3.11/region-settings-copy";

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default) =>
        OneTimeDataStep.RunAsync(
            services, logger, StepKey, "Copying each region's settings to their own table (roadmap 3.11)",
            async (db, _, token) =>
            {
                await CopyAsync(db, logger, token);
                return [];
            },
            cancellationToken,
            required: true);

    /// <summary>Adds the rows to the context; the caller saves.</summary>
    internal static async Task CopyAsync(AppDbContext db, ILogger logger, CancellationToken cancellationToken)
    {
        // The tests' SQLite is built from the model, which never gives it the columns.
        if (!db.Database.IsNpgsql() || !await db.Database.SqlQueryRaw<bool>(HasOldColumns).SingleAsync(cancellationToken))
            return;

        foreach (var config in await db.Database.SqlQueryRaw<OldColumns>(ReadOldColumns).ToListAsync(cancellationToken))
        {
            var values = Values(config);
            var rows = await RegionSettingRows.LoadAsync(db, config.JurisdictionId, values.Select(v => v.Key).ToList(), cancellationToken);
            foreach (var (key, value) in values)
            {
                if (value?.Length > ConfigurationKeys.MaxValueLength)
                {
                    // The columns had no limit. Nothing this long is a key combination, so nobody's shortcut is lost, and it
                    // must not keep the application from starting.
                    logger.LogWarning(
                        "{Key} of jurisdiction {JurisdictionId} is {Length} characters long, so it was not copied: the default applies.",
                        key, config.JurisdictionId, value.Length);
                    continue;
                }
                rows.Set(key, value, locked: false, Guid.Empty);
            }
        }
    }

    // Each column had the name its setting's key has.

    /// <summary>Whether any of the columns is there. PR 4b-2 drops them together; one alone missing must fail, not be passed over.</summary>
    private const string HasOldColumns =
        $"""
        SELECT EXISTS (
            SELECT 1 FROM pg_catalog.pg_attribute
            WHERE attrelid = '"JurisdictionConfigurations"'::regclass AND NOT attisdropped
              AND attname IN ('{ConfigurationKeys.HotkeyNew}', '{ConfigurationKeys.HotkeyModify}', '{ConfigurationKeys.HotkeySave}',
                              '{ConfigurationKeys.HotkeyRelease}', '{ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier}',
                              '{ConfigurationKeys.MustCloseAllArrests}', '{ConfigurationKeys.MustCloseAllCitations}')) AS "Value"
        """;

    private const string ReadOldColumns =
        $"""
        SELECT "JurisdictionId", "{ConfigurationKeys.HotkeyNew}", "{ConfigurationKeys.HotkeyModify}", "{ConfigurationKeys.HotkeySave}",
               "{ConfigurationKeys.HotkeyRelease}", "{ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier}",
               "{ConfigurationKeys.MustCloseAllArrests}", "{ConfigurationKeys.MustCloseAllCitations}"
        FROM "JurisdictionConfigurations"
        """;

    private sealed record OldColumns(
        Guid JurisdictionId, string? HotkeyNew, string? HotkeyModify, string? HotkeySave, string? HotkeyRelease,
        bool AutoLinkNamesOnDefinitiveIdentifier, bool MustCloseAllArrests, bool MustCloseAllCitations);

    private static IReadOnlyList<(string Key, string? Value)> Values(OldColumns config) =>
    [
        (ConfigurationKeys.HotkeyNew, config.HotkeyNew),
        (ConfigurationKeys.HotkeyModify, config.HotkeyModify),
        (ConfigurationKeys.HotkeySave, config.HotkeySave),
        (ConfigurationKeys.HotkeyRelease, config.HotkeyRelease),
        (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, OnOff(config.AutoLinkNamesOnDefinitiveIdentifier)),
        (ConfigurationKeys.MustCloseAllArrests, OnOff(config.MustCloseAllArrests)),
        (ConfigurationKeys.MustCloseAllCitations, OnOff(config.MustCloseAllCitations)),
    ];

    private static string OnOff(bool on) => on ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
}
