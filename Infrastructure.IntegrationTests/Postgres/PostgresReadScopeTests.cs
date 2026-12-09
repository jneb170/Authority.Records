using Infrastructure.IntegrationTests.TestInfrastructure;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, PR 5 (first part), on PostgreSQL, which production runs and the pipeline tests do not: a read held at a
/// scope narrower than agency narrows the aggregates' Visibility filter (the scope as a parameter, the user's units as an
/// array, the grants as a correlated <c>EXISTS</c>), <c>WhereVisibleTo</c> on the read model, and D15's juvenile-only names,
/// whose record's owning unit is looked up in the arrest read model.
/// </summary>
public sealed class PostgresReadScopeTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
    private readonly PostgresTestDatabase? _database;

    public PostgresReadScopeTests()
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

    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>An arrest of a fresh person, owned by <paramref name="unit"/>, with its read-model row.</summary>
    private async Task<(Guid ArrestId, Guid NameId)> ArrestAsync(Guid? unit, int age = 35)
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "SCOPE" + Guid.NewGuid().ToString("N")[..6], "PAT",
            null, null, null, DateTime.UtcNow.Date.AddYears(-age).AddDays(-10), null, null, null, null, null, null, null, null, null, null, null, true, null);
        app.Names.Add(name);
        // This context dispatches no events, so the read-model rows are written here, as the projections write them.
        app.NameReadModels.Add(NameReadModel.From(name, null));
        await app.SaveChangesAsync();
        var arrest = new Arrest(Database.TenantId, Database.AgencyId, name.Id,
            DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified),
            _numbers.Next("AR-"), null);
        if (unit is { } owning)
            ((IUnitOwned)arrest).StampOwningUnit(owning);
        app.Arrests.Add(arrest);
        await app.SaveChangesAsync();
        app.ArrestReadModels.Add(ArrestReadModel.From(arrest, null));
        await app.SaveChangesAsync();
        return (arrest.Id, name.Id);
    }

    private AppDbContext ContextFor(PermissionScope arrestScope, params string[] permissions) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, Officer, permissions.Contains, null,
            p => !permissions.Contains(p) ? null : p == Permissions.ArrestRead ? arrestScope : PermissionScope.Agency,
            // Officer works North, in a division that holds North and South.
            () => new ScopeUnits(true, [North], [North, South]))));

    [PostgresFact]
    public async Task A_read_at_a_narrower_scope_narrows_the_filter_the_read_model_and_the_juvenile_only_names_on_postgres()
    {
        var (inNorth, _) = await ArrestAsync(North);
        var (inSouth, _) = await ArrestAsync(South);
        var (unowned, _) = await ArrestAsync(null);
        var (assigned, _) = await ArrestAsync(South);
        var (juvenile, juvenileName) = await ArrestAsync(South, age: 14);
        await using (var app = Database.CreateAppContext())
        {
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Arrest,
                assigned, Officer, RecordAccessReason.Investigator, DateTime.UtcNow));
            // The officer took part in the juvenile's arrest: the restriction lets them past, the scope decides.
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Arrest,
                juvenile, Officer, RecordAccessReason.Contributor, DateTime.UtcNow));
            await app.SaveChangesAsync();
            Assert.True(await app.JuvenileOnlyNameRecords.AnyAsync(j => j.NameId == juvenileName && j.RecordId == juvenile));
        }

        string[] reads = [Permissions.ArrestRead, Permissions.NameRead];
        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Agency] = [inNorth, inSouth, unowned, assigned, juvenile],
            [PermissionScope.Division] = [inNorth, inSouth, unowned, assigned, juvenile],
            [PermissionScope.Unit] = [inNorth, unowned, assigned],
            [PermissionScope.Assigned] = [assigned],
            [PermissionScope.Own] = [],
        };
        var all = new[] { inNorth, inSouth, unowned, assigned, juvenile };
        foreach (var (scope, seen) in expected)
        {
            await using var officer = ContextFor(scope, reads);
            var byFilter = await officer.Arrests.Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            var byReadModel = await officer.ArrestReadModels.WhereVisibleTo(officer.Access).Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            Assert.Equal(seen.Order(), byFilter.Order());
            Assert.Equal(seen.Order(), byReadModel.Order());

            // The juvenile's name shows only through a record the officer may see: their arrest, within the scope.
            var nameShown = seen.Contains(juvenile);
            Assert.Equal(nameShown, await officer.Names.AnyAsync(n => n.Id == juvenileName));
            Assert.Equal(nameShown, await officer.NameReadModels.WhereVisibleTo(officer.Access).AnyAsync(n => n.Id == juvenileName));
        }
    }

    /// <summary>An open incident owned by <paramref name="incidentUnit"/> with its read model and a case assigned to <paramref name="caseUnit"/>.</summary>
    private async Task<Guid> CaseAsync(Guid? incidentUnit, Guid? caseUnit)
    {
        await using var app = Database.CreateAppContext();
        var incident = new Modules.Records.Domain.Factories.IncidentFactory().Create(new Modules.Records.Domain.Factories.CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "CS-" + Guid.NewGuid().ToString("N")[..8], LocalNum = "", Description = "Test", CFSNum = "" },
        });
        if (incidentUnit is { } owning)
            ((IUnitOwned)incident).StampOwningUnit(owning);
        app.Incidents.Add(incident);
        app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
        await app.SaveChangesAsync();
        app.IncidentReadModels.Add(IncidentReadModel.From(incident, 0, 0));
        await app.SaveChangesAsync();
        var theCase = Modules.Records.Domain.Factories.CaseFactory.Open(incident, Officer, DateTime.UtcNow);
        if (caseUnit is { } unit)
            theCase.Assign(Guid.NewGuid(), unit, null, Officer, DateTime.UtcNow);
        app.Cases.Add(theCase);
        await app.SaveChangesAsync();
        return theCase.Id;
    }

    [PostgresFact]
    public async Task A_case_follows_its_assigned_unit_else_its_incidents_unit_at_unit_and_division_scope_on_postgres()
    {
        var byIncidentNorth = await CaseAsync(North, null);       // no assigned unit: its incident's unit (North)
        var byIncidentSouth = await CaseAsync(South, null);       // its incident's unit is South
        var assignedNorth = await CaseAsync(South, North);        // the assigned unit wins over the incident's
        var assignedSouth = await CaseAsync(North, South);        // assigned to South although the incident is North's
        var noUnit = await CaseAsync(null, null);                 // no unit anywhere: everyone in scope sees it (D9)
        var all = new[] { byIncidentNorth, byIncidentSouth, assignedNorth, assignedSouth, noUnit };

        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Agency] = all,
            [PermissionScope.Division] = all,
            [PermissionScope.Unit] = [byIncidentNorth, assignedNorth, noUnit],
            [PermissionScope.Own] = [],
        };
        foreach (var (scope, seen) in expected)
        {
            await using var officer = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher(),
                recordAccess: new FixedAccess(RecordAccess.For(
                    Database.AgencyId, Officer, p => p is Permissions.CaseRead or Permissions.IncidentRead, null,
                    p => p == Permissions.CaseRead ? scope : PermissionScope.Agency,
                    () => new ScopeUnits(true, [North], [North, South]))));
            var found = await officer.Cases.Where(c => all.Contains(c.Id)).Select(c => c.Id).ToListAsync();
            Assert.Equal(seen.Order(), found.Order());
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
