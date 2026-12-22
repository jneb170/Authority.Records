using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Reports;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The report facts on PostgreSQL (roadmap 1.21 PR 3), which the flow tests run on SQLite: every period grouping
/// translates and agrees with the rule in memory (D3), and the worker's fill, its refresh comparison, its expansions and
/// the visibility semi-join (D10) all run against the real server.
/// </summary>
public sealed class PostgresReportFactsTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresReportFactsTests()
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

    [PostgresFact]
    public async Task Every_grouping_translates_on_postgres_and_agrees_with_the_rule_in_memory()
    {
        await ReportPeriodGroupingCheck.AssertEveryGroupingAsync(Database.CreateAppContext, Database.TenantId, Database.AgencyId);
    }

    [PostgresFact]
    public async Task The_fill_the_refresh_and_the_visibility_semi_join_run_on_postgres()
    {
        var context = new Editor(Guid.NewGuid());
        Guid incidentId, draftId, juvenileId, arrestId, locationId;
        await using (var app = Database.CreateAppContext())
        {
            var location = new LocationFactory().Create(Database.TenantId, "Congress", "Austin", streetNumber: "1234", zip: "78701");
            app.Locations.Add(location);
            locationId = location.Id;

            var incident = NewIncident("26-000101");
            incident.SetLocation(location.Id, context);
            incident.AddOffense("13B", new IncidentOffenseDetails
            {
                AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20",
                Weapons = [new NibrsWeapon("40")],
            }, context);
            app.Incidents.Add(incident);
            app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            app.Entry(incident).Property(i => i.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-1);
            incidentId = incident.Id;

            var juvenile = NewIncident("26-000103");
            app.Incidents.Add(juvenile);
            app.Entry(juvenile).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            app.Entry(juvenile).Property(i => i.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-1);
            juvenileId = juvenile.Id;

            var draft = NewIncident("26-000102");
            app.Incidents.Add(draft);
            app.Entry(draft).Property(i => i.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-1);
            draftId = draft.Id;

            var arrest = new Arrest(Database.TenantId, Database.AgencyId, null, new DateTime(2026, 6, 16, 10, 0, 0), "AR-26-101", null);
            app.Arrests.Add(arrest);
            app.Entry(arrest).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            app.Entry(arrest).Property(a => a.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-1);
            arrestId = arrest.Id;

            // A catalog row whose crime-against value is longer than any NIBRS one: the fact columns copy it whole.
            var charge = Charge.FromDpsList(Database.TenantId, Database.AgencyId, "13990001", "ROBBERY", "F2", "29.02", OffenseLevel.SecondDegreeFelony, 1, new DateOnly(2019, 9, 1));
            app.Charges.Add(charge);
            app.Entry(charge).Property(c => c.CrimeAgainst).CurrentValue = "Person, Property, Society";
            await app.SaveChangesAsync();
            app.IncidentArrestLinks.Add(new IncidentArrestLink(Database.TenantId, incidentId, arrestId, context.UserId));
            app.ArrestChargeLinks.Add(new ArrestChargeLink(Database.TenantId, arrestId, charge.Id, context.UserId));
            await app.SaveChangesAsync();
            // Restricted as the persistence layer records it, in a save of its own: a save of the incident itself
            // recomputes its restrictions from its people.
            app.Set<RestrictedRecord>().Add(new RestrictedRecord(juvenileId, Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }

        // The first pass after a start refreshes, and finds the agency by its records (this database has no settings rows).
        var first = await PassAsync(refresh: true);
        Assert.Equal(1, first.FirstFillsStarted);
        Assert.Empty(first.Failures);
        Assert.Equal(1, first.FirstFillsCompleted);

        await using (var app = Database.CreateAppContext())
        {
            Assert.Equal(ReportFactsStatus.Ready, await ReportFactsReadiness.ReadAsync(app, Database.AgencyId, default));
            var fact = await app.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == incidentId);
            Assert.Equal((incidentId, "78701", "1200 block of Congress"), (fact.IncidentId, fact.AreaZip, fact.HundredBlock));
            Assert.Equal("13B", (await app.OffenseFacts.IgnoreQueryFilters().SingleAsync()).OffenseCode);
            Assert.Equal(arrestId, (await app.ClearanceFacts.IgnoreQueryFilters().SingleAsync()).SourceId);
            Assert.Equal("Person, Property, Society", (await app.ArrestChargeFacts.IgnoreQueryFilters().SingleAsync()).CrimeAgainst);
            Assert.False(await app.IncidentFacts.IgnoreQueryFilters().AnyAsync(f => f.IncidentId == draftId));

            // The semi-join with the aggregates' visible sets, as a reader of everything in the agency.
            var access = RecordAccess.AllOf(Database.AgencyId);
            using (SystemAccess.Begin())
            {
                // A reader of everything sees the juvenile-restricted incident too.
                Assert.Equal(new[] { incidentId, juvenileId }.Order(), (await app.IncidentFacts.WhereVisibleTo(app, access).Select(f => f.IncidentId).ToListAsync()).Order());
                Assert.Single(await app.ClearanceFacts.WhereVisibleTo(app, access).ToListAsync());
                Assert.Single(await app.ArrestFacts.WhereArrestVisibleTo(app, access).ToListAsync());
                Assert.Empty(await app.CaseFacts.WhereVisibleTo(app, access).ToListAsync());
            }
            Assert.Empty(await app.IncidentFacts.WhereVisibleTo(app, RecordAccess.AllOf(Guid.NewGuid())).ToListAsync());

            // An officer, outside system mode: the restriction and grant subqueries run on PostgreSQL, and the facts
            // admit exactly the incidents the aggregate's rule admits.
            var officer = RecordAccess.For(Database.AgencyId, Guid.NewGuid(), p => p is Permissions.IncidentRead or Permissions.ArrestRead)
                .WithRestrictionSources(app.RestrictedRecords, app.RecordAccessGrants);
            var counted = await app.IncidentFacts.WhereVisibleTo(app, officer).Select(f => f.IncidentId).ToListAsync();
            var listed = await app.Incidents.WhereVisibleTo(officer).Where(i => i.Status != RecordStatus.Draft).Select(i => i.Id).ToListAsync();
            Assert.Equal(listed.Order(), counted.Order());
            Assert.Contains(incidentId, counted);
            Assert.DoesNotContain(juvenileId, counted);
            Assert.Single(await app.ClearanceFacts.WhereVisibleTo(app, officer).ToListAsync());
        }

        // A record that moved without its projection, and a location queued: the refresh compares, the worker expands.
        await using (var app = Database.CreateAppContext())
        {
            await app.IncidentFacts.IgnoreQueryFilters().Where(f => f.IncidentId == incidentId).ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, -1));
            app.ReportFactsQueue.Add(new ReportFactsQueueEntry(Database.TenantId, Guid.Empty, ReportFactRecordTypes.Location, locationId, DateTime.UtcNow.AddSeconds(-1)));
            await app.SaveChangesAsync();
        }
        var refresh = await PassAsync(refresh: true);
        Assert.Equal(1, refresh.RecordsQueuedByRefresh);
        Assert.Empty(refresh.Failures);
        await using (var app = Database.CreateAppContext())
        {
            Assert.False(await app.ReportFactsQueue.IgnoreQueryFilters().AnyAsync());
            Assert.NotEqual(-1, (await app.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == incidentId)).SourceVersion);
        }
        Assert.Equal(0, (await PassAsync(refresh: true)).RecordsQueuedByRefresh);
    }

    private async Task<ReportFactsPass> PassAsync(bool refresh)
    {
        await using var app = Database.CreateAppContext();
        return await ReportFactsWork.RunAsync(app, Database.TenantId, DateTime.UtcNow, refresh, default);
    }

    private Incident NewIncident(string number) =>
        new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Test", CFSNum = "" },
        });

    private sealed class Editor(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
