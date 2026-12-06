using Infrastructure.IntegrationTests.Common;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, D15 (PR 4c, fourth part), on PostgreSQL, which production runs and the pipeline tests do not: the save that
/// makes a juvenile's arrest writes the name's juvenile-only row under the stamper's locks (an advisory lock per name, the
/// table in ROW EXCLUSIVE mode), and the Visibility filter on names and <c>WhereVisibleTo</c> on the name read model, with
/// their record types as an array parameter and their correlated <c>EXISTS</c>, hide the name from a user who does not
/// qualify and holds no part in its record, and show it to one who does.
/// </summary>
public sealed class PostgresJuvenileOnlyNameTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresJuvenileOnlyNameTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>A fourteen-year-old's name and their arrest, saved as the arrest screen saves it.</summary>
    private async Task<(Guid NameId, Guid ArrestId)> JuvenileArrestAsync()
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "YOUNG", "SAM", null, null, null,
            DateTime.UtcNow.Date.AddYears(-14), null, null, null, null, null, null, null, null, null, null, null, true, null);
        app.Names.Add(name);
        // This context dispatches no events, so the name's read-model row is written here, as its projection writes it.
        app.NameReadModels.Add(NameReadModel.From(name, null));
        await app.SaveChangesAsync();
        var arrest = new Arrest(Database.TenantId, Database.AgencyId, name.Id,
            DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified),
            "AR-" + Random.Shared.Next(100000, 999999), null);
        app.Arrests.Add(arrest);
        await app.SaveChangesAsync();
        return (name.Id, arrest.Id);
    }

    private AppDbContext ContextFor(Guid userId, params string[] permissions) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, userId, permissions.Contains)));

    [PostgresFact]
    public async Task A_name_that_is_only_a_juvenile_subject_is_hidden_on_postgres_unless_the_user_qualifies_or_took_part()
    {
        var (nameId, arrestId) = await JuvenileArrestAsync();
        await using (var app = Database.CreateAppContext())
        {
            var row = await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId);
            Assert.Equal(arrestId, row.RecordId);
            Assert.False(row.RecordDeleted);
            // The officer who made the arrest took part in it.
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Arrest,
                arrestId, Officer, RecordAccessReason.Contributor, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        string[] reads = [Permissions.NameRead, Permissions.ArrestRead];
        await using (var outsider = ContextFor(Outsider, reads))
        {
            Assert.False(await outsider.Names.AnyAsync(n => n.Id == nameId));
            Assert.False(await outsider.NameReadModels.WhereVisibleTo(outsider.Access).AnyAsync(n => n.Id == nameId));
        }

        await using (var officer = ContextFor(Officer, reads))
        {
            Assert.True(await officer.Names.AnyAsync(n => n.Id == nameId));
            Assert.True(await officer.NameReadModels.WhereVisibleTo(officer.Access).AnyAsync(n => n.Id == nameId));
        }

        // Without arrest.read the officer cannot see the arrest, so the name is hidden from them too.
        await using (var withoutArrests = ContextFor(Officer, Permissions.NameRead))
            Assert.False(await withoutArrests.Names.AnyAsync(n => n.Id == nameId));

        await using (var holder = ContextFor(Outsider, Permissions.NameRead, Permissions.RestrictedJuvenile))
        {
            Assert.True(await holder.Names.AnyAsync(n => n.Id == nameId));
            Assert.True(await holder.NameReadModels.WhereVisibleTo(holder.Access).AnyAsync(n => n.Id == nameId));
        }
    }

    [PostgresFact]
    public async Task The_start_up_step_and_the_rebuild_write_the_same_rows_on_postgres()
    {
        var (nameId, arrestId) = await JuvenileArrestAsync();
        await using (var app = Database.CreateAppContext())
        {
            await app.JuvenileOnlyNameRecords.Where(j => j.NameId == nameId).ExecuteDeleteAsync();
            await new RecordRestrictionMaintenance(app).StampJuvenileOnlyNamesAsync(CancellationToken.None);
        }
        await using (var app = Database.CreateAppContext())
        {
            Assert.Equal(arrestId, (await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId)).RecordId);
            Assert.True(await app.Set<CompletedDataStep>().AnyAsync(s => s.Key == RecordRestrictionMaintenance.JuvenileOnlyNamesStep));
            // Taken away again, so the row below is the rebuild's own.
            await app.JuvenileOnlyNameRecords.Where(j => j.NameId == nameId).ExecuteDeleteAsync();
        }
        await using (var app = Database.CreateAppContext())
            await new RecordRestrictionMaintenance(app).RecomputeAsync(Database.TenantId, CancellationToken.None);
        await using (var app = Database.CreateAppContext())
            Assert.Equal(arrestId, (await app.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == nameId)).RecordId);
    }

    /// <summary>Records the commands a save runs, and runs <c>beforeFirstLock</c> once, just before the first lock on the names table is taken (the records' own locks come first).</summary>
    private sealed class LockWatcher(Func<Task>? beforeFirstLock = null) : DbCommandInterceptor
    {
        public List<(string Sql, object?[] Parameters)> Locks { get; } = [];
        private bool _ran;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("LOCK TABLE", StringComparison.Ordinal) || command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
            {
                Locks.Add((command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => p.Value).ToArray()));
                if (!_ran && beforeFirstLock is not null && command.CommandText.Contains("JuvenileOnlyNameRecords", StringComparison.Ordinal))
                {
                    _ran = true;
                    await beforeFirstLock();
                }
            }
            return result;
        }
    }

    private AppDbContext Watched(LockWatcher watcher) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(watcher).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher());

    private static Name Juvenile(Guid tenant, Guid agency, string last) => new(tenant, agency, NameTypes.Person, last, "SAM", null, null, null,
        DateTime.UtcNow.Date.AddYears(-14), null, null, null, null, null, null, null, null, null, null, null, true, null);

    [PostgresFact]
    public async Task A_save_over_more_names_than_the_lock_limit_takes_the_names_table_instead_of_a_lock_per_name_on_postgres()
    {
        var count = RecordRestrictionStamper.MostRecordLocks + 4;
        var watcher = new LockWatcher();
        await using (var app = Watched(watcher))
        {
            var names = Enumerable.Range(0, count).Select(i => Juvenile(Database.TenantId, Database.AgencyId, $"MANY{i:D4}")).ToList();
            app.Names.AddRange(names);
            await app.SaveChangesAsync();
            watcher.Locks.Clear();
            // One save makes all their arrests.
            app.Arrests.AddRange(names.Select((n, i) => new Arrest(Database.TenantId, Database.AgencyId, n.Id,
                DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified), $"AR-MANY-{i:D4}", null)));
            await app.SaveChangesAsync();
        }

        Assert.Contains(watcher.Locks, l => l.Sql.Contains("\"JuvenileOnlyNameRecords\" IN EXCLUSIVE MODE", StringComparison.Ordinal));
        Assert.DoesNotContain(watcher.Locks, l => l.Sql.Contains("\"JuvenileOnlyNameRecords\" IN ROW EXCLUSIVE MODE", StringComparison.Ordinal));
        // The rows are written all the same.
        Assert.Equal(count.ToString(), Database.Query("SELECT count(DISTINCT \"NameId\") FROM \"JuvenileOnlyNameRecords\"").Single());
    }

    [PostgresFact]
    public async Task A_merge_committed_before_the_lock_is_locked_in_a_second_round_on_postgres()
    {
        var (youngId, _) = await JuvenileArrestAsync();
        Guid retiredId;
        await using (var setup = Database.CreateAppContext())
        {
            var retired = Juvenile(Database.TenantId, Database.AgencyId, "RETIRED");
            setup.Names.Add(retired);
            await setup.SaveChangesAsync();
            retiredId = retired.Id;
        }

        // Another instance merges RETIRED into the name (a separate connection, committed) just before this save locks.
        var watcher = new LockWatcher(async () =>
        {
            await using var other = new NpgsqlConnection(Database.ConnectionString);
            await other.OpenAsync();
            await using var merge = new NpgsqlCommand("UPDATE \"Names\" SET \"MergedIntoNameId\" = @into WHERE \"Id\" = @id", other);
            merge.Parameters.AddWithValue("into", youngId);
            merge.Parameters.AddWithValue("id", retiredId);
            await merge.ExecuteNonQueryAsync();
        });
        await using (var app = Watched(watcher))
        {
            var arrest = new Arrest(Database.TenantId, Database.AgencyId, youngId,
                DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2).AddHours(10), DateTimeKind.Unspecified), "AR-SECOND-ROUND", null);
            app.Arrests.Add(arrest);
            await app.SaveChangesAsync();
        }

        // The record's lock comes first, then the names': the family as read before the merge, then the name it brought in.
        var advisory = watcher.Locks.Where(l => l.Sql.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, advisory.Count);
        Assert.Contains(youngId.GetHashCode(), Assert.IsType<int[]>(advisory[1].Parameters[1]));
        var secondKeys = Assert.IsType<int[]>(advisory[2].Parameters[1]);
        Assert.Contains(retiredId.GetHashCode(), secondKeys);
        Assert.DoesNotContain(youngId.GetHashCode(), secondKeys); // only the names not held already
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
