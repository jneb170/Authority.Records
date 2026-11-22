using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Shared.Infrastructure.Persistence.Configurations;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The dated-history building block (master indices plan, phase 1) has no production table
/// yet, so this maps a test-only entry with the shared configuration and checks it round-trips
/// on SQLite and still answers current, as-of and previous-value questions after reload.
/// </summary>
public sealed class DatedHistoryPersistenceTests : IDisposable
{
    private static readonly Guid TestJurisdictionId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<HistoryTestContext> _options;

    public DatedHistoryPersistenceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<HistoryTestContext>().UseSqlite(_connection).Options;
        using var db = new HistoryTestContext(_options);
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task Entries_RoundTrip_AndTheHistoryIsRebuiltInOrder()
    {
        var subjectId = Guid.NewGuid();
        var arrestId = Guid.NewGuid();
        var recordedAt = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);

        await using (var db = new HistoryTestContext(_options))
        {
            var history = new DatedHistory<AddressHistoryEntry>([]);
            Assert.True(history.Record(new AddressHistoryEntry(subjectId, "100 Main St", new DateTime(2020, 1, 1), recordedAt, null)).WasRecorded);
            Assert.True(history.Record(new AddressHistoryEntry(subjectId, "9 Elm St", new DateTime(2025, 5, 1), recordedAt, null)).WasRecorded);
            db.Addresses.AddRange(history.Entries);
            await db.SaveChangesAsync();
        }

        // A backdated address given at a later arrest.
        await using (var db = new HistoryTestContext(_options))
        {
            var history = new DatedHistory<AddressHistoryEntry>(await db.Addresses.Where(a => a.SubjectId == subjectId).ToListAsync());
            var change = history.Record(new AddressHistoryEntry(
                subjectId, "42 Oak Ave", new DateTime(2023, 2, 1), recordedAt.AddDays(1),
                new SourceReport(InvolvementOwnerTypes.Arrest, arrestId)));

            Assert.False(change.BecameCurrent);
            Assert.Equal("100 Main St", change.Previous!.Street);
            db.Addresses.Add(change.Recorded!);
            await db.SaveChangesAsync();
        }

        await using (var db = new HistoryTestContext(_options))
        {
            var history = new DatedHistory<AddressHistoryEntry>(await db.Addresses.Where(a => a.SubjectId == subjectId).ToListAsync());

            Assert.Equal(["100 Main St", "42 Oak Ave", "9 Elm St"], history.Entries.Select(e => e.Street));
            Assert.Equal("9 Elm St", history.Current!.Street);
            Assert.Equal("42 Oak Ave", history.AsOf(new DateTime(2024, 12, 31))!.Street);
            Assert.Equal("42 Oak Ave", history.PreviousOf(history.Current)!.Street);

            var backdated = history.Entries[1];
            Assert.Equal(new SourceReport(InvolvementOwnerTypes.Arrest, arrestId), backdated.Source);
            Assert.Equal(UserId, backdated.RecordedByUserId);
            Assert.Equal(new DateTime(2023, 2, 1), backdated.EffectiveDate);
        }
    }

    [Fact]
    public void Configuration_IndexesTheSubjectByEffectiveDate()
    {
        using var db = new HistoryTestContext(_options);
        var entity = db.Model.FindEntityType(typeof(AddressHistoryEntry))!;

        Assert.Equal("TestAddressHistory", entity.GetTableName());
        Assert.Null(entity.FindProperty(nameof(DatedHistoryEntry.Source)));
        Assert.Contains(entity.GetIndexes(), i =>
            i.Properties.Select(p => p.Name).SequenceEqual(
                [nameof(DatedHistoryEntry.JurisdictionId), nameof(DatedHistoryEntry.SubjectId), nameof(DatedHistoryEntry.EffectiveDate)]));
        Assert.Equal(20, entity.FindProperty(nameof(DatedHistoryEntry.SourceOwnerType))!.GetMaxLength());
    }

    public void Dispose() => _connection.Dispose();

    private sealed class AddressHistoryEntry : DatedHistoryEntry
    {
        public string Street { get; private set; } = string.Empty;

        private AddressHistoryEntry()
        {
        }

        public AddressHistoryEntry(Guid subjectId, string street, DateTime effective, DateTime recordedAt, SourceReport? source)
            : base(TestJurisdictionId, subjectId, effective, UserId, source, recordedAt)
        {
            Street = street;
        }

        public override bool HasSameValueAs(DatedHistoryEntry other) => other is AddressHistoryEntry a && a.Street == Street;
    }

    private sealed class HistoryTestContext(DbContextOptions<HistoryTestContext> options) : DbContext(options)
    {
        public DbSet<AddressHistoryEntry> Addresses => Set<AddressHistoryEntry>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<AddressHistoryEntry>(b =>
            {
                b.ConfigureDatedHistoryEntry("TestAddressHistory");
                b.Property(x => x.Street).HasMaxLength(200).IsRequired();
            });
    }
}
