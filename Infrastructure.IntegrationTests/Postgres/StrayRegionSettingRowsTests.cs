using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The one-time start-up step of roadmap 3.11 PR 5 that takes away the rows agencies hold under the region's seven settings
/// from before they could, on SQLite and on a real PostgreSQL: every one in every region, each with its change row; no other
/// setting's; and, since it runs once, never a value an agency sets from then on.
/// </summary>
public sealed class StrayRegionSettingRowsTests
{
    private static readonly Guid Region = Guid.NewGuid();
    private static readonly Guid OtherRegion = Guid.NewGuid();
    private static readonly Guid Town = Guid.NewGuid();
    private static readonly Guid City = Guid.NewGuid();

    [Fact]
    public async Task On_SQLite_the_unused_rows_are_reset_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await ResetsTheUnusedRowsOnceAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_the_unused_rows_are_reset_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await ResetsTheUnusedRowsOnceAsync(h);
    }

    private static async Task ResetsTheUnusedRowsOnceAsync(AuditIntegrityHarness h)
    {
        await h.StartAllAsync();
        await SaveAsync(h,
        [
            .. StrayRegionSettingRows.Keys.Select(k => new AgencyConfiguration(Region, Town, k, "On")),
            new AgencyConfiguration(OtherRegion, City, ConfigurationKeys.HotkeySave, "Alt+Z"),
            // Settings an agency has always held, one of them a region's too now: a real choice, left alone.
            new AgencyConfiguration(Region, Town, ConfigurationKeys.SessionIdleLockMinutes, "10"),
            new AgencyConfiguration(Region, Town, ConfigurationKeys.CaseStalledAfterDays, "14"),
        ]);

        await RunAsync(h);

        Assert.Equal(
            new[] { (Town, ConfigurationKeys.CaseStalledAfterDays, "14"), (Town, ConfigurationKeys.SessionIdleLockMinutes, "10") },
            (await LiveRowsAsync(h)).OrderBy(r => r.Item2, StringComparer.Ordinal));
        // Each is in its own agency's log, by the system: what was there, should anyone ask.
        await using (var db = h.RawRecords())
        {
            var resets = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.EventType.StartsWith("AgencyConfigurationDeleted")).ToListAsync();
            Assert.Equal(8, resets.Count);
            Assert.All(resets, r => Assert.Null(r.UserId));
            var elsewhere = Assert.Single(resets, r => r.AgencyId == City);
            Assert.Equal(OtherRegion, elsewhere.JurisdictionId);
            Assert.Contains(ConfigurationKeys.HotkeySave, elsewhere.Payload, StringComparison.Ordinal);
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == StrayRegionSettingRows.StepKey));
        }

        // The agency now chooses one, through the row the reset left behind or a new one: the next start leaves it alone.
        await SaveAsync(h, [new AgencyConfiguration(OtherRegion, City, ConfigurationKeys.HotkeyNew, "Alt+B")]);
        await RunAsync(h);
        Assert.Contains((City, ConfigurationKeys.HotkeyNew, "Alt+B"), await LiveRowsAsync(h));
    }

    private static Task RunAsync(AuditIntegrityHarness h) => StrayRegionSettingRows.RunAsync(h.Services, NullLogger.Instance);

    private static async Task SaveAsync(AuditIntegrityHarness h, IEnumerable<AgencyConfiguration> rows)
    {
        await using var db = h.RawRecords();
        db.AgencyConfigurations.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static async Task<List<(Guid, string, string)>> LiveRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return [.. (await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking().Where(c => !c.IsDeleted).ToListAsync())
            .Select(c => (c.AgencyId, c.Key, c.Value))];
    }
}
