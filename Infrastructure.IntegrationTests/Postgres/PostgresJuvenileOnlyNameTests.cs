using Infrastructure.IntegrationTests.TestInfrastructure;
using Infrastructure.IntegrationTests.Common;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, D15 (PR 4c, fourth part), on PostgreSQL, which production runs and the pipeline tests do not: the save that
/// makes a juvenile's arrest writes the name's juvenile-only row under the stamper's locks (an advisory lock per name, the
/// table in ROW EXCLUSIVE mode), and the Visibility filter on names and <c>WhereVisibleTo</c> on the name read model, with
/// their record types as an array parameter and their correlated <c>EXISTS</c>, hide the name from a user who does not
/// qualify and holds no part in its record, and show it to one who does. The warrant and order checks on a name look past
/// D15 (roadmap 1.3, decision 6c): a hidden juvenile's warrant and order show on their duplicate as a restricted item.
/// </summary>
public sealed class PostgresJuvenileOnlyNameTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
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
            _numbers.Next("AR-"), null);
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

    [PostgresFact]
    public async Task The_warrant_and_order_checks_on_a_hidden_juveniles_duplicate_look_past_d15_on_postgres()
    {
        var (juvenile, _) = await JuvenileArrestAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        Guid duplicate, warrantId, orderId;
        await using (var app = Database.CreateAppContext())
        {
            Assert.True(await app.JuvenileOnlyNameRecords.AnyAsync(j => j.NameId == juvenile));
            // The same person entered again by someone who could not find them: the same name and date of birth, on no record.
            var again = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "YOUNG", "SAM", null, null, null,
                DateTime.UtcNow.Date.AddYears(-14), null, null, null, null, null, null, null, null, null, null, null, true, null);
            var protectedPerson = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "OLDER", "PAT", null, null, null,
                DateTime.UtcNow.Date.AddYears(-40), null, null, null, null, null, null, null, null, null, null, null, true, null);
            app.Names.AddRange(again, protectedPerson);
            app.NameReadModels.AddRange(NameReadModel.From(again, null), NameReadModel.From(protectedPerson, null));
            var warrant = new WarrantFactory().Create(Database.TenantId, Database.AgencyId, new WarrantDetails
            {
                TypeId = Guid.NewGuid(),
                WarrantNumber = "CPF-JUVENILE",
                IssuingCourtName = "Sample City Municipal Court",
                IssuedOn = today.AddDays(-10),
                ReceivedOn = today.AddDays(-9),
                SubjectNameId = juvenile,
                SubjectNameAsOnWarrant = "YOUNG, SAM",
                Level = WarrantLevel.Misdemeanor,
                Charges = [new(null, "Failure to appear")],
                Extradition = ExtraditionLimit.InStatePickupOnly,
                ExtraditionLimits = "In the county only",
            }, today, Officer);
            app.Warrants.Add(warrant);
            var order = new ProtectionOrderFactory().Create(Database.TenantId, Database.AgencyId, new ProtectionOrderDetails
            {
                TypeId = Guid.NewGuid(),
                IssuingCourtName = "Magistrate, Precinct 2",
                CourtCaseNumber = "MAG-2026-0100",
                IssuedOn = today.AddDays(-1),
                ReceivedOn = today,
                ReceivedFrom = ProtectionOrderSource.Magistrate,
                Parties = [new(null, ProtectionOrderPartyRole.Restrained, juvenile), new(null, ProtectionOrderPartyRole.Protected, protectedPerson.Id)],
                Conditions = [],
                Places = [],
            }, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, today.AddDays(75)), today, Officer);
            app.ProtectionOrders.Add(order);
            await app.SaveChangesAsync();
            (duplicate, warrantId, orderId) = (again.Id, warrant.Id, order.Id);
        }

        string[] reads = [Permissions.NameRead, Permissions.ArrestRead, Permissions.WarrantRead, Permissions.ProtectionOrderRead];
        await using (var outsider = ContextFor(Outsider, reads))
        {
            var tenant = new TestTenantProvider(Database.TenantId, Database.AgencyId);
            var warrants = new GetWarrantsForNameHandlers(outsider, tenant, new Holding(reads));
            var item = Assert.Single((await warrants.Handle(new GetWarrantsForNameQuery(duplicate), CancellationToken.None))!);
            Assert.True(item.Restricted);
            Assert.Null(item.Id);
            var marker = Assert.Single(await warrants.Handle(new GetActiveWarrantsForNamesQuery([duplicate]), CancellationToken.None));
            Assert.Equal((0, true), (marker.ActiveCount, marker.Restricted));

            var orders = new GetProtectionOrdersForNameHandler(outsider, tenant, new Holding(reads));
            var notice = Assert.Single((await orders.Handle(new GetProtectionOrdersForNameQuery(duplicate), CancellationToken.None))!);
            Assert.True(notice.Restricted);
            Assert.Null(notice.Id);
        }

        // A holder of restricted.juvenile finds the juvenile itself, so the duplicate tells them nothing.
        string[] holds = [.. reads, Permissions.RestrictedJuvenile];
        await using (var holder = ContextFor(Outsider, holds))
        {
            var tenant = new TestTenantProvider(Database.TenantId, Database.AgencyId);
            Assert.Empty((await new GetWarrantsForNameHandlers(holder, tenant, new Holding(holds))
                .Handle(new GetWarrantsForNameQuery(duplicate), CancellationToken.None))!);
            Assert.Empty((await new GetProtectionOrdersForNameHandler(holder, tenant, new Holding(holds))
                .Handle(new GetProtectionOrdersForNameQuery(duplicate), CancellationToken.None))!);
            Assert.Equal(warrantId, Assert.Single((await new GetWarrantsForNameHandlers(holder, tenant, new Holding(holds))
                .Handle(new GetWarrantsForNameQuery(juvenile), CancellationToken.None))!).Id);
            Assert.Equal(orderId, Assert.Single((await new GetProtectionOrdersForNameHandler(holder, tenant, new Holding(holds))
                .Handle(new GetProtectionOrdersForNameQuery(juvenile), CancellationToken.None))!).Id);
        }
    }

    private sealed class Holding(string[] held) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => held.Contains(permission);
        public bool IsDemoUser => false;
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
