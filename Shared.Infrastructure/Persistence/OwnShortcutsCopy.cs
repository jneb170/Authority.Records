using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Copies, once, the shortcuts people set for themselves from <c>UserHotkeyOverrides</c>, one row a person, agency and action,
/// to their rows of <c>UserSettings</c>, one a person and setting (roadmap 3.11 PR 9a, D25).
/// <para>
/// Where a person set different ones in two agencies, the one they changed last is kept: for an action, and for keys they gave
/// one action in one agency and another action in the other. A row <c>UserSettings</c> has already is newer than any of these and
/// stays. The old table is not touched, so an image put back by hand still reads it, as it was when this version was installed.
/// </para>
/// <para>
/// The table has left the model, so it is read by SQL. The release that drops it takes this step away; a database that release
/// built has neither the table nor this step's mark, and there it copies nothing. Best effort: without it people press
/// their agency's keys until the next start, which tries again, and that is no reason to keep an agency from its records.
/// </para>
/// <para>No change row: the choices were recorded when they were made, and nobody has made another.</para>
/// </summary>
public static class OwnShortcutsCopy
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "3.11/own-shortcuts-copy";

    private static readonly Dictionary<string, string> Settings = new(StringComparer.Ordinal)
    {
        [HotkeyActions.New] = ConfigurationKeys.HotkeyNew,
        [HotkeyActions.Modify] = ConfigurationKeys.HotkeyModify,
        [HotkeyActions.Save] = ConfigurationKeys.HotkeySave,
        [HotkeyActions.Release] = ConfigurationKeys.HotkeyRelease,
    };

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default) =>
        OneTimeDataStep.RunAsync(
            services, logger, StepKey, "Copying people's own keyboard shortcuts to their settings (roadmap 3.11)",
            async (db, _, token) =>
            {
                await CopyAsync(db, logger, token);
                return [];
            },
            cancellationToken);

    /// <summary>Adds the rows to the context; the caller saves.</summary>
    internal static async Task CopyAsync(AppDbContext db, ILogger logger, CancellationToken cancellationToken)
    {
        // The tests' SQLite is built from the model, which has no such table.
        if (!db.Database.IsNpgsql() || !await db.Database.SqlQueryRaw<bool>(HasOldTable).SingleAsync(cancellationToken))
            return;

        var keys = Settings.Values.ToList();
        var held = (await db.UserSettings.IgnoreQueryFilters().AsNoTracking().Where(s => keys.Contains(s.Key))
                .Select(s => new { s.JurisdictionId, s.UserId, s.Key }).ToListAsync(cancellationToken))
            .Select(s => (s.JurisdictionId, s.UserId, s.Key)).ToHashSet();

        var old = await db.Database.SqlQueryRaw<OldRow>(ReadOldTable).ToListAsync(cancellationToken);
        var (copied, people) = (0, 0);
        foreach (var person in old.Where(r => Settings.ContainsKey(r.Action)).GroupBy(r => (r.JurisdictionId, r.UserId)))
        {
            var kept = Kept(person);
            foreach (var row in kept.Where(r => !held.Contains((r.JurisdictionId, r.UserId, Settings[r.Action]))))
            {
                db.UserSettings.Add(new UserSetting(row.JurisdictionId, row.UserId, Settings[row.Action], row.Binding, row.UpdatedAtUtc));
                copied++;
            }
            if (person.Any(r => !kept.Any(k => k.Action == r.Action && HotkeyRules.Same(k.Binding, r.Binding))))
                people++;
        }
        if (copied > 0)
            logger.LogInformation(
                "Copied {Copied} shortcuts people set for themselves. {People} people had set different ones in two agencies: the last one set was kept.",
                copied, people);
    }

    /// <summary>One person's shortcuts, the last changed first: one an action, and no two with the same keys.</summary>
    private static List<OldRow> Kept(IEnumerable<OldRow> rows)
    {
        var kept = new List<OldRow>();
        foreach (var row in rows.OrderByDescending(r => r.UpdatedAtUtc).ThenBy(r => r.AgencyId).ThenBy(r => r.Action, StringComparer.Ordinal))
            if (kept.All(k => k.Action != row.Action && !HotkeyRules.Same(k.Binding, row.Binding)))
                kept.Add(row);
        return kept;
    }

    private const string HasOldTable = """SELECT to_regclass('"UserHotkeyOverrides"') IS NOT NULL AS "Value" """;

    private const string ReadOldTable =
        """SELECT "JurisdictionId", "AgencyId", "UserId", "Action", "Binding", "UpdatedAtUtc" FROM "UserHotkeyOverrides" """;

    private sealed record OldRow(Guid JurisdictionId, Guid AgencyId, Guid UserId, string Action, string Binding, DateTime UpdatedAtUtc);
}
