using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Postgres;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// The <c>Attachments</c> table (roadmap 1.8 PR 3, D4 and "Data and migrations") on SQLite and on PostgreSQL built by the
/// migrations: a row round-trips and stays in its agency; a removed row is hidden by the soft-delete filter and keeps its
/// sequence, so a reference such as INC-A1 never names two files; another agency's files on the same owner number their
/// own (D11).
/// </summary>
public sealed class AttachmentTableTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Uploader = Guid.NewGuid();

    [Fact]
    public async Task On_SQLite_a_row_round_trips_and_a_sequence_is_taken_once_per_agency_and_owner()
    {
        using var db = new Sqlite();
        await RoundTripsAsync(db.Context);
        await SequenceTakenOnceAsync(db.Context);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_the_migration_builds_a_table_with_the_same_rules()
    {
        using var database = new PostgresTestDatabase();
        await using (var migrate = Postgres(database, Guid.Empty))
            await migrate.Database.MigrateAsync();
        await RoundTripsAsync(agency => Postgres(database, agency));
        await SequenceTakenOnceAsync(agency => Postgres(database, agency));
        Assert.Contains("IX_Attachments_AgencyId_OwnerType_OwnerId_NotRemoved", database.Query(
            "SELECT indexname FROM pg_indexes WHERE tablename = 'Attachments' AND indexdef LIKE '%WHERE (\"IsDeleted\" = false)%'"));
    }

    private static async Task RoundTripsAsync(Func<Guid, AppDbContext> context)
    {
        var agency = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var taken = new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Utc);
        var file = FileOn(agency, AttachmentOwnerTypes.Case, owner, 1, taken);
        await SaveAsync(context, agency, file);

        await using (var ctx = context(agency))
        {
            var read = await ctx.Attachments.SingleAsync(a => a.Id == file.Id);
            Assert.Equal((agency, AttachmentOwnerTypes.Case, owner, 1, "ScenePhotograph", "Front door", "From the street."),
                (read.AgencyId, read.OwnerType, read.OwnerId, read.Sequence, read.TypeCode, read.Title, read.Description));
            Assert.Equal(("door.jpg", RecordFileKinds.Image, "image/jpeg", 2_048L, new string('a', 64), AttachmentScanStatuses.NotScanned),
                (read.OriginalFileName, read.FileKind, read.ContentType, read.SizeBytes, read.Sha256, read.ScanStatus));
            Assert.Equal(file.StorageKey, read.StorageKey);
            Assert.Equal(taken, read.TakenAtUtc);
            Assert.Equal(DateTimeKind.Utc, read.TakenAtUtc!.Value.Kind);
            Assert.Null(read.PreviousReference);
            Assert.Null(read.ClearedOfProtectedNamesAtUtc);
        }

        // Another agency's context does not see it.
        await using (var other = context(Guid.NewGuid()))
            Assert.False(await other.Attachments.AnyAsync(a => a.Id == file.Id));

        // Removed, it is hidden from every list but kept, with who removed it, when and why.
        await using (var ctx = context(agency))
        {
            (await ctx.Attachments.SingleAsync(a => a.Id == file.Id)).Remove("Wrong case: belongs on the burglary.", Uploader);
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = context(agency))
        {
            Assert.False(await ctx.Attachments.AnyAsync(a => a.Id == file.Id));
            var removed = await ctx.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).SingleAsync(a => a.Id == file.Id);
            Assert.Equal(("Wrong case: belongs on the burglary.", (Guid?)Uploader), (removed.RemovedReason, removed.RemovedByUserId));
            Assert.NotNull(removed.RemovedAtUtc);
        }
    }

    private static async Task SequenceTakenOnceAsync(Func<Guid, AppDbContext> context)
    {
        var agency = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var first = FileOn(agency, AttachmentOwnerTypes.Citation, owner, 1);
        await SaveAsync(context, agency, first);
        await using (var ctx = context(agency))
        {
            (await ctx.Attachments.SingleAsync(a => a.Id == first.Id)).Remove("Uploaded to the wrong citation.", Uploader);
            await ctx.SaveChangesAsync();
        }

        // The removed file keeps CIT-A1: a second file on the same citation cannot take it.
        await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
            SaveAsync(context, agency, FileOn(agency, AttachmentOwnerTypes.Citation, owner, 1)));
        await SaveAsync(context, agency, FileOn(agency, AttachmentOwnerTypes.Citation, owner, 2));

        // Another agency numbers its own files on the same record, and another owner type is another record.
        var other = Guid.NewGuid();
        await SaveAsync(context, other, FileOn(other, AttachmentOwnerTypes.Citation, owner, 1));
        await SaveAsync(context, agency, FileOn(agency, AttachmentOwnerTypes.Case, owner, 1));
    }

    private static Attachment FileOn(Guid agency, string ownerType, Guid owner, int sequence, DateTime? takenAtUtc = null) =>
        new AttachmentFactory().Create(Jurisdiction, agency, ownerType, owner, sequence,
            new AttachmentDetails("ScenePhotograph", "Front door", "From the street.", takenAtUtc),
            new AttachmentFile("door.jpg", "image/jpeg", 2_048, new string('a', 64)), AttachmentScanStatuses.NotScanned, Uploader);

    private static async Task SaveAsync(Func<Guid, AppDbContext> context, Guid agency, Attachment attachment)
    {
        await using var ctx = context(agency);
        ctx.Attachments.Add(attachment);
        await ctx.SaveChangesAsync();
    }

    private static AppDbContext Postgres(PostgresTestDatabase database, Guid agency) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options,
            new Tenant(agency), new TestDomainEventDispatcher());

    private sealed class Sqlite : IDisposable
    {
        private readonly SqliteConnection _connection = new("DataSource=:memory:");
        private readonly DbContextOptions<SqliteTestAppDbContext> _options;

        public Sqlite()
        {
            _connection.Open();
            _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
            using var context = Context(Guid.Empty);
            context.Database.EnsureCreated();
        }

        public AppDbContext Context(Guid agency) => new SqliteTestAppDbContext(_options, new Tenant(agency), new TestDomainEventDispatcher());

        public void Dispose() => _connection.Dispose();
    }

    private sealed class Tenant(Guid agency) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetAgencyId() => agency;
        public Guid GetUserId() => Uploader;
        public void SetJurisdictionId(Guid id) { }
    }
}
