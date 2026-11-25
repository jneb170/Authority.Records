using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// Offense levels and citation eligibility in the charge catalog seed (<c>Documents/charges.tx.json</c>),
/// checked against the Texas Penal Code and the DPS offense code list (version 20) on 2026-11-25,
/// and the state gate that keeps the Texas seed to Texas agencies.
/// </summary>
public sealed class ChargeSeedLevelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ChargeSeedLevelTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_jurisdictionId, _agencyId));
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Theory]
    [InlineData("Bribery", OffenseLevel.SecondDegreeFelony, false)]                 // PC 36.02(e)
    // PC 32.21(c), the base grade (DPS 25890003). The catch-all row can't tell a financial instrument ((d), state
    // jail felony) or money ((e), third degree) from the facts, so it takes the base grade (#126).
    [InlineData("Forgery and Counterfeiting", OffenseLevel.ClassAMisdemeanor, false)]
    [InlineData("Evading Arrest on Foot", OffenseLevel.ClassAMisdemeanor, false)]   // PC 38.04(b)
    [InlineData("Bad Checks", OffenseLevel.ClassCMisdemeanor, true)]                // PC 32.41(f)
    [InlineData("Public Intoxication", OffenseLevel.ClassCMisdemeanor, false)]      // CCP 14.06(b) excludes PC 49.02
    [InlineData("Disorderly Conduct", OffenseLevel.ClassCMisdemeanor, true)]        // PC 42.01(d)
    public async Task SeedFile_GivesTheStatutoryLevelAndCitationEligibility(
        string name, OffenseLevel level, bool citationEligible)
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var db = NewDb();
        var charge = await db.Charges.SingleAsync(c => c.OffenseName == name);
        Assert.Equal(level, charge.OffenseLevel);
        Assert.Equal(level.ChargeLevelName(), charge.ChargeLevel);
        Assert.Equal(level.StateClassName(), charge.StateClass);
        Assert.Equal(citationEligible, charge.IsCitationEligible);
    }

    [Fact]
    public async Task Reseed_UpdatesARowSeededAtTheOldLevel_InPlace()
    {
        Guid id;
        await using (var db = NewDb())
        {
            var stale = new Charge(_jurisdictionId, _agencyId, UsStates.Texas, "Bribery", "Part II", "Group A", "Property", "510",
                OffenseLevel.MisdemeanorUnspecified, false);
            db.Charges.Add(stale);
            await db.SaveChangesAsync();
            id = stale.Id;
        }

        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var check = NewDb();
        var bribery = Assert.Single(await check.Charges.Where(c => c.OffenseName == "Bribery").ToListAsync());
        Assert.Equal(id, bribery.Id);
        Assert.Equal(OffenseLevel.SecondDegreeFelony, bribery.OffenseLevel);
        Assert.Equal("Felony", bribery.ChargeLevel);
    }

    [Theory]
    [InlineData("Misdemeanor", "F2", null)]        // a felony level on a misdemeanor row
    [InlineData("Felony", "MA", null)]             // a misdemeanor level on a felony row
    [InlineData("Felony", "F9", null)]             // not a DPS level code
    [InlineData("Felony", "F*", null)]             // a wildcard says less than the row can
    [InlineData("Misdemeanor", "M*", "Class C")]   // a wildcard would drop the stated class
    [InlineData("Misdemeanor", "MA", "Class B")]   // the class disagrees with the level
    [InlineData("Felony", "F2", "Class A")]        // a felony has no misdemeanor class
    public async Task Seed_RejectsALevelThatIsUnknownOrDisagreesWithTheRow(string chargeLevel, string level, string? stateClass)
    {
        var stateClassJson = stateClass is null ? "null" : $"\"{stateClass}\"";
        var json = $$"""
            { "state": "TX", "offenses": [ {
              "offenseName": "Test Offense", "ucrCategory": "Part II", "nibrsGroup": "Group B",
              "crimeAgainst": "Society", "ucrCode": "90Z", "chargeLevel": "{{chargeLevel}}",
              "level": "{{level}}", "stateClass": {{stateClassJson}}, "isCitationEligible": false } ] }
            """;

        await Assert.ThrowsAsync<InvalidOperationException>(() => SeedAsync(json));
    }

    [Fact]
    public async Task Seed_AcceptsALevelWhoseClassAgrees()
    {
        const string json = """
            { "state": "TX", "offenses": [ {
              "offenseName": "Test Offense", "ucrCategory": "Part II", "nibrsGroup": "Group B",
              "crimeAgainst": "Society", "ucrCode": "90Z", "chargeLevel": "Misdemeanor",
              "level": "MA", "stateClass": "Class A", "isCitationEligible": false } ] }
            """;

        await SeedAsync(json);

        await using var db = NewDb();
        Assert.Equal(OffenseLevel.ClassAMisdemeanor, (await db.Charges.SingleAsync(c => c.OffenseName == "Test Offense")).OffenseLevel);
    }

    [Fact]
    public async Task Seed_RefusesTheTexasSeed_ForAnAgencyInAnotherState()
    {
        await SetAgencyStateAsync("CA");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedAsync(File.ReadAllText(SeedFilePath())));
        Assert.Contains("Texas", ex.Message);

        await using var db = NewDb();
        Assert.False(await db.Charges.AnyAsync());
    }

    [Fact]
    public async Task Seed_AcceptsASeed_ForTheAgencysOwnState()
    {
        await SetAgencyStateAsync("CA");
        const string json = """
            { "state": "CA", "offenses": [ {
              "offenseName": "Test Offense", "ucrCategory": "Part II", "nibrsGroup": "Group B",
              "crimeAgainst": "Society", "ucrCode": "90Z", "chargeLevel": "Misdemeanor",
              "stateClass": null, "isCitationEligible": false } ] }
            """;

        await SeedAsync(json);

        await using var db = NewDb();
        var charge = await db.Charges.SingleAsync(c => c.OffenseName == "Test Offense");
        // Outside Texas there is no class or degree vocabulary yet, so only "misdemeanor" is recorded.
        Assert.Equal(OffenseLevel.MisdemeanorUnspecified, charge.OffenseLevel);
    }

    [Theory]
    [InlineData("\"level\": \"FS\", \"stateClass\": null", "Felony")]
    [InlineData("\"stateClass\": \"Class C\"", "Misdemeanor")]
    public async Task Seed_RefusesTexasLevels_InAnotherStatesSeed(string levelFields, string chargeLevel)
    {
        await SetAgencyStateAsync("CA");
        var json = $$"""
            { "state": "CA", "offenses": [ {
              "offenseName": "Test Offense", "ucrCategory": "Part II", "nibrsGroup": "Group B",
              "crimeAgainst": "Society", "ucrCode": "90Z", "chargeLevel": "{{chargeLevel}}",
              {{levelFields}}, "isCitationEligible": false } ] }
            """;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedAsync(json));
        Assert.Contains("Texas offense levels", ex.Message);

        await using var db = NewDb();
        Assert.False(await db.Charges.AnyAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"state\": \"XX\",")]
    public async Task Seed_RefusesASeedThatDoesNotNameAKnownState(string stateField)
    {
        var json = $$"""
            { {{stateField}} "offenses": [ {
              "offenseName": "Test Offense", "ucrCategory": "Part II", "nibrsGroup": "Group B",
              "crimeAgainst": "Society", "ucrCode": "90Z", "chargeLevel": "Misdemeanor",
              "stateClass": null, "isCitationEligible": false } ] }
            """;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedAsync(json));
        Assert.Contains("\"state\" field", ex.Message);

        await using var db = NewDb();
        Assert.False(await db.Charges.AnyAsync());
    }

    private async Task SetAgencyStateAsync(string state)
    {
        await using var db = NewDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();
    }

    private async Task SeedAsync(string json)
    {
        await using var db = NewDb();
        var handler = new SeedChargesHandler(db, new TestTenantProvider(_jurisdictionId, _agencyId));
        await handler.Handle(new SeedChargesCommand(json), CancellationToken.None);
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
