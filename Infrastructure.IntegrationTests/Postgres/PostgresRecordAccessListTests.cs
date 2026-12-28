using Infrastructure.IntegrationTests.TestInfrastructure;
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
/// test in <c>WhereRestrictionsAllow</c>, an entry a unit's default wrote covering its own category only (PR 4c, third
/// part), and the access list's unique keys and check constraint.
/// </summary>
public sealed class PostgresRecordAccessListTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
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
            Details = new IncidentDetails { IncidentNum = _numbers.Next("26-"), Description = "Sensitive", LocalNum = string.Empty },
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

    /// <summary>An incident marked with <paramref name="categories"/>, with the unit on its list for <paramref name="limitedTo"/> only, as a unit's default writes it.</summary>
    private async Task<Guid> IncidentWithLimitedUnitAsync(RecordRestrictions[] categories, RecordRestrictions limitedTo)
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = _numbers.Next("26-"), Description = "Unit default", LocalNum = string.Empty },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        foreach (var category in categories)
            app.Set<RecordRestriction>().Add(RecordRestriction.Apply(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident,
                incident.Id, category, "Unit default.", Guid.NewGuid(), DateTime.UtcNow));
        app.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUnitDefault(
            Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incident.Id, Unit, limitedTo, Guid.NewGuid(), DateTime.UtcNow));
        await app.SaveChangesAsync();
        return incident.Id;
    }

    [PostgresFact]
    public async Task A_units_place_written_by_its_default_covers_its_members_past_that_category_only_on_postgres()
    {
        // PR 4c, third part: the filter's nested EXISTS and its bitwise NOT, on PostgreSQL.
        var sensitiveOnly = await IncidentWithLimitedUnitAsync([RecordRestrictions.Sensitive], RecordRestrictions.Sensitive);
        var alsoInternal = await IncidentWithLimitedUnitAsync([RecordRestrictions.Sensitive, RecordRestrictions.Internal], RecordRestrictions.Sensitive);

        await using var covered = ContextFor(Unit);
        Assert.Equal([sensitiveOnly],
            await covered.Incidents.Where(i => i.Id == sensitiveOnly || i.Id == alsoInternal).Select(i => i.Id).ToListAsync());
    }

    /// <summary>Roadmap 1.20 PR 7a (3.3 D18; the finding on #509): no list, no part taken and no other permission opens a sealed record.</summary>
    [PostgresFact]
    public async Task Only_the_custodians_permission_opens_a_sealed_record_on_postgres()
    {
        var sealedId = await SensitiveIncidentAsync(unitListed: true);
        var openId = await SensitiveIncidentAsync(unitListed: true);
        await using (var app = Database.CreateAppContext())
        {
            app.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUser(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, sealedId, Officer, Guid.NewGuid(), DateTime.UtcNow));
            await app.SaveChangesAsync();
            var mark = await app.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == sealedId);
            mark.Set(mark.Flags | RecordRestrictions.Sealed, DateTime.UtcNow);
            await app.SaveChangesAsync();
            Assert.Equal(RecordRestrictions.Sensitive | RecordRestrictions.Sealed,
                (await app.Set<RestrictedRecord>().AsNoTracking().SingleAsync(r => r.RecordId == sealedId)).Flags);
            Assert.True(await app.Set<RecordAccessGrant>().IgnoreQueryFilters().AnyAsync(g => g.RecordId == sealedId && g.UserId == Officer));
        }

        async Task<List<Guid>> SeenAsync(Func<string, bool> holds)
        {
            var access = RecordAccess.For(Database.AgencyId, Officer, holds, () => [Unit]);
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher(), recordAccess: new FixedAccess(access));
            return await db.Incidents.Where(i => i.Id == sealedId || i.Id == openId).Select(i => i.Id).ToListAsync();
        }

        Assert.Equal([openId], await SeenAsync(p => p == Permissions.IncidentRead));
        Assert.Equal([openId], await SeenAsync(p => p != Permissions.RestrictedSealed));
        Assert.Equal(new[] { sealedId, openId }.Order(), (await SeenAsync(p => p is Permissions.IncidentRead or Permissions.RestrictedSealed)).Order());
    }

    [PostgresFact]
    public async Task A_report_number_taken_in_a_save_that_carries_a_units_default_is_not_answered_as_a_restriction_race_on_postgres()
    {
        // Round 2 of review: PostgreSQL reports every entry of the batch, the ledger and list rows of the default included,
        // so the violated key's table decides. Only the restriction tables' own keys are a race to retry.
        var number = _numbers.Next("26-DUP");
        Incident New() => new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, Description = "Taken", LocalNum = string.Empty },
        });
        await using (var app = Database.CreateAppContext())
        {
            app.Incidents.Add(New());
            await app.SaveChangesAsync();
        }

        await using (var app = Database.CreateAppContext())
        {
            var second = New();
            app.Incidents.Add(second);
            app.Set<RecordRestriction>().Add(RecordRestriction.Apply(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident,
                second.Id, RecordRestrictions.Sensitive, "Default of unit Vice: informants.", Guid.NewGuid(), DateTime.UtcNow));
            app.Set<RecordAccessListEntry>().Add(RecordAccessListEntry.ForUnitDefault(Database.TenantId, Database.AgencyId,
                RestrictableRecordTypes.Incident, second.Id, Unit, RecordRestrictions.Sensitive, Guid.NewGuid(), DateTime.UtcNow));

            // Nor a conflict to retry: the number is somebody else's (roadmap 3.10).
            var refused = await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() => app.SaveChangesAsync());
            Assert.Equal("incident.number.taken", refused.Code);
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
