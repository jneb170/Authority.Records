using Infrastructure.IntegrationTests.TestInfrastructure;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, PR 5 (second part), on PostgreSQL, which production runs and the pipeline tests do not: a restricted-access
/// permission held at unit or division scope qualifies on the records owned within the user's unit or division subtree, or by
/// none, through the aggregates' Visibility filter (the record's own unit; the categories as parameters, the subtrees as
/// arrays), <c>WhereVisibleTo</c> on the read model (its own unit), the restriction test that looks the unit up in the read
/// model by the restricted record's type, and D15's juvenile-only names (looked up the same way in the filter on names). A
/// restricted case is covered by its incident's unit, looked up, or by the unit it is assigned to (owner, 6 December 2026).
/// </summary>
public sealed class PostgresRestrictedScopeTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
    private readonly PostgresTestDatabase? _database;

    public PostgresRestrictedScopeTests()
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
    private static readonly Guid Vice = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>An arrest of a 14-year-old, owned by <paramref name="unit"/>, with its read-model row: Juvenile, and the name juvenile-only.</summary>
    private async Task<(Guid ArrestId, Guid NameId)> JuvenileArrestAsync(Guid? unit)
    {
        await using var app = Database.CreateAppContext();
        var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "SCOPE" + Guid.NewGuid().ToString("N")[..6], "PAT",
            null, null, null, DateTime.UtcNow.Date.AddYears(-14).AddDays(-10), null, null, null, null, null, null, null, null, null, null, null, true, null);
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

    private AppDbContext ContextFor(PermissionScope? juvenileScope) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
        new TestTenantProvider(Database.TenantId, Database.AgencyId),
        new TestDomainEventDispatcher(),
        recordAccess: new FixedAccess(RecordAccess.For(
            Database.AgencyId, Officer, p => p is Permissions.ArrestRead or Permissions.NameRead || (p == Permissions.RestrictedJuvenile && juvenileScope is not null),
            null,
            p => p == Permissions.RestrictedJuvenile ? juvenileScope : PermissionScope.Agency,
            // Officer works North, in a division that holds North and South; Vice is another division's.
            () => new ScopeUnits(true, [North], [North, South]))));

    [PostgresFact]
    public async Task A_restricted_grant_at_a_narrower_scope_qualifies_only_within_it_on_postgres()
    {
        var (inNorth, northName) = await JuvenileArrestAsync(North);
        var (inSouth, southName) = await JuvenileArrestAsync(South);
        var (inVice, viceName) = await JuvenileArrestAsync(Vice);
        var (unowned, unownedName) = await JuvenileArrestAsync(null);
        await using (var app = Database.CreateAppContext())
            Assert.Equal(4, await app.RestrictedRecords.CountAsync(r => (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0));

        var all = new[] { inNorth, inSouth, inVice, unowned };
        var nameOf = new Dictionary<Guid, Guid> { [inNorth] = northName, [inSouth] = southName, [inVice] = viceName, [unowned] = unownedName };
        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Agency] = [inNorth, inSouth, inVice, unowned],
            [PermissionScope.Division] = [inNorth, inSouth, unowned],
            [PermissionScope.Unit] = [inNorth, unowned],
        };
        foreach (var (scope, seen) in expected.Select(e => ((PermissionScope?)e.Key, e.Value)).Append((null, [])))
        {
            await using var officer = ContextFor(scope);
            var access = officer.Access;
            var byFilter = await officer.Arrests.Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            var byReadModel = await officer.ArrestReadModels.WhereVisibleTo(access).Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            // The restriction test that looks the record's unit up by its type, as involvements, NIBRS reports and names use it.
            var byLookup = await officer.ArrestReadModels.WhereRestrictionsAllow(access, a => a.Id).Where(a => all.Contains(a.Id)).Select(a => a.Id).ToListAsync();
            Assert.Equal(seen.Order(), byFilter.Order());
            Assert.Equal(seen.Order(), byReadModel.Order());
            Assert.Equal(seen.Order(), byLookup.Order());

            // Each juvenile's name shows only through a record the officer may see.
            var names = nameOf.Values.ToList();
            var namesByFilter = await officer.Names.Where(n => names.Contains(n.Id)).Select(n => n.Id).ToListAsync();
            var namesByReadModel = await officer.NameReadModels.WhereVisibleTo(access).Where(n => names.Contains(n.Id)).Select(n => n.Id).ToListAsync();
            var shown = seen.Select(id => nameOf[id]).Order().ToList();
            Assert.Equal(shown, namesByFilter.Order());
            Assert.Equal(shown, namesByReadModel.Order());
        }
    }

    /// <summary>
    /// A Sensitive incident (or one marked <paramref name="mark"/>) owned by <paramref name="incidentUnit"/>, with its read model, and its case assigned to
    /// <paramref name="caseUnit"/> (unassigned when null), with the case's read model.
    /// </summary>
    private async Task<Guid> SensitiveCaseAsync(Guid? incidentUnit, Guid? caseUnit, RecordRestrictions mark = RecordRestrictions.Sensitive)
    {
        await using var app = Database.CreateAppContext();
        var incident = new Modules.Records.Domain.Factories.IncidentFactory().Create(new Modules.Records.Domain.Factories.CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = _numbers.Next("RC-"), LocalNum = "", Description = "Test", CFSNum = "" },
        });
        if (incidentUnit is { } owning)
            ((IUnitOwned)incident).StampOwningUnit(owning);
        app.Incidents.Add(incident);
        app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
        await app.SaveChangesAsync();
        app.IncidentReadModels.Add(IncidentReadModel.From(incident, 0, 0));
        app.Set<RestrictedRecord>().Add(new RestrictedRecord(incident.Id, Database.TenantId, Database.AgencyId,
            RestrictableRecordTypes.Incident, mark, DateTime.UtcNow));
        var theCase = Modules.Records.Domain.Factories.CaseFactory.Open(incident, Officer, DateTime.UtcNow);
        if (caseUnit is { } unit)
            theCase.Assign(Guid.NewGuid(), unit, null, Officer, DateTime.UtcNow);
        app.Cases.Add(theCase);
        await app.SaveChangesAsync();
        app.CaseReadModels.Add(CaseReadModel.From(theCase,
            new CaseIncident(incident.Id, incident.RecordNumber, incident.IncidentNum, "Test", null, false), CaseProgress.None));
        await app.SaveChangesAsync();
        return theCase.Id;
    }

    [PostgresFact]
    public async Task A_restricted_case_is_covered_by_its_incidents_unit_or_the_unit_it_is_assigned_to_on_postgres()
    {
        var incidentNorth = await SensitiveCaseAsync(North, null);       // its incident's unit
        var assignedNorth = await SensitiveCaseAsync(Vice, North);       // the unit it is assigned to
        var assignedSouth = await SensitiveCaseAsync(Vice, South);       // in the officer's division, not their unit
        var assignedVice = await SensitiveCaseAsync(Vice, Vice);         // neither
        var unassigned = await SensitiveCaseAsync(Vice, null);           // its incident's unit alone
        var incidentNone = await SensitiveCaseAsync(null, Vice);         // an incident of no unit is covered by every subtree (D9)
        var all = new[] { incidentNorth, assignedNorth, assignedSouth, assignedVice, unassigned, incidentNone };

        var expected = new Dictionary<PermissionScope, Guid[]>
        {
            [PermissionScope.Agency] = all,
            [PermissionScope.Division] = [incidentNorth, assignedNorth, assignedSouth, incidentNone],
            [PermissionScope.Unit] = [incidentNorth, assignedNorth, incidentNone],
        };
        foreach (var (scope, seen) in expected.Select(e => ((PermissionScope?)e.Key, e.Value)).Append((null, [])))
        {
            await using var officer = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher(),
                recordAccess: new FixedAccess(RecordAccess.For(
                    Database.AgencyId, Officer,
                    p => p is Permissions.CaseRead or Permissions.IncidentRead || (p == Permissions.RestrictedSensitive && scope is not null),
                    null,
                    p => p == Permissions.RestrictedSensitive ? scope : PermissionScope.Agency,
                    () => new ScopeUnits(true, [North], [North, South]))));
            var byFilter = await officer.Cases.Where(c => all.Contains(c.Id)).Select(c => c.Id).ToListAsync();
            var byReadModel = await officer.CaseReadModels.WhereVisibleTo(officer.Access).Where(c => all.Contains(c.Id)).Select(c => c.Id).ToListAsync();
            Assert.Equal(seen.Order(), byFilter.Order());
            Assert.Equal(seen.Order(), byReadModel.Order());
        }
    }

    /// <summary>
    /// 3.3 D15: a report under an order of nondisclosure and its case, through the same filters: open to every reader at the default,
    /// and at <c>PermissionOnly</c> closed to whoever lacks the permission, the case's own investigator included. The line an internal
    /// print carries is read here too.
    /// </summary>
    [PostgresFact]
    public async Task A_record_under_an_order_of_nondisclosure_is_open_to_every_reader_or_to_the_permission_alone_on_postgres()
    {
        var caseId = await SensitiveCaseAsync(North, North, RecordRestrictions.Nondisclosed);
        Guid incidentId, investigator;
        await using (var app = Database.CreateAppContext())
        {
            (incidentId, investigator) = await app.Cases.Where(c => c.Id == caseId).Select(c => new ValueTuple<Guid, Guid>(c.IncidentId, c.PrimaryInvestigatorUserId!.Value)).SingleAsync();
            var kind = CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!;
            var order = CourtOrder.Log(Database.TenantId, Database.AgencyId, 2026, 901, kind,
                new CourtOrderDetails("County Court", "ND-1", "Example", null, null, "A Petitioner", null, null, false),
                new CourtOrderReceipt(new DateOnly(2026, 12, 10), CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
                [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, new DateOnly(2026, 12, 12), Officer, DateTime.UtcNow);
            order.AddScopeLine(CourtOrders.IncidentRecord, incidentId, null, CourtOrders.Restrict, Guid.NewGuid(), null, null, Officer, DateTime.UtcNow);
            app.Add(order);
            app.Entry(order.ScopeLines.Single()).Property(nameof(CourtOrderScopeLine.DoneAtUtc)).CurrentValue = DateTime.UtcNow;
            await app.SaveChangesAsync();
        }

        foreach (var (permissionOnly, holds, sees) in new[] { (false, false, true), (true, false, false), (true, true, true) })
        {
            await using var reader = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher(),
                recordAccess: new FixedAccess(RecordAccess.For(
                    Database.AgencyId, investigator,
                    p => p is Permissions.CaseRead or Permissions.IncidentRead || (p == Permissions.RestrictedNondisclosure && holds),
                    nondisclosureByPermissionOnly: () => permissionOnly)));
            var access = reader.Access;
            Assert.Equal(sees, await reader.Incidents.AnyAsync(i => i.Id == incidentId));
            Assert.Equal(sees, await reader.IncidentReadModels.WhereVisibleTo(access).AnyAsync(i => i.Id == incidentId));
            Assert.Equal(sees, await reader.Cases.AnyAsync(c => c.Id == caseId));
            Assert.Equal(sees, await reader.CaseReadModels.WhereVisibleTo(access).AnyAsync(c => c.Id == caseId));
            var line = await NondisclosureMarking.ForRecordAsync(reader, caseId, default);
            Assert.Equal(sees, line is not null);
            if (sees)
                Assert.Contains(CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!.Authority!, line);
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}
