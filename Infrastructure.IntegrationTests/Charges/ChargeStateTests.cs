using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Commands.CreateCharge;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// Each charge records the state whose law it follows. An agency that changes <c>AgencyState</c> keeps the old
/// state's rows for the records linked to them, but is not offered them for new links, and can add its new
/// state's row of the same name and NIBRS code beside them.
/// </summary>
public sealed class ChargeStateTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public ChargeStateTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<ITenantProvider>(_ => Tenant());
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task Seed_StampsTheSeedsState()
    {
        await SeedTexasAsync();

        await using var db = NewDb();
        Assert.All(await db.Charges.ToListAsync(), c => Assert.Equal(UsStates.Texas, c.State));
    }

    [Fact]
    public async Task Search_AfterTheAgencyChangesState_OffersOnlyTheNewStatesRows()
    {
        await SeedTexasAsync();
        await SetAgencyStateAsync("CA");
        var california = await CreateAsync("Disorderly Conduct", "90C", OffenseLevel.MisdemeanorUnspecified);

        var offered = await SearchAsync(new SearchChargesQuery());
        Assert.Equal([california], offered.Select(c => c.Id));

        var all = await SearchAsync(new SearchChargesQuery(IncludeOtherStates: true));
        Assert.True(all.Count > 1);
        Assert.Contains(all, c => c.State == UsStates.Texas && c.OffenseName == "Disorderly Conduct");
        Assert.Contains(all, c => c.Id == california && c.State == "CA");
    }

    [Fact]
    public async Task Create_StampsTheAgencysState_AndRefusesTexasLevelsElsewhere()
    {
        await SetAgencyStateAsync("CA");

        // CreateChargeCommandValidator refuses it first; the row refuses it as well.
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            CreateAsync("Disorderly Conduct", "90C", OffenseLevel.ClassCMisdemeanor));
        Assert.Contains("Texas offense level", ex.Message);

        var id = await CreateAsync("Disorderly Conduct", "90C", OffenseLevel.MisdemeanorUnspecified);
        await using var db = NewDb();
        Assert.Equal("CA", (await db.Charges.SingleAsync(c => c.Id == id)).State);
    }

    [Fact]
    public async Task Create_InTheSameState_StillRefusesADuplicate()
    {
        await CreateAsync("Local Ordinance", "", OffenseLevel.ClassCMisdemeanor);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateAsync("Local Ordinance", "", OffenseLevel.ClassCMisdemeanor));
    }

    [Fact]
    public async Task LinkToIncident_RefusesAnotherStatesCharge()
    {
        await SeedTexasAsync();
        var texasRow = await ChargeIdAsync("Disorderly Conduct");
        var incidentId = await AddIncidentAsync();
        await SetAgencyStateAsync("CA");

        await using var db = NewDb();
        var handler = new LinkChargeToIncidentHandler(db, Tenant());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(new LinkChargeToIncidentCommand(incidentId, texasRow), CancellationToken.None));
        Assert.Contains("follows Texas law", ex.Message);

        await using var check = NewDb();
        Assert.False(await check.IncidentChargeLinks.AnyAsync());
    }

    [Fact]
    public async Task SaveIncidentPage_RefusesANewLinkToAnotherStatesCharge_ButKeepsAnExistingOne()
    {
        await SeedTexasAsync();
        var linked = await ChargeIdAsync("Disorderly Conduct");
        var other = await ChargeIdAsync("Bribery");
        var incidentId = await AddIncidentAsync();
        await using (var db = NewDb())
        {
            db.IncidentChargeLinks.Add(new IncidentChargeLink(_jurisdictionId, incidentId, linked, _userId));
            await db.SaveChangesAsync();
        }
        await SetAgencyStateAsync("CA");

        // Re-sending the charge the report already carries is not a new link.
        await SaveIncidentAsync(incidentId, [linked]);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveIncidentAsync(incidentId, [other]));
        Assert.Contains("\"Bribery\" follows Texas law", ex.Message);

        await using var check = NewDb();
        Assert.Equal([linked], await check.IncidentChargeLinks.Select(l => l.ChargeId).ToListAsync());
    }

    private async Task SaveIncidentAsync(Guid incidentId, IReadOnlyCollection<Guid> add)
    {
        await using var db = NewDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        var handler = new SaveIncidentPageHandler(db, Tenant(), new UserModificationContext(_userId));
        await handler.Handle(new SaveIncidentPageCommand(incidentId,
            new IncidentDetails { Description = incident.Description, IncidentNum = incident.IncidentNum, LocalNum = incident.LocalNum },
            ChargeIdsToAdd: add), CancellationToken.None);
    }

    private async Task<Guid> AddIncidentAsync()
    {
        await using var db = NewDb();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { Description = "Fight in a parking lot", IncidentNum = "INC-1", LocalNum = "LOC-1" },
        });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    private async Task<Guid> CreateAsync(string name, string ucrCode, OffenseLevel level)
    {
        await using var db = NewDb();
        var group = ucrCode.Length == 0 ? "" : "Group B";
        var crimeAgainst = ucrCode.Length == 0 ? "" : "Society";
        return await new CreateChargeHandler(db, Tenant()).Handle(
            new CreateChargeCommand(name, "", group, crimeAgainst, ucrCode, level, false), CancellationToken.None);
    }

    private async Task<IReadOnlyList<Modules.Records.Application.DTOs.ChargeDto>> SearchAsync(SearchChargesQuery query)
    {
        await using var db = NewDb();
        return await new SearchChargesHandler(db, Tenant()).Handle(query, CancellationToken.None);
    }

    private async Task<Guid> ChargeIdAsync(string name)
    {
        await using var db = NewDb();
        return (await db.Charges.SingleAsync(c => c.OffenseName == name)).Id;
    }

    private async Task SeedTexasAsync()
    {
        await using var db = NewDb();
        await new SeedChargesHandler(db, Tenant()).Handle(new SeedChargesCommand(File.ReadAllText(SeedFilePath())), CancellationToken.None);
    }

    private async Task SetAgencyStateAsync(string state)
    {
        await using var db = NewDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();
    }

    private UserTenantProvider Tenant() => new(_jurisdictionId, _agencyId, _userId);

    /// <summary>The shared <see cref="TestTenantProvider"/> has no user; links record who made them.</summary>
    private sealed class UserTenantProvider(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        private Guid _jurisdictionId = jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetJurisdictionId() => _jurisdictionId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) => _jurisdictionId = id;
    }

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private static string SeedFilePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Documents", "charges.tx.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Documents/charges.tx.json not found above the test output directory.");
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
