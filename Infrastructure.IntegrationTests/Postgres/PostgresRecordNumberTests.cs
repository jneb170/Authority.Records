using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;
using AgencyNumbers = Modules.Records.Application.Common.Numbering.RecordNumbers;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The list of numbers in use (roadmap 3.10) on a real PostgreSQL built by the migrations: a database that already has two records with one number is migrated and
/// started, two saves at once can't take one number, and the database's key of a number is the application's.
/// </summary>
public sealed class PostgresRecordNumberTests : IDisposable
{
    private static readonly DateTime When = new(2026, 7, 14, 22, 40, 0);
    private readonly PostgresTestDatabase? _database;

    public PostgresRecordNumberTests()
    {
        if (PostgresTestServer.IsConfigured)
            _database = new PostgresTestDatabase();
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    [PostgresFact]
    public async Task A_database_where_records_share_numbers_is_migrated_and_started_with_every_number_as_it_was()
    {
        // Records of the previous image: made with the list, the list then taken away, and numbers given to them as nothing refused then.
        await MigrateAsync();
        string[] onArrests = ["26-1", " 26-1", "26-1\t", "26-2", "", "  "];
        string[] onCitations = ["26-1", "26-1", ""];
        await using (var db = Database.CreateAppContext())
        {
            var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "VEGA", "LENA", null, null, null,
                new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(name);
            db.Arrests.AddRange(onArrests.Select((_, i) => new ArrestFactory().Create(Database.TenantId, Database.AgencyId, name.Id, When, $"A{i}", null)));
            db.Citations.AddRange(onCitations.Select((_, i) => Citation($"C{i}")));
            await db.SaveChangesAsync();
            var before = db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_RecordNumbersInUse", StringComparison.Ordinal)).Last();
            await db.GetService<IMigrator>().MigrateAsync(before);
            for (var i = 0; i < onArrests.Length; i++)
                await db.Database.ExecuteSqlAsync($"""UPDATE "Arrests" SET "ArrestNum" = {onArrests[i]} WHERE "ArrestNum" = {"A" + i}""");
            for (var i = 0; i < onCitations.Length; i++)
                await db.Database.ExecuteSqlAsync($"""UPDATE "Citations" SET "CitationNum" = {onCitations[i]} WHERE "CitationNum" = {"C" + i}""");
        }
        string Numbers() => string.Join("|", Database.Query(
            """SELECT "RecordNumber" || ':' || "ArrestNum" || ':' || "RowVersion"::text FROM "Arrests" UNION ALL SELECT "RecordNumber" || ':' || "CitationNum" || ':' || "RowVersion"::text FROM "Citations" ORDER BY 1"""));
        var stored = Numbers();

        await using (var db = Database.CreateAppContext())
            await db.Database.MigrateAsync();
        await using (var db = Database.CreateAppContext())
            Assert.Equal(3, await RecordNumberList.SyncAsync(db, CancellationToken.None));

        Assert.Equal(stored, Numbers());
        await using var after = Database.CreateAppContext();
        var listed = await after.RecordNumbersInUse.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal(
            ["Arrest 26-1 1", "Arrest 26-1 2", "Arrest 26-1 3", "Arrest 26-2 1", "Citation 26-1 1", "Citation 26-1 2"],
            listed.Select(n => $"{n.RecordType} {n.Number} {n.Occurrence}").Order(StringComparer.Ordinal));
        // And it runs again without a change, as at every start.
        Assert.Equal(3, await RecordNumberList.SyncAsync(after, CancellationToken.None));
        Assert.Equal(listed.Select(n => (n.RecordId, n.Occurrence)).Order(),
            (await after.RecordNumbersInUse.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(n => (n.RecordId, n.Occurrence)).Order());
    }

    [PostgresFact]
    public async Task Two_saves_at_once_cant_take_one_number()
    {
        await MigrateAsync();
        var other = new BeforeSave(async () =>
        {
            await using var first = Database.CreateAppContext();
            first.Citations.Add(Citation("CT-1"));
            await first.SaveChangesAsync();
        });
        await using (var second = Context(other))
        {
            second.Citations.Add(Citation(" ct-1"));
            var refused = await Assert.ThrowsAsync<DomainException>(() => second.SaveChangesAsync());
            Assert.Equal(("citation.number.taken", "Another citation in your agency already has the number ct-1."), (refused.Code, refused.Message));
        }

        Assert.True(other.Ran);
        await using var after = Database.CreateAppContext();
        Assert.Equal("CT-1", (await after.Citations.IgnoreQueryFilters().SingleAsync()).CitationNum);
    }

    [PostgresFact]
    public async Task A_number_given_up_and_taken_in_one_save_is_written_in_that_order()
    {
        await MigrateAsync();
        await using (var db = Database.CreateAppContext())
        {
            db.Citations.AddRange(Citation("CT-1"), Citation("CT-2"));
            await db.SaveChangesAsync();
        }
        await using (var db = Database.CreateAppContext())
        {
            var first = await db.Citations.SingleAsync(c => c.CitationNum == "CT-1");
            var second = await db.Citations.SingleAsync(c => c.CitationNum == "CT-2");
            var by = new UserModificationContext(Guid.NewGuid());
            second.UpdateDetails("Speeding", second.IssueDate, null, "CT-1", null, by);
            first.UpdateDetails("Speeding", first.IssueDate, null, "CT-3", null, by);
            await db.SaveChangesAsync();
        }

        await using var after = Database.CreateAppContext();
        Assert.Equal(["CT-1", "CT-3"], await after.RecordNumbersInUse.IgnoreQueryFilters().Where(n => n.Occurrence == 1).Select(n => n.Number).OrderBy(n => n).ToListAsync());
    }

    [PostgresFact]
    public async Task Automatic_numbers_taken_at_once_are_different_and_skip_the_ones_in_use()
    {
        await MigrateAsync();
        await using (var db = Database.CreateAppContext())
        {
            db.Citations.AddRange(Citation("ct-2030-000002"), Citation("CT-2030-000003"));
            await db.SaveChangesAsync();
        }

        var taken = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = Database.CreateAppContext();
            return await AgencyNumbers.TakeNextAsync(
                db, Database.TenantId, Database.AgencyId, InvolvementOwnerTypes.Citation, new DateTime(2030, 6, 15, 18, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        }));

        Assert.Equal(["CT-2030-000001", "CT-2030-000004", "CT-2030-000005"], taken.Order());
    }

    /// <summary>
    /// A taker loses a try only when another saves between its read and its save, so twenty at once lose at most nineteen each. All of them
    /// get a number, with no gap: many more than the five tries there once were.
    /// </summary>
    [PostgresFact]
    public async Task Twenty_takers_at_once_each_get_a_number_of_their_own()
    {
        await MigrateAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = 20;
        var allConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var takers = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            await using var db = Database.CreateAppContext();
            await db.Database.OpenConnectionAsync();
            if (Interlocked.Decrement(ref waiting) == 0)
                allConnected.SetResult();
            await start.Task;
            return await AgencyNumbers.TakeNextAsync(
                db, Database.TenantId, Database.AgencyId, InvolvementOwnerTypes.Citation, new DateTime(2030, 6, 15, 18, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        })).ToList();
        await allConnected.Task.WaitAsync(TimeSpan.FromMinutes(2));
        start.SetResult();

        var taken = await Task.WhenAll(takers).WaitAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"CT-2030-{i:000000}"), taken.Order());
    }

    [PostgresFact]
    public async Task The_databases_key_of_a_number_is_the_applications()
    {
        await MigrateAsync();
        string[] typed = ["26-a7", " 26-b7 ", "\t26-c7\r\n", "\u00A026-d7\u00A0", "26-é7", "26-ß", "26-ı", "26-İ", "26 - e7", "\u200326-f7", "ﬁ-1", "26-ñ\u0301"];
        await using (var db = Database.CreateAppContext())
        {
            db.Citations.AddRange(typed.Select(Citation));
            await db.SaveChangesAsync();
        }
        List<(Guid, string)> written;
        await using (var db = Database.CreateAppContext())
            written = await KeysAsync(db);
        Assert.Equal(typed.Length, written.Count);

        // The start finds nothing to put right, and makes the same list from nothing.
        await using (var db = Database.CreateAppContext())
        {
            await RecordNumberList.SyncAsync(db, CancellationToken.None);
            Assert.Equal(written, await KeysAsync(db));
            await db.Set<RecordNumberInUse>().IgnoreQueryFilters().ExecuteDeleteAsync();
            await RecordNumberList.SyncAsync(db, CancellationToken.None);
            Assert.Equal(written, await KeysAsync(db));
        }

        static async Task<List<(Guid, string)>> KeysAsync(AppDbContext db) =>
            (await db.RecordNumbersInUse.IgnoreQueryFilters().AsNoTracking().Select(n => new { n.RecordId, n.Number }).ToListAsync())
            .Select(n => (n.RecordId, n.Number)).Order().ToList();
    }

    private async Task MigrateAsync()
    {
        await using var db = Database.CreateAppContext();
        await db.Database.MigrateAsync();
    }

    private Citation Citation(string number) => new(Database.TenantId, Database.AgencyId, "Speeding", When, number);

    private AppDbContext Context(IInterceptor interceptor) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());

    /// <summary>Runs another request's whole save between this one's checks and its write.</summary>
    private sealed class BeforeSave(Func<Task> other) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await other();
            }
            return result;
        }
    }
}
