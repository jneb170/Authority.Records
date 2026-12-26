using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The sweep for leftover attachment files (roadmap 1.8 PR 3b, D15) on PostgreSQL, the production database: which files an
/// attachment names, removed ones and other agencies' among them, and which a court order has still to delete.
/// </summary>
public sealed class PostgresAttachmentOrphanSweepTests
{
    [PostgresFact]
    public async Task Only_the_file_that_nothing_in_the_database_names_is_set_aside()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        await db.Database.EnsureCreatedAsync();
        Attachment[] attachments = [Row(database.AgencyId), Row(Guid.NewGuid()), Row(database.AgencyId)];
        attachments[2].Remove("Added to the wrong case.", Guid.NewGuid());
        db.Attachments.AddRange(attachments);
        await db.SaveChangesAsync();
        var (pending, leftover) = (Row(database.AgencyId).StorageKey, Row(database.AgencyId).StorageKey);
        // The order itself is not looked at: its list of files is planted without it.
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        db.CourtOrderPendingFiles.Add(new CourtOrderPendingFile(Guid.NewGuid(), CourtOrderPendingFile.RecordFileStore, pending, DateTime.UtcNow));
        await db.SaveChangesAsync();
        var store = new MemoryRecordFileStore { AgeOf = _ => TimeSpan.FromDays(2) };
        string[] kept = [.. attachments.Select(a => a.StorageKey), pending];
        foreach (var key in kept.Append(leftover))
            await store.PutAsync(key, new MemoryStream([1, 2, 3]), CancellationToken.None);

        await using var services = new ServiceCollection().AddScoped(_ => database.CreateAppContext()).BuildServiceProvider();
        using var sweeper = new AttachmentOrphanSweeper(services.GetRequiredService<IServiceScopeFactory>(), store,
            Options.Create(new AttachmentOrphanSweeperOptions()), TimeProvider.System, NullLogger<AttachmentOrphanSweeper>.Instance);
        Assert.Equal(new AttachmentOrphanSweep(Leftover: 1, SetAside: 1, PutBack: 0, StoodDown: false), await sweeper.RunOnceAsync(CancellationToken.None));

        Assert.Equal(kept.Append(RecordFileQuarantine.LeftoverKeyOf(leftover)).Order(StringComparer.Ordinal), store.Files.Keys.Order(StringComparer.Ordinal));

        Attachment Row(Guid agencyId) => new AttachmentFactory().Create(
            database.TenantId, agencyId, AttachmentOwnerTypes.Case, Guid.NewGuid(), 1, new AttachmentDetails(null, "Front door", null, null),
            new AttachmentFile("door.jpg", "image/jpeg", 3, new string('a', 64)), AttachmentScanStatuses.NotScanned, Guid.NewGuid());
    }
}
