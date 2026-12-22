using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 3.11 PR 9a that copies the shortcuts people set for themselves, once for every agency,
/// to their settings, which are one for all of them (D25): the last one set wins, no two actions of a person get the same keys,
/// what they have set since stays, and the old table is untouched for an image put back by hand. On a real PostgreSQL its
/// migrations built, since the table is in no model any more and SQLite, built from the model, has none.
/// </summary>
public sealed class OwnShortcutsCopyTests
{
    private const string New = ConfigurationKeys.HotkeyNew;
    private const string Modify = ConfigurationKeys.HotkeyModify;
    private const string Save = ConfigurationKeys.HotkeySave;

    private static readonly Guid Region = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();

    /// <summary>A fixed day, with later changes some minutes after it.</summary>
    private static DateTime At(int minutes) => new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc).AddMinutes(minutes);

    [PostgresFact]
    public async Task Each_persons_shortcuts_are_copied_once_the_last_set_first()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        var otherRegion = Guid.NewGuid();
        OldRow[] old =
        [
            // Save was set in two agencies: B's is newer. New was set in one.
            new(Region, AgencyA, Officer, HotkeyActions.Save, "Alt+P", At(0)),
            new(Region, AgencyB, Officer, HotkeyActions.Save, "Ctrl+Shift+S", At(5)),
            new(Region, AgencyA, Officer, HotkeyActions.New, "Alt+B", At(1)),
            // The same keys in both agencies is one choice, not two.
            new(Region, AgencyA, Sergeant, HotkeyActions.Modify, "Alt+M", At(2)),
            new(Region, AgencyB, Sergeant, HotkeyActions.Modify, "Alt+M", At(3)),
            // Somebody of another region.
            new(otherRegion, Guid.NewGuid(), Guid.Parse("11111111-1111-1111-1111-111111111111"), HotkeyActions.Release, "Alt+Q", At(4)),
        ];
        await SaveOldAsync(h, old);
        var auditRows = await AuditRowsAsync(h);

        var logger = await RunStepAsync(h);

        (Guid, Guid, string, string, DateTime)[] expected =
        [
            (Region, Officer, Save, "Ctrl+Shift+S", At(5)),
            (Region, Officer, New, "Alt+B", At(1)),
            (Region, Sergeant, Modify, "Alt+M", At(3)),
            (otherRegion, Guid.Parse("11111111-1111-1111-1111-111111111111"), ConfigurationKeys.HotkeyRelease, "Alt+Q", At(4)),
        ];
        Assert.Equal(expected.Order(), (await RowsAsync(h)).Order());
        Assert.True(await DoneAsync(h));
        // How many, and nobody named.
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Copied 4 shortcuts", StringComparison.Ordinal)
            && e.Message.Contains(" 1 people had set different ones", StringComparison.Ordinal));

        // The old table is as it was, and nothing was changed by anybody.
        Assert.Equal(old.OrderBy(r => r.UpdatedAtUtc), (await OldRowsAsync(h)).OrderBy(r => r.UpdatedAtUtc));
        Assert.Equal(auditRows, await AuditRowsAsync(h));

        // One the person takes away afterwards is not given back by the next start.
        await using (var db = h.RawRecords())
            await db.UserSettings.IgnoreQueryFilters().Where(s => s.UserId == Officer && s.Key == New).ExecuteDeleteAsync();
        await RunStepAsync(h);
        Assert.Equal(expected.Length - 1, (await RowsAsync(h)).Count);
    }

    /// <summary>
    /// Alt+P saved in one agency and opened a record in the other. One list for both can hold it once: for the action it was
    /// given last, and the other goes back to the agency's keys.
    /// </summary>
    [PostgresFact]
    public async Task Keys_given_two_actions_in_two_agencies_stay_with_the_last()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveOldAsync(h,
            new(Region, AgencyA, Officer, HotkeyActions.Save, "Alt+P", At(0)),
            new(Region, AgencyB, Officer, HotkeyActions.Modify, "Alt+P", At(1)),
            // Another person's choice of the same keys is their own.
            new(Region, AgencyA, Sergeant, HotkeyActions.Save, "Alt+P", At(0)));

        await RunStepAsync(h);

        Assert.Equal(
            new[] { (Region, Officer, Modify, "Alt+P", At(1)), (Region, Sergeant, Save, "Alt+P", At(0)) }.Order(),
            (await RowsAsync(h)).Order());
    }

    /// <summary>
    /// A start whose copy failed serves people meanwhile: what they chose in that time is newer than the old table, and stays the
    /// only one of theirs with its keys.
    /// </summary>
    [PostgresFact]
    public async Task What_a_person_has_set_since_stays()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveOldAsync(h,
            new(Region, AgencyA, Officer, HotkeyActions.Save, "Alt+P", At(0)),
            new(Region, AgencyA, Officer, HotkeyActions.New, "Alt+B", At(0)),
            new(Region, AgencyA, Officer, HotkeyActions.Modify, "Alt+Z", At(1)));
        await using (var db = h.RawRecords())
        {
            db.UserSettings.Add(new UserSetting(Region, Officer, Save, "Alt+Z", At(9)));
            await db.SaveChangesAsync();
        }

        await RunStepAsync(h);

        Assert.Equal(
            new[] { (Region, Officer, Save, "Alt+Z", At(9)), (Region, Officer, New, "Alt+B", At(0)) }.Order(),
            (await RowsAsync(h)).Order());
    }

    /// <summary>The previous version writes its table before and after the migration, which changes nothing in the database, and after it is undone.</summary>
    [PostgresFact]
    public async Task The_previous_versions_table_is_left_as_it_is()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts, to: BeforeRelease);
        await SaveOldAsync(h, new OldRow(Region, AgencyA, Officer, HotkeyActions.Save, "Alt+P", At(0)));
        var before = Columns(records);
        Assert.NotEmpty(before);

        await MigrateAsync(records);
        await SaveOldAsync(h, new OldRow(Region, AgencyA, Officer, HotkeyActions.New, "Alt+B", At(1)));
        Assert.Equal(before, Columns(records));

        await MigrateAsync(records, BeforeRelease);
        Assert.Equal(before, Columns(records));
        Assert.Equal(2, (await OldRowsAsync(h)).Count);
    }

    /// <summary>
    /// What lets a later release drop the table with this version still running, or put back afterwards: it starts on a database
    /// without it, whether or not the copy had run there.
    /// </summary>
    [PostgresFact]
    public async Task This_version_starts_on_a_database_without_the_table()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await using (var db = h.RawRecords())
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE \"UserHotkeyOverrides\"");
            await PostgresDatabaseStartup.RequireTheModelsTablesAsync(db, records.Name);
        }

        await RunStepAsync(h);

        Assert.True(await DoneAsync(h));
        Assert.Empty(await RowsAsync(h));
    }

    /// <summary>People have their agency's keys until the copy has run, which is no reason to keep an agency from its records.</summary>
    [PostgresFact]
    public async Task A_failure_does_not_stop_the_start_and_the_next_start_copies()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await MigratedAsync(records, accounts);
        await SaveOldAsync(h, new OldRow(Region, AgencyA, Officer, HotkeyActions.Save, "Alt+P", At(0)));
        await using (var db = h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"UserSettings\" RENAME TO \"UserSettingsAway\"");

        var logger = new RecordingLogger();
        await OwnShortcutsCopy.RunAsync(h.Services, logger);

        Assert.Contains(logger.Entries, e => e.Level >= LogLevel.Error);
        Assert.False(await DoneAsync(h));
        await using (var db = h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"UserSettingsAway\" RENAME TO \"UserSettings\"");
        await RunStepAsync(h);
        Assert.Equal([(Region, Officer, Save, "Alt+P", At(0))], await RowsAsync(h));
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

    // ---- Support ----

    /// <summary>The migration before PR 9a's.</summary>
    private const string BeforeRelease = "AddInterfaceMessageProcessAgain";

    /// <summary>A row of the old table as the versions before PR 9a read and wrote it, its id aside.</summary>
    private sealed record OldRow(Guid JurisdictionId, Guid AgencyId, Guid UserId, string Action, string Binding, DateTime UpdatedAtUtc);

    /// <summary>The databases as the migrations build them, the old table included, and the application started on them.</summary>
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

    /// <summary>Every column and index of the old table, as the database describes them.</summary>
    private static List<string> Columns(PostgresTestDatabase records) =>
    [
        .. records.Query("""
            SELECT column_name || ' ' || data_type || ' ' || is_nullable FROM information_schema.columns WHERE table_name = 'UserHotkeyOverrides'
            UNION ALL SELECT indexdef FROM pg_indexes WHERE tablename = 'UserHotkeyOverrides' ORDER BY 1
            """),
    ];

    private static async Task SaveOldAsync(AuditIntegrityHarness h, params OldRow[] rows)
    {
        await using var db = h.RawRecords();
        foreach (var r in rows)
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "UserHotkeyOverrides" ("Id", "JurisdictionId", "AgencyId", "UserId", "Action", "Binding", "UpdatedAtUtc")
                VALUES ({Guid.NewGuid()}, {r.JurisdictionId}, {r.AgencyId}, {r.UserId}, {r.Action}, {r.Binding}, {r.UpdatedAtUtc})
                """);
    }

    private static async Task<List<OldRow>> OldRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.Database.SqlQuery<OldRow>($"SELECT * FROM \"UserHotkeyOverrides\"").ToListAsync();
    }

    /// <summary>Runs the step as start-up does.</summary>
    private static async Task<RecordingLogger> RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new RecordingLogger();
        await OwnShortcutsCopy.RunAsync(h.Services, logger);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Error);
        return logger;
    }

    private static async Task<List<(Guid Region, Guid User, string Key, string Value, DateTime At)>> RowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return [.. (await db.UserSettings.IgnoreQueryFilters().AsNoTracking().ToListAsync())
            .Select(s => (s.JurisdictionId, s.UserId, s.Key, s.Value, s.UpdatedAtUtc))];
    }

    private static async Task<int> AuditRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync();
    }

    private static async Task<bool> DoneAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == OwnShortcutsCopy.StepKey);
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
