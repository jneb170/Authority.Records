using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Reports;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The media blotter and every public statistics table on PostgreSQL (roadmap 1.21 PR 9), which <c>PublicOutputTests</c>
/// checks rule by rule on SQLite: each is prepared over facts the worker built from real records, and issued, so every query
/// (the reads to decide, the restrictions, the apprehensions, the output number, the stored cells read back for a later
/// issue) translates on the real server.
/// </summary>
public sealed class PostgresPublicOutputTests : IDisposable
{
    private static readonly Guid Preparer = Guid.NewGuid();
    private static readonly Guid Issuer = Guid.NewGuid();

    // A complete month, quarter and year before the agency's today (2025-12-15 during 2026): the blotter's day and every
    // table's period. The agency's year, not the UTC one: for some hours after UTC new year its December has not ended.
    private static readonly DateOnly Day =
        new(AgencyTimeZone.ToAgencyTime(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)).Year - 1, 12, 15);

    private readonly PostgresTestDatabase? _database;

    public PostgresPublicOutputTests()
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
    public async Task The_blotter_and_every_public_table_are_prepared_and_issued_on_postgres()
    {
        var incidentId = await SeedAsync();

        // The blotter: prepared by one user, read back, issued by another, stored, and listed.
        // The arrested person has no name, so no known age: the incident's row is held until its preparer confirms the age.
        var held = await PrepareBlotterAsync([]);
        var heldRow = Assert.Single(held.Rows, r => r.RecordId == incidentId);
        Assert.Equal(BlotterTreatment.Held, heldRow.Treatment);
        var person = Assert.Single(heldRow.HeldPeople).Key;
        var blotter = await PrepareBlotterAsync([person]);
        var row = Assert.Single(blotter.Rows, r => r.RecordId == incidentId);
        Assert.Equal(BlotterTreatment.Full, row.Treatment);
        Assert.Equal("1200 block of Congress", row.Printed.Where);
        Assert.Contains(blotter.Rows, r => r.RecordType == "Arrest");

        await using (var app = Database.CreateAppContext())
            Assert.NotNull(await new GetPreparedPublicOutputHandler(app, Tenant(Issuer), Command, new AllModules(), Users)
                .Handle(new GetPreparedPublicOutputQuery(blotter.Id), default));
        var issued = await IssueAsync(blotter.Id, Guid.Parse(blotter.Version));
        Assert.Contains(issued.Records, r => r.RecordId == incidentId);
        await ConfirmAsync(issued.Id);
        await using (var app = Database.CreateAppContext())
        {
            var file = await new GetIssuedPublicOutputFileHandler(app, Tenant(Issuer), Command, new AllModules())
                .Handle(new GetIssuedPublicOutputFileQuery(issued.Id), default);
            Assert.Equal(issued.Sha256, IssuedPublicOutputFile.HashOf(file.Content));
            Assert.Single(await new GetIssuedPublicOutputsHandler(app, Tenant(Issuer), Users).Handle(new GetIssuedPublicOutputsQuery(), default));
        }

        // Every table, for every period it offers.
        var prepared = 0;
        foreach (var table in PublicTables.All)
        foreach (var period in table.Periods)
        {
            var start = period switch
            {
                PublicOutputs.Month => new DateOnly(Day.Year, 12, 1),
                PublicOutputs.Quarter => new DateOnly(Day.Year, 10, 1),
                _ => new DateOnly(Day.Year, 1, 1),
            };
            var statistics = await PrepareStatisticsAsync(table.Key, period, start);
            Assert.Equal(table.Key, statistics.Table.Table);
            prepared++;
        }
        Assert.True(prepared > PublicTables.All.Count);
        await using (var app = Database.CreateAppContext())
            Assert.True((await new GetPreparedPublicOutputsHandler(app, Tenant(Preparer), Command, new AllModules(), Users)
                .Handle(new GetPreparedPublicOutputsQuery(), default)).Count > PublicTables.All.Count);

        // A demographic table issued, then prepared and issued again: the second reads the first's stored cells (D43).
        var victims = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(Day.Year, 1, 1));
        // One victim: a table whose total is under the minimum shows nothing, the total included (D43).
        Assert.Equal((null, PublicSuppression.Small), (victims.Table.Total!.Cells.Single().Value, victims.Table.Total.Cells.Single().Suppression));
        var first = await IssueAsync(victims.Id, Guid.Parse(victims.Version));
        await ConfirmAsync(first.Id);
        var again = await PrepareStatisticsAsync(PublicTables.VictimsBySex, PublicOutputs.Year, new DateOnly(Day.Year, 1, 1));
        var second = await IssueAsync(again.Id, Guid.Parse(again.Version));
        Assert.Equal(first.Id, second.ReplacesId);
        await using (var app = Database.CreateAppContext())
            Assert.True(await app.IssuedPublicOutputs.Where(o => o.Id == second.Id).SelectMany(o => o.Cells).AnyAsync());

        // A late report and a late arrest of the month, still drafts: the month is being blottered again, so its tables are
        // refused (the owner's ruling of 4 December), each by what it reads; the month before is not held open by them.
        await SeedDraftsAsync();
        var month = new DateOnly(Day.Year, 12, 1);
        var reports = await Assert.ThrowsAsync<DomainException>(() => PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, month));
        Assert.Equal((PublicOutputCodes.PeriodOpen, false), (reports.Code, reports.Message.Contains("arrest", StringComparison.Ordinal)));
        var arrests = await Assert.ThrowsAsync<DomainException>(() => PrepareStatisticsAsync(PublicTables.ArrestsByMonth, PublicOutputs.Month, month));
        Assert.Equal((PublicOutputCodes.PeriodOpen, true), (arrests.Code, arrests.Message.Contains("arrest made in it is still a draft", StringComparison.Ordinal)));
        await PrepareStatisticsAsync(PublicTables.OffensesByMonth, PublicOutputs.Month, new DateOnly(Day.Year, 11, 1));
    }

    /// <summary>Roadmap 1.12, D24: the same by the agency's beats, once their layer is chosen.</summary>
    [PostgresFact]
    public async Task By_the_agencys_beats_the_blotter_and_the_area_table_are_prepared_on_postgres()
    {
        await PostgresAreas.LayerAsync(Database, usableInPublicOutputs: true,
            "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"C\":\"7\",\"N\":\"Downtown\"},"
            + "\"geometry\":{\"type\":\"Polygon\",\"coordinates\":[[[-98,30],[-97,30],[-97,31],[-98,31],[-98,30]]]}}]}");
        var incidentId = await SeedAsync(latitude: 30.27, longitude: -97.74);
        await using (var app = Database.CreateAppContext())
        {
            app.AgencyConfigurations.AddRange(
                new AgencyConfiguration(Database.TenantId, Database.AgencyId, ConfigurationKeys.PublicAreaLayer, AreaLayerKinds.Beat),
                new AgencyConfiguration(Database.TenantId, Database.AgencyId, ConfigurationKeys.PublicLocationPrecision, ReportSettingValues.Area));
            await app.SaveChangesAsync();
        }

        var person = Assert.Single(Assert.Single((await PrepareBlotterAsync([])).Rows, r => r.RecordId == incidentId).HeldPeople).Key;
        var blotter = await PrepareBlotterAsync([person]);
        Assert.Equal("Beat 7", Assert.Single(blotter.Rows, r => r.RecordId == incidentId).Printed.Where);
        // The incident waits for its person's age, so no table places it; the table is read by beat all the same.
        var table = (await PrepareStatisticsAsync(PublicTables.OffensesByArea, PublicOutputs.Month, new DateOnly(Day.Year, 12, 1))).Table;
        Assert.Contains("No beat recorded", table.Columns.Select(c => c.Label));
    }

    /// <summary>A report and an arrest on <see cref="Day"/>, both still drafts.</summary>
    private async Task SeedDraftsAsync()
    {
        var zone = AgencyTimeZone.FromConfigValue(null);
        var at = TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(23, 30)), zone);
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "25-000302", LocalNum = "", Description = "Late", CFSNum = "" },
        });
        incident.UpdateDetails(incident.Details, at, new Editor(Preparer), zone);
        app.Incidents.Add(incident);
        app.Arrests.Add(new Arrest(Database.TenantId, Database.AgencyId, null, Day.ToDateTime(new TimeOnly(23, 30)), "AR-25-302", null, zone));
        await app.SaveChangesAsync();
    }

    private async Task<PreparedBlotterDto> PrepareBlotterAsync(IReadOnlyList<string> confirmedAges)
    {
        await using var app = Database.CreateAppContext();
        return await new PrepareMediaBlotterHandler(app, Tenant(Preparer), Command, new AllModules(), Zones, new NoDirectory(), Users, new NoFiles())
            .Handle(new PrepareMediaBlotterCommand(Day, confirmedAges), default);
    }

    private async Task<PreparedStatisticsDto> PrepareStatisticsAsync(string table, string period, DateOnly start)
    {
        await using var app = Database.CreateAppContext();
        return await new PreparePublicStatisticsHandler(app, Tenant(Preparer), Command, new AllModules(), Zones, new NoDirectory(), Users, new NoFiles())
            .Handle(new PreparePublicStatisticsCommand(table, period, start), default);
    }

    private async Task<IssuedPublicOutputDto> IssueAsync(Guid id, Guid version)
    {
        await using var app = Database.CreateAppContext();
        return await new IssuePublicOutputHandler(app, Tenant(Issuer), Command, new AllModules(), Zones, new NoDirectory(), Users, new NoFiles(),
                new TextPublicOutputRenderer())
            .Handle(new IssuePublicOutputCommand(id, version), default);
    }

    /// <summary>The output log row of an issue: a public release (outside a request's audit scope it is written completed).</summary>
    private async Task ConfirmAsync(Guid issuedId)
    {
        await using var app = Database.CreateAppContext();
        var outputId = await app.IssuedPublicOutputs.Where(o => o.Id == issuedId).Select(o => o.OutputId).SingleAsync();
        var output = await app.RecordOutputs.SingleAsync(o => o.Id == outputId);
        Assert.Equal((RecordOutputs.Release, RecordOutputs.Completed), (output.Kind, output.Outcome));
        Assert.Null(output.SubjectId);
    }

    /// <summary>An incident on <see cref="Day"/> with an offense against property and an adult victim, and an arrest on it.</summary>
    private async Task<Guid> SeedAsync(double? latitude = null, double? longitude = null)
    {
        var context = new Editor(Preparer);
        var zone = AgencyTimeZone.FromConfigValue(null);
        var at = TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(new TimeOnly(14, 30)), zone);
        Guid incidentId;
        await using (var app = Database.CreateAppContext())
        {
            var location = new LocationFactory().Create(Database.TenantId, "Congress", "Austin", streetNumber: "1234", zip: "78701", latitude: latitude, longitude: longitude);
            app.Locations.Add(location);

            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Database.TenantId,
                AgencyId = Database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "25-000301", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            incident.SetLocation(location.Id, context);
            incident.AddOffense("220", new IncidentOffenseDetails
            {
                AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20",
                MethodOfEntry = "F", PremisesEntered = 1,
            }, context);
            incident.AddVictim(new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["220"], Age = "30", Sex = "F", Race = "W" }, context);
            app.Incidents.Add(incident);
            app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            // This context stamps no creation time: entered, and so approved (D3), on the day.
            app.Entry(incident).Property(i => i.CreatedAt).CurrentValue = at;
            incidentId = incident.Id;

            var arrest = new Arrest(Database.TenantId, Database.AgencyId, null, at, "AR-25-301", incident.Id, zone);
            app.Arrests.Add(arrest);
            app.Entry(arrest).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            app.Entry(arrest).Property(a => a.LocationId).CurrentValue = location.Id;
            app.Entry(arrest).Property(a => a.CreatedAt).CurrentValue = at;
            await app.SaveChangesAsync();
        }

        // The worker's first fill, as the host runs it.
        for (var pass = 0; pass < 5; pass++)
        {
            await using var app = Database.CreateAppContext();
            await ReportFactsWork.RunAsync(app, Database.TenantId, DateTime.UtcNow, refresh: true, default);
            if (await ReportFactsReadiness.ReadAsync(app, Database.AgencyId, default) == ReportFactsStatus.Ready)
                return incidentId;
        }
        Assert.Fail("The first fill did not finish.");
        return incidentId;
    }

    private UserTenant Tenant(Guid userId) => new(Database.TenantId, Database.AgencyId, userId);

    /// <summary>Command holds reports.public, the restricted permissions and every read, and is the default preparer role.</summary>
    private static TestCurrentUser Command => new(RoleNames.Command);

    private static TestUserNames Users => new(new Dictionary<Guid, string>());

    private static FixedZone Zones => new(AgencyTimeZone.FromConfigValue(null));

    private sealed class UserTenant(Guid tenantId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => tenantId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FixedZone(TimeZoneInfo zone) : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => zone;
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

    private sealed class NoDirectory : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class NoFiles : IMugshotStorageService
    {
        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName, string contentType,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Editor(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
