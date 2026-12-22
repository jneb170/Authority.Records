using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 3.11 PR 4a that copies seven of each region's values from their old columns to rows
/// of <c>JurisdictionSettings</c>, on SQLite and on a real PostgreSQL: each value a region chose once and exactly as stored,
/// none for one at the application's default, the columns untouched, no change row since nothing changes for anyone. A
/// second run, or a fresh database, adds nothing; a failure stops the start and keeps nothing.
/// </summary>
public sealed class RegionSettingsCopyTests
{
    private static readonly Guid Chosen = Guid.NewGuid();
    private static readonly Guid Untouched = Guid.NewGuid();
    private static readonly Guid OneValue = Guid.NewGuid();

    [Fact]
    public async Task On_SQLite_each_regions_chosen_values_are_copied_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await CopiesEachChosenValueOnceAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_each_regions_chosen_values_are_copied_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await CopiesEachChosenValueOnceAsync(h);
    }

    private static async Task CopiesEachChosenValueOnceAsync(AuditIntegrityHarness h)
    {
        await h.StartAllAsync();
        // One region chose all seven, two of its shortcuts being ones the rules would refuse today; one has a row of the
        // application's defaults, a shortcut typed the same as the default included; one switched name linking on.
        var chosen = new JurisdictionConfiguration(Chosen, mustCloseAllArrests: true, mustCloseAllCitations: true);
        chosen.UpdateHotkeys("Ctrl+N", "alt + m", "Ctrl+Shift+S", "F9");
        chosen.SetNameAutoLinking(true);
        chosen.UpdateGoogleMapsApiKey("maps-key-of-the-region");
        var untouched = new JurisdictionConfiguration(Untouched, false, false);
        untouched.UpdateHotkeys("Alt+N", null, null, null);
        var oneValue = new JurisdictionConfiguration(OneValue, false, false);
        oneValue.SetNameAutoLinking(true);
        await SaveAsync(h, chosen, untouched, oneValue);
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

        // The previous image reads the columns, so they are as they were; the Maps key is a credential and is not copied.
        await using (var db = h.RawRecords())
        {
            var column = await db.JurisdictionConfigurations.AsNoTracking().SingleAsync(c => c.JurisdictionId == Chosen);
            Assert.Equal(("Ctrl+N", "alt + m", "Ctrl+Shift+S", "F9"), (column.HotkeyNew, column.HotkeyModify, column.HotkeySave, column.HotkeyRelease));
            Assert.Equal((true, true, true), (column.AutoLinkNamesOnDefinitiveIdentifier, column.MustCloseAllArrests, column.MustCloseAllCitations));
            Assert.Equal("maps-key-of-the-region", column.GoogleMapsApiKey);
        }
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
    [Fact]
    public async Task A_value_too_long_to_be_a_setting_is_left_behind_and_the_rest_copied()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync();
        var config = new JurisdictionConfiguration(Chosen, false, false);
        config.UpdateHotkeys(new string('x', ConfigurationKeys.MaxValueLength + 1), null, "Ctrl+Shift+S", new string('y', ConfigurationKeys.MaxValueLength));
        await SaveAsync(h, config);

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
    [Fact]
    public async Task A_failure_stops_the_start_and_keeps_nothing_and_the_next_start_copies()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync();
        var config = new JurisdictionConfiguration(Chosen, mustCloseAllArrests: true, mustCloseAllCitations: false);
        await SaveAsync(h, config);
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

    // ---- Support ----

    private static async Task SaveAsync(AuditIntegrityHarness h, params JurisdictionConfiguration[] configurations)
    {
        await using var db = h.RawRecords();
        db.JurisdictionConfigurations.AddRange(configurations);
        await db.SaveChangesAsync();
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
