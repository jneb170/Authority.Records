using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Audit.Integrity;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.4 PR 5 on PostgreSQL, the production database: what a row MAC and a chain hash cover reads back exactly as
/// written (times cut to the millisecond, text, ids, a row's listed subjects), the sealer's conditional updates and the
/// heads in the separate accounts database work, a legacy row stored finer than a millisecond verifies, and an altered row
/// is found.
/// </summary>
public sealed class PostgresAuditIntegrityTests
{
    [PostgresFact]
    public async Task Rows_sealed_on_PostgreSQL_verify_and_an_altered_one_is_found()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);

        // Written before integrity began, at a time PostgreSQL keeps to the microsecond.
        var legacy = await h.InsertWithoutMacAsync(DateTime.UtcNow.AddMinutes(-5).AddTicks(9_997));
        await h.StartAsync();

        var search = await h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 40, message: "Searched names: «Ñúñez» 40 results.");
        await h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await h.WriteAccessAsync(agency: null);
        var change = await h.WriteChangeAsync();
        await h.SealAllAsync();

        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(legacy)).SealFlag);
        var first = await h.VerifyAsync(full: true);
        Assert.Equal(0, first.Breaks);
        Assert.True(first.Entries >= 5);

        await using (var db = h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == search).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Searched nothing."));
        await using (var db = h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == change).ExecuteUpdateAsync(s => s.SetProperty(r => r.UserDisplayName, "Someone else"));

        await h.VerifyAsync(full: true);
        var changeSequence = (await h.RowAsync(change)).ChainSequence;
        var found = await h.BreaksAsync();
        Assert.Contains(found, b => b.Kind == AuditBreakKinds.AlteredContent && b.Sequence == 1
            && b.ChainId == AuditChains.For(AuditCategories.Of(AuditKind.View), AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA));
        Assert.Contains(found, b => b.Kind == AuditBreakKinds.AlteredRow
            && b.ChainId == $"records:{AuditIntegrityHarness.Jurisdiction:D}" && b.Sequence == changeSequence);
    }

    [PostgresFact]
    public async Task Two_sealers_on_PostgreSQL_never_give_one_entry_two_places()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await h.StartAsync(recordsDatabaseEmpty: true);
        for (var i = 0; i < 300; i++)
            await h.WriteAccessAsync(i % 2 == 0 ? AuditIntegrityHarness.AgencyA : AuditIntegrityHarness.AgencyB);

        await using var other = await h.SecondProcessAsync();
        await Task.WhenAll(Task.Run(h.SealAllAsync), Task.Run(other.SealAllAsync));
        await h.SealAllAsync();

        Assert.Equal("0", records.Query("SELECT count(*) FROM \"AuditTrailEntries\" WHERE \"ChainSequence\" IS NULL").Single());
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    [PostgresFact]
    public async Task A_time_PostgreSQL_holds_but_dotnet_cannot_read_stops_neither_the_sealer_nor_the_verifier()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await h.StartAsync(recordsDatabaseEmpty: true);
        await h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, message: "Sealed before.");
        await h.SealAllAsync();
        var spoiled = await h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, message: "Spoiled unsealed.");
        var after = await h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        records.Query("UPDATE \"AuditTrailEntries\" SET \"OccurredOnUtc\" = '50000-01-01 00:00:00+00' WHERE \"Message\" IN ('Spoiled unsealed.', 'Sealed before.') RETURNING 1");

        await h.SealAllAsync();
        Assert.NotNull((await h.RowAsync(after)).ChainSequence);
        Assert.Contains(await h.BreaksAsync(), b => b.ChainId == AuditChainSealer.UnreadablePrefix + spoiled.ToString("D"));

        await h.VerifyAsync(full: true);
        Assert.Contains(await h.BreaksAsync(), b => b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredRow
            && b.ChainId == AuditChains.For(AuditCategories.Of(AuditKind.View), AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA));
    }

    [PostgresFact]
    public async Task The_first_start_MACs_rows_from_before_integrity_set_based_and_they_verify()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        var ids = await h.InsertManyWithoutMacAsync(2 * AuditEpochService.LegacyBatch + 11, DateTime.UtcNow.AddDays(-30).AddTicks(7));

        await h.StartAsync();

        await using (var db = h.RawRecords())
            Assert.Equal(ids.Count, await db.AuditLogReadModels.CountAsync(r => r.SealFlag == AuditSealFlags.Legacy && r.RowMac != null));
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    [PostgresFact]
    public async Task Retention_on_PostgreSQL_removes_old_access_entries_behind_a_checkpoint_and_the_chains_verify()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await h.StartAsync(recordsDatabaseEmpty: true);

        var old = DateTime.UtcNow.AddDays(-1200).AddTicks(3);
        var removed = new List<Guid>();
        for (var i = 0; i < AuditRetention.PageSize + 3; i++)
            removed.Add(await h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: i % 3, at: old.AddSeconds(i)));
        var system = await h.WriteAccessAsync(agency: null, at: old);
        var change = await h.WriteChangeAsync(old);
        var kept = await h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 2);
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
        // The first run keeps everything and starts the saved period's 30 days; the run after them applies it.
        Assert.Equal(0, (await h.Retention.ApplyAsync(CancellationToken.None)).Removed);
        h.Clock.Now += TimeSpan.FromDays(31);

        var result = await h.Retention.ApplyAsync(CancellationToken.None);

        Assert.Equal(removed.Count + 1, result.Removed);
        await using (var db = h.RawRecords())
        {
            var left = await db.AuditLogReadModels.AsNoTracking().Select(r => r.Id).ToListAsync();
            Assert.DoesNotContain(left, removed.Append(system).Contains);
            Assert.Contains(change, left);
            Assert.Contains(kept, left);
            Assert.False(await db.Set<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>().AnyAsync(s => removed.Contains(s.AuditEntryId)));
        }
        await using (var auth = h.RawAccounts())
            Assert.Equal(3, await auth.AuditChainCheckpoints.CountAsync());
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
        Assert.Equal(0, (await h.VerifyAsync()).Breaks);
    }
}
