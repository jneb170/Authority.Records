using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Saved;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The custom report builder on PostgreSQL (roadmap 1.28 PR 7), which <c>ReportBuilderTests</c> counts by hand on SQLite:
/// every source, with each of its dates, dimensions and filters, runs and drills down over facts the worker built from real
/// records, so every query the builder writes translates on the real server (D35), and a saved report and a code group are
/// stored and read back there.
/// </summary>
public sealed class PostgresReportBuilderTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly Guid _user = Guid.NewGuid();

    public PostgresReportBuilderTests()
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
    public async Task Every_source_date_dimension_and_filter_runs_and_drills_down_on_postgres()
    {
        await SeedAsync();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var year = new ReportParameters { From = today.AddDays(-364), To = today, Comparison = ReportComparison.Both };
        Guid group;
        await using (var app = Database.CreateAppContext())
        {
            var saved = await new SaveReportCodeGroupHandler(app, Tenant, Reader, new AllModules(), new NoOrganization())
                .Handle(new SaveReportCodeGroupCommand(null, null, "Assaults", ReportCodeGroupKind.Nibrs, ["13B", "13A"]), default);
            group = saved.Id;
        }

        // The worker wrote the offenses' weapons (PR 3, item 17): both offenses were committed with hands.
        var weapons = await RunAsync(new ReportDefinition { Source = C.Offenses, Rows = [C.Weapon], Measures = [ReportMeasures.Offenses] }, year);
        Assert.Equal(2m, weapons.Rows.Single(r => r.Key == "personal").Cells.Single().Value);

        var runs = 0;
        foreach (var source in C.Sources)
        {
            var measures = source.Measures;
            foreach (var date in source.DateFields)
            {
                var definition = new ReportDefinition
                {
                    Source = source.Key, Columns = "period", Grouping = ReportPeriodGrouping.Week, Measures = measures, DateField = date.Key,
                };
                var result = await RunAsync(definition, year);
                runs++;
                foreach (var shown in result.Measures.Where(m => ReportMeasures.Get(m.Key).Kind is MeasureKind.Count or MeasureKind.DistinctCount))
                {
                    var cell = result.Rows.Single().Cells.First(c => c.Measure == shown.Key && c.Column == ReportTable.TotalColumn);
                    Assert.Equal(cell.Value, (await DrillAsync(definition, year, shown.Key)).TotalCount);
                }
            }
            foreach (var field in source.Fields)
            {
                if (field.Uses.HasFlag(ReportFieldUses.Dimension))
                {
                    var filters = field.Key == C.CodeGroup ? [new ReportFilter(C.CodeGroup, [group.ToString("D")])] : Array.Empty<ReportFilter>();
                    await RunAsync(new ReportDefinition { Source = source.Key, Rows = [field.Key], Measures = [measures[0]], Filters = filters }, year);
                    runs++;
                }
                if (field.Uses.HasFlag(ReportFieldUses.Filter))
                {
                    await RunAsync(new ReportDefinition { Source = source.Key, Measures = [measures[0]], Filters = [new ReportFilter(field.Key, [SampleValue(field, group)])] }, year);
                    runs++;
                }
            }
            var rowFields = source.Fields.Where(f => f.Uses.HasFlag(ReportFieldUses.Row)).Select(f => f.Key).Take(12).ToList();
            await using (var app = Database.CreateAppContext())
            {
                var page = await new GetReportRowsHandler(app, Tenant, Reader, new AllModules(), Users, new NoOrganization()).Handle(
                    new GetReportRowsQuery(new ReportReference(Definition: new ReportDefinition { Source = source.Key, Output = ReportOutput.Rows, RowFields = rowFields }), year),
                    default);
                Assert.Equal(rowFields, page.Columns.Select(c => c.Key));
            }
        }
        Assert.True(runs > 150);

        // A filter answered in SQL: the offense codes, the area through a readable location, the unit.
        Assert.Equal(1m, (await RunAsync(new ReportDefinition
        {
            Source = C.Offenses, Measures = [ReportMeasures.Offenses],
            Filters = [new ReportFilter(C.OffenseCode, ["13B"]), new ReportFilter(C.Zip, ["78701"]), new ReportFilter(C.Status, ["Open"])],
        }, year)).Rows.Single().Cells.Single().Value);

        // A saved report is stored and runs there.
        await using (var app = Database.CreateAppContext())
        {
            var saved = await new SaveReportHandler(app, Tenant, Reader, new AllModules(), new NoOrganization()).Handle(
                new SaveReportCommand(null, null, "Offenses", null, new ReportDefinition { Source = C.Offenses, Rows = [C.FbiCategory], Measures = [ReportMeasures.Offenses] }),
                default);
            var run = await new RunSavedReportHandler(app, Tenant, Reader, new AllModules(), Users, new NoOrganization())
                .Handle(new RunSavedReportQuery(saved.Id, year), default);
            Assert.Equal(2m, run.Total!.Cells.Single().Value);
        }
    }

    [PostgresFact]
    public async Task A_custom_reports_list_of_records_reads_and_withholds_on_postgres_for_every_source()
    {
        await SeedAsync();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var year = new ReportParameters { From = today.AddDays(-364), To = today };
        var zone = AgencyTimeZone.FromConfigValue(null);
        foreach (var source in C.Sources)
        {
            // The file's reads (1.28, D12, D32): every row in order, the juvenile tests read to decide (the restrictions, an
            // arrest's and a victim's dates of birth and the victim segment's age), the rows' numbers and addresses, and the
            // filters' labels, as ExportReportResultCommand reads them.
            var rowFields = source.Fields.Where(f => f.Uses.HasFlag(ReportFieldUses.Row)).Select(f => f.Key).Take(12).ToList();
            var definition = new ReportDefinition
            {
                Source = source.Key, Output = ReportOutput.Rows, RowFields = rowFields,
                Filters = source.Fields.Any(f => f.Key == C.OwningUnit) ? [new ReportFilter(C.OwningUnit, [ReportFieldDefinition.None])] : [],
            };
            await using var app = Database.CreateAppContext();
            var reader = await BuilderReader.CreateAsync(app, Tenant, Reader, new AllModules(), new NoOrganization(), default);
            var plan = await BuilderRuns.PlanAsync(new BuilderDefinition(definition, null), reader, default);
            var run = await ReportRunContext.CreateAsync(app, Tenant, Reader, new AllModules(), Users, year, DateTime.UtcNow, default);
            var list = await BuilderRows.ReadAsync(plan, run, default);
            var juveniles = await BuilderJuveniles.DecideAsync(app, Database.AgencyId, list.Rows, zone, 17, 18, default);
            var kept = list.Rows.Where(r => !juveniles.Withholds(r)).ToList();
            var rows = await BuilderRows.RowsAsync(list, kept, run, default);
            Assert.All(rows, r => Assert.Equal(rowFields.Count, r.Values.Count));
            Assert.Equal(definition.Filters.Count, (await BuilderOutputLayout.FiltersAsync(plan, run, list.Rows, default)).Count);

            switch (source.Key)
            {
                case C.Victims:
                    // Two victims of the assault: the child is withheld by the name record's date of birth, the adult kept.
                    Assert.Equal((2, 1), (list.Rows.Count, kept.Count));
                    break;
                case C.Offenses:
                    Assert.Equal((2, 2), (list.Rows.Count, kept.Count));
                    break;
                case C.Arrests:
                    // An arrest of nobody known: no date of birth says a juvenile, and it is not restricted.
                    Assert.Equal((1, 1), (list.Rows.Count, kept.Count));
                    break;
            }
        }
    }

    /// <summary>A value each filter takes: its first listed value, or one of the seed's for an open field.</summary>
    private string SampleValue(ReportFieldDefinition field, Guid group) => field.Key switch
    {
        C.CodeGroup => group.ToString("D"),
        C.OwningUnit or C.AssignedUnit or C.Court or C.Charge or C.MostSeriousCharge or C.Investigator => ReportFieldDefinition.None,
        C.Zip => "78701",
        C.City => "Austin",
        C.OffenseCode => "13B",
        C.NibrsCode or C.NibrsArrestOffense or C.MostSeriousNibrsCode => "120",
        C.Officer => "badge:1234",
        C.ChargeLevel or C.MostSeriousLevel => "F2",
        C.DpsCode => "13990001",
        C.Solvability or C.ViolationCount => "0",
        _ => field.Values![0].Key,
    };

    private async Task SeedAsync()
    {
        var context = new Editor(_user);
        await using (var app = Database.CreateAppContext())
        {
            var location = new LocationFactory().Create(Database.TenantId, "Congress", "Austin", streetNumber: "1234", zip: "78701");
            app.Locations.Add(location);

            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Database.TenantId,
                AgencyId = Database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "26-000301", LocalNum = "", Description = "Test", CFSNum = "" },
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
            // Two victims of the assault: an adult by the age entered, and a child by the name record's date of birth, whom a
            // custom report's list of victims withholds from its file (D12).
            var child = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "VICTIM" + Guid.NewGuid().ToString("N")[..10], "CHILD",
                null, null, null, DateTime.UtcNow.Date.AddYears(-15), null, null, null, null, null, null, null, null, null, null, null, true, null);
            app.Names.Add(child);
            incident.AddVictim(new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "40", Sex = "F", Race = "W", Injuries = ["N"] }, context);
            incident.AddVictim(new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], NameId = child.Id, Sex = "M", Race = "W", Injuries = ["N"] }, context);
            app.Incidents.Add(incident);
            app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            var zone = AgencyTimeZone.FromConfigValue(null);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
            app.Entry(incident).Property(i => i.CreatedAt).CurrentValue = TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(new TimeOnly(0, 1)), zone);

            var arrest = new Arrest(Database.TenantId, Database.AgencyId, null, DateTime.UtcNow.AddHours(-30), "AR-26-301", null);
            app.Arrests.Add(arrest);
            app.Entry(arrest).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            app.Entry(arrest).Property(a => a.LocationId).CurrentValue = location.Id;
            app.Entry(arrest).Property(a => a.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-2);
            app.IncidentArrestLinks.Add(new IncidentArrestLink(Database.TenantId, incident.Id, arrest.Id, _user));
            await app.SaveChangesAsync();
        }

        for (var pass = 0; pass < 5; pass++)
        {
            await using var app = Database.CreateAppContext();
            await ReportFactsWork.RunAsync(app, Database.TenantId, DateTime.UtcNow, refresh: true, default);
            if (await ReportFactsReadiness.ReadAsync(app, Database.AgencyId, default) == ReportFactsStatus.Ready)
                return;
        }
        Assert.Fail("The first fill did not finish.");
    }

    private async Task<ReportResult> RunAsync(ReportDefinition definition, ReportParameters parameters)
    {
        await using var app = Database.CreateAppContext();
        return await new RunReportDefinitionHandler(app, Tenant, Reader, new AllModules(), Users, new NoOrganization())
            .Handle(new RunReportDefinitionQuery(definition, parameters), default);
    }

    private async Task<ReportCellRows> DrillAsync(ReportDefinition definition, ReportParameters parameters, string measure)
    {
        await using var app = Database.CreateAppContext();
        return await new GetReportCellRowsHandler(app, Tenant, Reader, new AllModules(), Users, new NoOrganization()).Handle(
            new GetReportCellRowsQuery(new ReportReference(Definition: definition), parameters, new ReportCellReference(measure, null, null)), default);
    }

    private UserTenant Tenant => new(Database.TenantId, Database.AgencyId, _user);

    /// <summary>A reader with every permission a builder field can ask for.</summary>
    private static TestCurrentUser Reader => new(RoleNames.Supervisor, RoleNames.Command);

    private static TestUserNames Users => new(new Dictionary<Guid, string>());

    private sealed class UserTenant(Guid tenantId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => tenantId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class AllModules : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => true;
        public bool IsEnabled(Guid agencyId, string moduleKey) => true;
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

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
