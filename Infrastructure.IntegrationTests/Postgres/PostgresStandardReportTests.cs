using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The standard reports, their drill-down, the daily activity report and the analytics tiles and map on PostgreSQL
/// (roadmap 1.21 PR 4), which <c>StandardReportTests</c> counts by hand on SQLite: every report runs with every choice it
/// offers, over facts the worker built from real records, and every query translates on the real server (D35).
/// </summary>
public sealed class PostgresStandardReportTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresStandardReportTests()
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
    public async Task Every_report_and_choice_runs_and_drills_down_on_postgres()
    {
        var layer = new ReportAreaLayer(await SeedAsync(), "Beats");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var year = new ReportParameters { From = today.AddDays(-364), To = today, Comparison = ReportComparison.Both };

        var offenses = await RunAsync(StandardReports.Offenses, year with { Columns = ReportDimensions.None });
        Assert.Equal(2m, offenses.Total!.Cells.Single().Value);

        var runs = 0;
        // With the agency's beats among the choices, as the catalog offers them (roadmap 1.12, D24).
        foreach (var report in StandardReports.All.Select(r => r.With([layer])))
        {
            foreach (var rows in report.Rows)
            foreach (var columns in report.Columns)
            foreach (var measure in report.Measures)
            {
                var parameters = year with { Rows = rows.Key, Columns = columns.Key, Measure = measure.Key };
                var result = await RunAsync(report.Key, parameters);
                runs++;
                foreach (var shown in result.Measures)
                {
                    var definition = ReportMeasures.Get(shown.Key);
                    var part = definition.Kind == MeasureKind.Rate ? ReportCellPart.Denominator : (ReportCellPart?)null;
                    var rowsOfCell = await DrillAsync(report.Key, parameters, shown.Key, part);
                    var total = result.Total?.Cells.First(c => c.Measure == shown.Key && (c.Column is null or ReportTable.TotalColumn));
                    if (definition.Kind is MeasureKind.Count or MeasureKind.DistinctCount)
                        Assert.Equal(total?.Value, rowsOfCell.TotalCount);
                }
            }
            foreach (var split in report.Splits)
                await RunAsync(report.Key, year with { Split = split.Key, Columns = ReportDimensions.None });
            foreach (var basis in report.DateBases)
                await RunAsync(report.Key, year with { DateBasis = basis });
        }
        Assert.True(runs > 20);

        foreach (var grouping in Enum.GetValues<ReportPeriodGrouping>())
            await RunAsync(StandardReports.Offenses, year with { Grouping = grouping, Rows = ReportDimensions.Code });
        // The area is found through the incident's location, which the reader may read (FactRows.WhereAreas' subquery).
        Assert.Equal(1m, (await RunAsync(StandardReports.Offenses, year with { Areas = ["78701"], Codes = ["13B"], OwningUnitIds = [] }))
            .Total!.Cells[^1].Value);
        await RunAsync(StandardReports.Clearance, year with { Columns = ReportDimensions.Period });

        var byBeat = await RunAsync(StandardReports.Offenses, year with { Rows = layer.Key, Columns = ReportDimensions.None });
        Assert.Equal([("A7", "a7 (Downtown)", 2m), (ReportLabels.NoLocation, "No location", 0m)],
            byBeat.Rows.Select(r => (r.Key, r.Label, r.Cells.Single().Value ?? 0m)));
        Assert.Equal(2m, (await RunAsync(StandardReports.Offenses, year with { Columns = ReportDimensions.None, AreaLayerId = layer.Id, Areas = ["a7"] }))
            .Total!.Cells.Single().Value);
        await using (var app = Database.CreateAppContext())
            Assert.Contains((await new GetReportCatalogHandler(app, Reader, Tenant).Handle(new GetReportCatalogQuery(), default)).Standard,
                r => r.AreaLayers.Any(l => l.Id == layer.Id));

        await using (var app = Database.CreateAppContext())
        {
            var daily = await new GetDailyActivityHandler(app, Tenant, Reader, new AllModules(), Users)
                .Handle(new GetDailyActivityQuery(today), default);
            Assert.Single(daily.Incidents!);
            var window = await new GetDailyActivityHandler(app, Tenant, Reader, new AllModules(), Users)
                .Handle(new GetDailyActivityQuery(null, today.ToDateTime(TimeOnly.MinValue), today.ToDateTime(new TimeOnly(23, 0))), default);
            Assert.NotNull(window.Drafts);

            // An export's juvenile test (1.21 PR 5, D12): the restrictions, the case facts and the arrest's dates, read to
            // decide, translate on the real server. Nobody here has a known date of birth or a restriction.
            var zone = AgencyTimeZone.FromConfigValue(null);
            Assert.False((await DailyActivityJuveniles.DecideAsync(app, Database.AgencyId, daily, zone, 17, default)).Any);
            var arrestDay = await app.ArrestFacts.Select(f => f.ArrestDate).SingleAsync();
            var arrests = await new GetDailyActivityHandler(app, Tenant, Reader, new AllModules(), Users)
                .Handle(new GetDailyActivityQuery(arrestDay), default);
            var arrest = Assert.Single(arrests.Arrests!);
            var decided = await DailyActivityJuveniles.DecideAsync(app, Database.AgencyId, arrests, zone, 17, default);
            Assert.False(decided.Arrest(arrest.ArrestId));

            // The citation and case reads too (a citation's own copy of the person, a case's incident through its facts):
            // records this agency does not hold fail closed, so both are withheld.
            var unknownCitation = Guid.NewGuid();
            var unknownCase = Guid.NewGuid();
            var others = arrests with
            {
                Arrests = [],
                Citations = [new DailyCitationRow(unknownCitation, 1, "CT-1", arrestDay, null, "Speeding")],
                Cases = [new DailyCaseRow(unknownCase, 1, "26-1", "Opened", arrestDay, "Open", null)],
            };
            var failedClosed = await DailyActivityJuveniles.DecideAsync(app, Database.AgencyId, others, zone, 17, default);
            Assert.True(failedClosed.Citation(unknownCitation));
            Assert.True(failedClosed.Case(unknownCase));
        }
        foreach (var period in Enum.GetValues<ReportRelativePeriod>())
        {
            await using var app = Database.CreateAppContext();
            var summary = await new GetAnalyticsSummaryHandler(app, Tenant, Reader, new AllModules(), Users)
                .Handle(new GetAnalyticsSummaryQuery(period), default);
            Assert.Equal(1m, summary.Tiles.Single(t => t.Key == "incidents-entered").Value);
        }
        foreach (var window in Enum.GetValues<AnalyticsMapWindow>())
        {
            await using var app = Database.CreateAppContext();
            var map = await new GetAnalyticsMapHandler(app, Tenant, Reader, new AllModules(), Users)
                .Handle(new GetAnalyticsMapQuery(window), default);
            if (window != AnalyticsMapWindow.Last24Hours)
                Assert.Contains(map.Markers, m => m.RecordType == "Incident");
        }
    }

    /// <summary>A layer of one beat, a report and an arrest in it, and their facts.</summary>
    private async Task<Guid> SeedAsync()
    {
        var context = new Editor(Guid.NewGuid());
        var layer = await PostgresAreas.LayerAsync(Database, usableInPublicOutputs: false,
            "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"C\":\"a7\",\"N\":\"Downtown\"},"
            + "\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[[[-98,30],[-97,30],[-97,31],[-98,31],[-98,30]]]}}]}");
        await using (var app = Database.CreateAppContext())
        {
            var location = new LocationFactory().Create(Database.TenantId, "Congress", "Austin", streetNumber: "1234", zip: "78701");
            app.Locations.Add(location);
            app.Entry(location).Property(l => l.Latitude).CurrentValue = 30.27;
            app.Entry(location).Property(l => l.Longitude).CurrentValue = -97.74;

            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Database.TenantId,
                AgencyId = Database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "26-000201", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            incident.SetLocation(location.Id, context);
            foreach (var code in new[] { "13B", "120" })
            {
                incident.AddOffense(code, new IncidentOffenseDetails
                {
                    AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20",
                    Weapons = [new NibrsWeapon("40")],
                }, context);
            }
            app.Incidents.Add(incident);
            app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            // This context stamps no creation time: entered a minute after the agency's midnight today.
            var zone = AgencyTimeZone.FromConfigValue(null);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
            app.Entry(incident).Property(i => i.CreatedAt).CurrentValue =
                TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(new TimeOnly(0, 1)), zone);

            var arrest = new Arrest(Database.TenantId, Database.AgencyId, null, DateTime.UtcNow.AddHours(-30), "AR-26-201", null);
            app.Arrests.Add(arrest);
            app.Entry(arrest).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            app.Entry(arrest).Property(a => a.LocationId).CurrentValue = location.Id;
            app.Entry(arrest).Property(a => a.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-2);
            await app.SaveChangesAsync();
        }

        // The worker's first fill, as the host runs it.
        for (var pass = 0; pass < 5; pass++)
        {
            await using var app = Database.CreateAppContext();
            await ReportFactsWork.RunAsync(app, Database.TenantId, DateTime.UtcNow, refresh: true, default);
            if (await ReportFactsReadiness.ReadAsync(app, Database.AgencyId, default) == ReportFactsStatus.Ready)
                return layer;
        }
        Assert.Fail("The first fill did not finish.");
        return layer;
    }

    private async Task<ReportResult> RunAsync(string key, ReportParameters parameters)
    {
        await using var app = Database.CreateAppContext();
        return await new RunStandardReportHandler(app, Tenant, Reader, new AllModules(), Users).Handle(new RunStandardReportQuery(key, parameters), default);
    }

    private async Task<ReportCellRows> DrillAsync(string key, ReportParameters parameters, string measure, ReportCellPart? part)
    {
        await using var app = Database.CreateAppContext();
        return await new GetReportCellRowsHandler(app, Tenant, Reader, new AllModules(), Users, new NoOrganization()).Handle(
            new GetReportCellRowsQuery(new ReportReference(key), parameters, new ReportCellReference(measure, null, null, ReportCellPeriod.Current, part)), default);
    }

    private TestTenantProvider Tenant => new(Database.TenantId, Database.AgencyId);

    /// <summary>A reader with every permission a report can ask for.</summary>
    private static TestCurrentUser Reader => new(RoleNames.Supervisor, RoleNames.Command);

    private static TestUserNames Users => new(new Dictionary<Guid, string>());

    private sealed class AllModules : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => true;
        public bool IsEnabled(Guid agencyId, string moduleKey) => true;
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>A reader with no assignment: a standard report's drill-down never asks.</summary>
    private sealed class NoOrganization : IUserOrganization
    {
        public UserOrganization For(Guid agencyId, Guid userId) => UserOrganization.Unassigned(agencyId, userId, DateOnly.FromDateTime(DateTime.UtcNow));
        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) => UserOrganization.Unassigned(agencyId, userId, on);
        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class Editor(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
