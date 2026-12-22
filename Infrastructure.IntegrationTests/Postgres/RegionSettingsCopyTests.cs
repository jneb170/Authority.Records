using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Npgsql;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 3.11 PR 4a that copies seven of each region's values from their old columns to rows
/// of <c>JurisdictionSettings</c>: each value a region chose once and exactly as stored, none for one at the application's
/// default, the columns untouched, no change row since nothing changes for anyone. A second run, or a fresh database, adds
/// nothing; a failure stops the start and keeps nothing. On a real PostgreSQL its migrations built, since the columns are in
/// no model any more (PR 4b-1) and SQLite, built from the model, has none.
/// </summary>
public sealed class RegionSettingsCopyTests
{
    private static readonly Guid Chosen = Guid.NewGuid();
    private static readonly Guid Untouched = Guid.NewGuid();
    private static readonly Guid OneValue = Guid.NewGuid();

    [PostgresFact]
    public async Task Each_regions_chosen_values_are_copied_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        // One region chose all seven, two of its shortcuts being ones the rules would refuse today; one has a row of the
        // application's defaults, a shortcut typed the same as the default included; one switched name linking on.
        var chosen = new OldRow(Chosen, "Ctrl+N", "alt + m", "Ctrl+Shift+S", "F9", "maps-key-of-the-region", true, true, true);
        await SaveAsync(h, chosen, new OldRow(Untouched, HotkeyNew: "Alt+N"), new OldRow(OneValue, AutoLinkNamesOnDefinitiveIdentifier: true));
        var auditRows = await AuditRowsAsync(h);

        await RunStepAsync(h);

        var expected = new[]
        {
            (Chosen, ConfigurationKeys.HotkeyNew, "Ctrl+N"),
            (Chosen, ConfigurationKeys.HotkeyModify, "alt + m"),
            (Chosen, ConfigurationKeys.HotkeySave, "Ctrl+Shift+S"),
            (Chosen, ConfigurationKeys.HotkeyRelease, "F9"),
            (Chosen, ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"),
            (Chosen, ConfigurationKeys.MustCloseAllArrests, "On"),
            (Chosen, ConfigurationKeys.MustCloseAllCitations, "On"),
            (OneValue, ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"),
        };
        var rows = await RowsAsync(h);
        Assert.Equal(expected.Order(), rows.Select(r => (r.JurisdictionId, r.Key, r.Value)).Order());
        Assert.All(rows, r => Assert.Equal((false, false), (r.Locked, r.IsDeleted)));
        Assert.True(await DoneAsync(h));

        // The columns are as they were; the Maps key is a credential and is not copied.
        Assert.Equal(chosen, Assert.Single(await OldRowsAsync(h), r => r.JurisdictionId == Chosen));
        Assert.Equal(auditRows, await AuditRowsAsync(h));

        // A value the region takes away afterwards is not given back by the next start.
        await using (var db = h.RawRecords())
        {
            (await db.JurisdictionSettings.IgnoreQueryFilters().SingleAsync(s => s.JurisdictionId == OneValue)).SoftDelete(AuditIntegrityHarness.User);
            await db.SaveChangesAsync();
        }
        await RunStepAsync(h);
        rows = await RowsAsync(h);
        Assert.Equal(expected.Length, rows.Count);
        Assert.True(rows.Single(r => r.JurisdictionId == OneValue).IsDeleted);
    }

    [Fact]
    public async Task A_fresh_database_only_marks_the_step_done()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync();

        await RunStepAsync(h);

        Assert.Empty(await RowsAsync(h));
        Assert.True(await DoneAsync(h));
    }

    /// <summary>
    /// The columns had no length limit. Something too long for a setting is no key combination, so it is left behind, named in
    /// the log without its text, and the region's other values are copied.
    /// </summary>
    [PostgresFact]
    public async Task A_value_too_long_to_be_a_setting_is_left_behind_and_the_rest_copied()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveAsync(h, new OldRow(Chosen,
            HotkeyNew: new string('x', ConfigurationKeys.MaxValueLength + 1), HotkeySave: "Ctrl+Shift+S", HotkeyRelease: new string('y', ConfigurationKeys.MaxValueLength)));

        var logger = await RunStepAsync(h);

        Assert.Equal(
            [ConfigurationKeys.HotkeyRelease, ConfigurationKeys.HotkeySave],
            (await RowsAsync(h)).Select(r => r.Key).Order(StringComparer.Ordinal));
        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(ConfigurationKeys.HotkeyNew, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xxx", warning.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every reader has moved to the rows, so an application started without the copy would have a region's close rules and
    /// name linking off with nobody told: the start fails, which rolls a deploy back, and the next start tries again.
    /// </summary>
    [PostgresFact]
    public async Task A_failure_stops_the_start_and_keeps_nothing_and_the_next_start_copies()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveAsync(h, new OldRow(Chosen, MustCloseAllArrests: true));
        await using (var db = h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"JurisdictionSettings\" RENAME TO \"JurisdictionSettingsAway\"");

        var logger = new RecordingLogger();
        await Assert.ThrowsAnyAsync<Exception>(() => RegionSettingsCopy.RunAsync(h.Services, logger));

        Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical);
        Assert.False(await DoneAsync(h));
        await using (var db = h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"JurisdictionSettingsAway\" RENAME TO \"JurisdictionSettings\"");
        await RunStepAsync(h);
        Assert.Equal(ConfigurationKeys.MustCloseAllArrests, Assert.Single(await RowsAsync(h)).Key);
    }

    /// <summary>
    /// PR 4b-1: the previous version, which reads and writes every column, and this one, which knows only the Maps key, run on
    /// the same table, before and after a rollback. No stored value changes, and a row this version adds has what the previous
    /// one takes for "nothing chosen". Without the migration's defaults this version could not add one.
    /// </summary>
    [PostgresFact]
    public async Task The_previous_version_and_this_one_share_the_table()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts, to: BeforeRelease);
        var chosen = new OldRow(Chosen, "Ctrl+N", "alt + m", "Ctrl+Shift+S", "F9", "maps-key-of-the-region", true, true, true);
        await SaveAsync(h, chosen);
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => SetMapsKeyAsync(h, Untouched, "too-early"));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, Assert.IsType<PostgresException>(refused.InnerException).SqlState);

        await MigrateAsync(records);

        Assert.Equal(chosen, Assert.Single(await OldRowsAsync(h)));
        await SetMapsKeyAsync(h, Untouched, "maps-key-of-another");
        await SetMapsKeyAsync(h, Chosen, "a-new-key");
        await SaveAsync(h, new OldRow(OneValue, HotkeySave: "Alt+G", MustCloseAllArrests: true));
        Assert.Equal(
            new[]
            {
                chosen with { GoogleMapsApiKey = "a-new-key" },
                new OldRow(Untouched, GoogleMapsApiKey: "maps-key-of-another"),
                new OldRow(OneValue, HotkeySave: "Alt+G", MustCloseAllArrests: true),
            }.OrderBy(r => r.JurisdictionId),
            (await OldRowsAsync(h)).OrderBy(r => r.JurisdictionId));

        // Undone, the table is the previous version's again, with every row as it was.
        await MigrateAsync(records, BeforeRelease);
        Assert.Equal(3, (await OldRowsAsync(h)).Count);
        await Assert.ThrowsAsync<DbUpdateException>(() => SetMapsKeyAsync(h, Guid.NewGuid(), "too-early"));
    }

    /// <summary>
    /// What lets PR 4b-2 drop the eight columns with this version still running, or put back afterwards: it starts on a
    /// database without them, and reads and changes the Maps key there. (The version before it refuses to start.)
    /// </summary>
    [PostgresFact]
    public async Task This_version_runs_on_a_database_without_the_columns()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveAsync(h, new OldRow(Chosen, "Ctrl+N", GoogleMapsApiKey: "maps-key-of-the-region", MustCloseAllArrests: true));
        await RunStepAsync(h);

        await using (var db = h.RawRecords())
        {
            await DropOldColumnsAsync(db);
            await PostgresDatabaseStartup.RequireTheModelsTablesAsync(db, records.Name);
            Assert.Equal("maps-key-of-the-region", (await db.JurisdictionConfigurations.AsNoTracking().SingleAsync()).GoogleMapsApiKey);
        }
        await RunStepAsync(h);
        await SetMapsKeyAsync(h, Chosen, "a-new-key");
        await SetMapsKeyAsync(h, Untouched, "maps-key-of-another");

        Assert.Equal(["a-new-key", "maps-key-of-another"], records.Query("SELECT \"GoogleMapsApiKey\" FROM \"JurisdictionConfigurations\" ORDER BY 1"));
        Assert.Equal(
            [(ConfigurationKeys.HotkeyNew, "Ctrl+N"), (ConfigurationKeys.MustCloseAllArrests, "On")],
            (await RowsAsync(h)).Select(r => (r.Key, r.Value)).Order());
    }

    /// <summary>
    /// A database PR 4b-2 built from the start, as a new installation or the demo's nightly reset has: no columns, and no mark
    /// of a step that version no longer has. This version, put back on it, starts.
    /// </summary>
    [PostgresFact]
    public async Task This_version_starts_on_a_database_that_never_had_the_columns()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await using (var db = h.RawRecords())
            await DropOldColumnsAsync(db);
        await SetMapsKeyAsync(h, Chosen, "maps-key-of-the-region");
        Assert.False(await DoneAsync(h));

        await RunStepAsync(h);

        Assert.True(await DoneAsync(h));
        Assert.Empty(await RowsAsync(h));
    }

    /// <summary>One column missing is no version's database: the start fails instead of leaving the region's other values behind.</summary>
    [PostgresFact]
    public async Task One_missing_column_stops_the_start()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveAsync(h, new OldRow(Chosen, HotkeySave: "Alt+G"));
        await using (var db = h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"JurisdictionConfigurations\" DROP COLUMN \"HotkeyNew\"");

        var logger = new RecordingLogger();
        var error = await Assert.ThrowsAsync<PostgresException>(() => RegionSettingsCopy.RunAsync(h.Services, logger));

        Assert.Equal(PostgresErrorCodes.UndefinedColumn, error.SqlState);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical);
        Assert.False(await DoneAsync(h));
    }

    // ---- Support ----

    private static async Task DropOldColumnsAsync(AppDbContext db)
    {
        foreach (var column in OldColumns)
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"JurisdictionConfigurations\" DROP COLUMN \"{column}\"");
    }

    /// <summary>The migration before PR 4b-1's.</summary>
    private const string BeforeRelease = "CourtOrderRemovalAwaited";

    /// <summary>The columns PR 4b-2 drops.</summary>
    private static readonly string[] OldColumns =
    [
        "HotkeyNew", "HotkeyModify", "HotkeySave", "HotkeyRelease", "AutoLinkNamesOnDefinitiveIdentifier",
        "MustCloseAllArrests", "MustCloseAllCitations", "MustCloseArrestsBeforeIncidentClose",
    ];

    /// <summary>Stores a region's Maps key as this version does, adding the region's row where it has none.</summary>
    private static async Task SetMapsKeyAsync(AuditIntegrityHarness h, Guid jurisdiction, string key)
    {
        await using var db = h.RawRecords();
        var config = await db.JurisdictionConfigurations.SingleOrDefaultAsync(c => c.JurisdictionId == jurisdiction);
        if (config is null)
            db.JurisdictionConfigurations.Add(config = new JurisdictionConfiguration(jurisdiction));
        config.UpdateGoogleMapsApiKey(key);
        await db.SaveChangesAsync();
    }

    /// <summary>A region's row as a version before PR 4b-1 reads and writes it: every column but the id and the one nothing reads.</summary>
    private sealed record OldRow(
        Guid JurisdictionId, string? HotkeyNew = null, string? HotkeyModify = null, string? HotkeySave = null, string? HotkeyRelease = null,
        string? GoogleMapsApiKey = null, bool AutoLinkNamesOnDefinitiveIdentifier = false, bool MustCloseAllArrests = false, bool MustCloseAllCitations = false);

    /// <summary>The databases as the migrations build them, the old columns included, and the application started on them.</summary>
    private static async Task<AuditIntegrityHarness> MigratedAsync(PostgresTestDatabase records, PostgresTestDatabase accounts, string? to = null)
    {
        await MigrateAsync(records, to);
        var h = await AuditIntegrityHarness.PostgresAsync(records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await h.StartAllAsync();
        return h;
    }

    private static async Task MigrateAsync(PostgresTestDatabase records, string? to = null)
    {
        await using var db = records.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(to);
    }

    private static async Task SaveAsync(AuditIntegrityHarness h, params OldRow[] rows)
    {
        await using var db = h.RawRecords();
        foreach (var r in rows)
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "JurisdictionConfigurations"
                    ("Id", "JurisdictionId", "HotkeyNew", "HotkeyModify", "HotkeySave", "HotkeyRelease", "GoogleMapsApiKey",
                     "AutoLinkNamesOnDefinitiveIdentifier", "MustCloseAllArrests", "MustCloseAllCitations", "MustCloseArrestsBeforeIncidentClose")
                VALUES ({Guid.NewGuid()}, {r.JurisdictionId}, {r.HotkeyNew}, {r.HotkeyModify}, {r.HotkeySave}, {r.HotkeyRelease}, {r.GoogleMapsApiKey},
                        {r.AutoLinkNamesOnDefinitiveIdentifier}, {r.MustCloseAllArrests}, {r.MustCloseAllCitations}, {false})
                """);
    }

    private static async Task<List<OldRow>> OldRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.Database.SqlQuery<OldRow>($"SELECT * FROM \"JurisdictionConfigurations\"").ToListAsync();
    }

    /// <summary>Runs the step as start-up does.</summary>
    private static async Task<RecordingLogger> RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new RecordingLogger();
        await RegionSettingsCopy.RunAsync(h.Services, logger);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Error);
        return logger;
    }

    private static async Task<List<JurisdictionSetting>> RowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.JurisdictionSettings.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private static async Task<int> AuditRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync();
    }

    private static async Task<bool> DoneAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == RegionSettingsCopy.StepKey);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
