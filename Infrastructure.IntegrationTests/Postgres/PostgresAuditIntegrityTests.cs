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
}
