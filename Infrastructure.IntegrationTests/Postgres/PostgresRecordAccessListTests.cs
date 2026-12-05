using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, PR 4c, on PostgreSQL, which production runs and the pipeline tests do not: the Visibility filter's third
/// <c>EXISTS</c> (a unit on the record's access list, against the user's covering units as an array parameter), the same
/// test in <c>WhereRestrictionsAllow</c>, and the access list's unique keys and check constraint.
/// </summary>
public sealed class PostgresRecordAccessListTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresRecordAccessListTests()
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

    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();

    private async Task<Guid> SensitiveIncidentAsync(bool unitListed)
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-" + Random.Shared.Next(100000, 999999), Description = "Sensitive", LocalNum = string.Empty },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        // Marked through the ledger, as a person marks it: the stamper works out the flags in the save, under its lock.
        app.Set<RecordRestriction>().Add(RecordRestriction.Apply(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident,
            incident.Id, RecordRestrictions.Sensitive, "Under review.", Guid.NewGuid(), DateTime.UtcNow));
        if (unitListed)
            app.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUnit(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incident.Id, Unit, Guid.NewGuid(), DateTime.UtcNow));
        await app.SaveChangesAsync();
        Assert.Equal(RecordRestrictions.Sensitive, (await app.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == incident.Id)).Flags);
        return incident.Id;
    }

    private AppDbContext ContextFor(params Guid[] coveringUnits) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, Officer, p => p is Permissions.IncidentRead, () => coveringUnits)));

    [PostgresFact]
    public async Task A_unit_on_the_access_list_shows_the_record_to_the_users_it_covers_on_postgres()
    {
        var listed = await SensitiveIncidentAsync(unitListed: true);
        var unlisted = await SensitiveIncidentAsync(unitListed: false);

        await using (var covered = ContextFor(Guid.NewGuid(), Unit))
        {
            Assert.True(await covered.Incidents.AnyAsync(i => i.Id == listed));
            Assert.False(await covered.Incidents.AnyAsync(i => i.Id == unlisted));
            Assert.Equal([listed], await covered.Incidents.Select(i => i.Id).Where(id => id == listed || id == unlisted).ToListAsync());
        }

        await using (var elsewhere = ContextFor(Guid.NewGuid()))
            Assert.False(await elsewhere.Incidents.AnyAsync(i => i.Id == listed));
        await using (var unassigned = ContextFor())
            Assert.False(await unassigned.Incidents.AnyAsync(i => i.Id == listed));
    }

    [PostgresFact]
    public async Task The_access_list_takes_each_user_and_unit_once_and_one_of_them_per_row_on_postgres()
    {
        var incidentId = await SensitiveIncidentAsync(unitListed: true);

        await using (var app = Database.CreateAppContext())
        {
            app.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUnit(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incidentId, Unit, Guid.NewGuid(), DateTime.UtcNow));
            // A unit twice on one list is the race of two people changing it at once: a conflict, not a fault.
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => app.SaveChangesAsync());
        }

        // Neither a user nor a unit, or both, is refused by the check constraint.
        await using (var app = Database.CreateAppContext())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => app.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"RecordAccessListEntries\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"RecordType\", \"RecordId\", \"UserId\", \"UnitId\", \"AddedBy\", \"AddedAtUtc\") " +
                "VALUES ({0}, {1}, {2}, 'Incident', {3}, NULL, NULL, {4}, now())",
                Guid.NewGuid(), Database.TenantId, Database.AgencyId, incidentId, Guid.NewGuid()));
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
