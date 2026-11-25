using Modules.Records.Domain.Common;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.CorrectChargeCodes;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The charge catalog seed (<c>Documents/charges.tx.json</c>) had NIBRS codes corrected after
/// databases were seeded with it. These tests cover the real seed file and the in-place fix
/// for rows seeded with the old values.
/// </summary>
public sealed class ChargeCodeCorrectionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    /// <summary>Current NIBRS 2025.0 offense codes (Group A and Group B).</summary>
    private static readonly HashSet<string> GroupA =
    [
        "09A", "09B", "09C", "100", "101", "103", "11A", "11B", "11C", "11D", "120", "13A",
        "13B", "13C", "200", "210", "220", "23A", "23B", "23C", "23D", "23E", "23F", "23G",
        "23H", "240", "250", "26A", "26B", "26C", "26D", "26E", "26F", "26G", "26H", "270",
        "280", "290", "30A", "30B", "30C", "30D", "35A", "35B", "360", "36A", "36B", "370",
        "39A", "39B", "39C", "39D", "40A", "40B", "40C", "49A", "49B", "49C", "510", "520",
        "521", "522", "526", "58A", "58B", "61A", "61B", "620", "64A", "64B", "720",
    ];
    private static readonly HashSet<string> GroupB =
        ["90B", "90C", "90D", "90F", "90G", "90J", "90K", "90L", "90M", "90Z"];

    public ChargeCodeCorrectionTests()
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

    [Fact]
    public void SeedFile_UsesOnlyCurrentNibrsCodes_WithMatchingGroup()
    {
        var offenses = ParseSeedFile();

        Assert.NotEmpty(offenses);
        foreach (var o in offenses.Where(o => o.Code != string.Empty))
        {
            var expectedGroup = GroupA.Contains(o.Code) ? "Group A" : GroupB.Contains(o.Code) ? "Group B" : null;
            Assert.True(expectedGroup is not null, $"{o.Name}: {o.Code} is not a current NIBRS offense code.");
            Assert.True(expectedGroup == o.Group, $"{o.Name}: {o.Code} belongs to {expectedGroup}, not {o.Group}.");
        }
    }

    [Fact]
    public void SeedFile_ChargesWithoutNibrsCode_HaveNoNibrsClassification()
    {
        foreach (var o in ParseSeedFile().Where(o => o.Code == string.Empty))
            Assert.True(o.Group == string.Empty && o.CrimeAgainst == string.Empty && o.Category == string.Empty,
                $"{o.Name} has no NIBRS code, so its group, crime against and UCR category must be blank.");
    }

    [Fact]
    public void SeedFile_GroupACrimeAgainst_MatchesTheCode()
    {
        foreach (var o in ParseSeedFile())
        {
            if (NibrsOffenses.Find(o.Code) is not { Group: NibrsOffenseGroup.GroupA } offense) continue;
            Assert.True(offense.CrimeAgainst == o.CrimeAgainst,
                $"{o.Name}: {o.Code} is a crime against {offense.CrimeAgainst}, not {o.CrimeAgainst}.");
        }
    }

    /// <summary>
    /// The UCR Program does not collect traffic offenses other than DUI, hit and run of a person and
    /// vehicular manslaughter (NIBRS User Manual), and the Texas UCR Offense Code Table maps TRC 545.401
    /// Reckless Driving and TRC 521.025 to 999, not reportable.
    /// </summary>
    [Theory]
    [InlineData("Reckless Driving")]
    [InlineData("Driving Without License")]
    [InlineData("No Insurance (FMFR)")]
    public void SeedFile_TrafficCharges_HaveNoNibrsCode(string name)
    {
        var entry = Assert.Single(ParseSeedFile(), o => o.Name == name);
        Assert.Equal((string.Empty, string.Empty, string.Empty), (entry.Code, entry.Group, entry.CrimeAgainst));
    }

    /// <summary>
    /// These codes describe conduct that is a felony in Texas whatever the facts (aggravated assault,
    /// robbery, kidnapping, rape and the other forcible sex offenses, homicide), so a generic misdemeanor
    /// row can never carry one. A misdemeanor assault is 13B Simple Assault or 13C Intimidation.
    /// </summary>
    [Fact]
    public void SeedFile_Misdemeanors_NeverMapToFelonyOnlyViolentCodes()
    {
        string[] felonyOnly = ["09A", "09B", "100", "11A", "11B", "11C", "120", "13A"];
        foreach (var o in ParseSeedFile().Where(o => o.Level == "Misdemeanor"))
            Assert.False(felonyOnly.Contains(o.Code), $"{o.Name} is a misdemeanor but maps to {o.Code}.");
    }

    [Theory]
    [InlineData("Harassment", "13C", "Person")]
    [InlineData("Reckless Driving", "", "")]
    [InlineData("Rape", "11A", "Person")]
    [InlineData("Simple Assault", "13B", "Person")]
    [InlineData("Assault Causing Bodily Injury", "13B", "Person")]
    [InlineData("Larceny-Theft", "23H", "Property")]
    [InlineData("Theft Under $100", "23H", "Property")]
    [InlineData("Bad Checks", "90Z", "Property")]
    [InlineData("Public Intoxication", "90Z", "Society")]
    [InlineData("Criminal Trespass", "90J", "Society")]
    public void SeedFile_CarriesCorrectedEntries(string name, string code, string crimeAgainst)
    {
        var entry = Assert.Single(ParseSeedFile(), o => o.Name == name);
        Assert.Equal(code, entry.Code);
        Assert.Equal(crimeAgainst, entry.CrimeAgainst);
    }

    [Fact]
    public void EveryCorrection_PointsAtAnEntryInTheSeedFile()
    {
        var offenses = ParseSeedFile();
        foreach (var c in ChargeCodeCorrections.All)
            Assert.Contains(offenses, o => o.Name == c.OffenseName && o.Code == c.UcrCode);
    }

    [Fact]
    public async Task CorrectChargeCodes_UpdatesStaleRowsInPlace_KeepingLocalFields()
    {
        var rapeId = await AddChargeAsync("Forcible Rape", "Part I", "Person", "11A");
        var trespassId = await AddChargeAsync("Criminal Trespass", "Part II", "Property", "90J", "Class B");
        var theftId = await AddChargeAsync("Theft Under $100", "Part II", "Property", "23A", "Class C", isActive: false);

        var changed = await CorrectAsync();

        Assert.Equal(3, changed);
        await using var db = NewDb();
        var rape = await db.Charges.SingleAsync(c => c.Id == rapeId);
        Assert.Equal(("Rape", "11A"), (rape.OffenseName, rape.UcrCode));
        var trespass = await db.Charges.SingleAsync(c => c.Id == trespassId);
        Assert.Equal(("90J", "Society", "Class B"), (trespass.UcrCode, trespass.CrimeAgainst, trespass.StateClass));
        var theft = await db.Charges.SingleAsync(c => c.Id == theftId);
        Assert.Equal(("23H", "Part I"), (theft.UcrCode, theft.UcrCategory));
        Assert.False(theft.IsActive); // active state is the agency's choice
        Assert.Equal(3, await db.Charges.CountAsync());

        Assert.Equal(0, await CorrectAsync()); // idempotent
    }

    [Fact]
    public async Task CorrectChargeCodes_ClearsTrafficCodes_AndMovesHarassmentTo13C()
    {
        var recklessId = await AddChargeAsync("Reckless Driving", "Part II", "Society", "90Z", "Class B");
        var licenseId = await AddChargeAsync("Driving Without License", "Part II", "Society", "90Z", "Class C");
        var insuranceId = await AddChargeAsync("No Insurance (FMFR)", "Part II", "Society", "90Z", "Class C");
        var harassmentId = await AddChargeAsync("Harassment", "Part II", "Person", "90Z", "Class B");

        Assert.Equal(4, await CorrectAsync());

        await using var db = NewDb();
        foreach (var id in new[] { recklessId, licenseId, insuranceId })
        {
            var charge = await db.Charges.SingleAsync(c => c.Id == id);
            Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty),
                (charge.UcrCode, charge.NibrsGroup, charge.CrimeAgainst, charge.UcrCategory));
            Assert.True(charge.IsActive);
        }
        var license = await db.Charges.SingleAsync(c => c.Id == licenseId);
        Assert.Equal(("Driving Without License", "Class C"), (license.OffenseName, license.StateClass)); // level is left alone
        var harassment = await db.Charges.SingleAsync(c => c.Id == harassmentId);
        Assert.Equal(("13C", "Group A", "Person"), (harassment.UcrCode, harassment.NibrsGroup, harassment.CrimeAgainst));

        Assert.Equal(0, await CorrectAsync()); // idempotent
    }

    [Fact]
    public async Task CorrectChargeCodes_LeavesEditedRowsAlone()
    {
        // An admin already moved this one off its seeded classification.
        var id = await AddChargeAsync("Simple Assault", "Part I", "Person", "13C");

        Assert.Equal(0, await CorrectAsync());
        await using var db = NewDb();
        Assert.Equal("13C", (await db.Charges.SingleAsync(c => c.Id == id)).UcrCode);
    }

    [Fact]
    public async Task CorrectChargeCodes_RetiresStaleRow_WhenCorrectedEntryAlreadyExists()
    {
        var staleId = await AddChargeAsync("Bad Checks", "Part II", "Property", "90A");
        var currentId = await AddChargeAsync("Bad Checks", "Part II", "Property", "90Z");

        Assert.Equal(1, await CorrectAsync());
        await using var db = NewDb();
        Assert.False((await db.Charges.SingleAsync(c => c.Id == staleId)).IsActive);
        Assert.True((await db.Charges.SingleAsync(c => c.Id == currentId)).IsActive);
    }

    /// <summary>The corrections are to the Texas seed's rows; another state's rows of the same name are the agency's own.</summary>
    [Fact]
    public async Task CorrectChargeCodes_TouchesOnlyTheSeedStatesRows()
    {
        var staleId = await AddChargeAsync("Bad Checks", "Part II", "Property", "90A");
        var californiaId = await AddChargeAsync("Bad Checks", "Part II", "Property", "90Z", state: "CA");
        var californiaStaleId = await AddChargeAsync("Simple Assault", "Part II", "Person", "13C", state: "CA");

        Assert.Equal(1, await CorrectAsync());
        await using var db = NewDb();
        var corrected = await db.Charges.SingleAsync(c => c.Id == staleId);
        Assert.Equal(("90Z", true), (corrected.UcrCode, corrected.IsActive));
        Assert.True((await db.Charges.SingleAsync(c => c.Id == californiaId)).IsActive);
        Assert.Equal("13C", (await db.Charges.SingleAsync(c => c.Id == californiaStaleId)).UcrCode);
    }

    [Fact]
    public async Task SeedCharges_UpdatesStaleRowInPlace_InsteadOfInsertingDuplicate()
    {
        var staleId = await AddChargeAsync("Simple Assault", "Part II", "Person", "13C");

        await using (var db = NewDb())
        {
            var handler = new SeedChargesHandler(db, new TestTenantProvider(_jurisdictionId, _agencyId));
            await handler.Handle(new SeedChargesCommand(File.ReadAllText(SeedFilePath())), CancellationToken.None);
        }

        await using var check = NewDb();
        var assaults = await check.Charges.Where(c => c.OffenseName == "Simple Assault").ToListAsync();
        var assault = Assert.Single(assaults);
        Assert.Equal(staleId, assault.Id);
        Assert.Equal("13B", assault.UcrCode);
    }

    private async Task<int> CorrectAsync()
    {
        await using var db = NewDb();
        var handler = new CorrectChargeCodesHandler(db, new TestTenantProvider(_jurisdictionId, _agencyId));
        return await handler.Handle(new CorrectChargeCodesCommand(File.ReadAllText(SeedFilePath())), CancellationToken.None);
    }

    private async Task<Guid> AddChargeAsync(
        string name, string category, string crimeAgainst, string code, string? stateClass = null, bool isActive = true,
        string state = UsStates.Texas)
    {
        await using var db = NewDb();
        var group = code.StartsWith("90") ? "Group B" : "Group A";
        var charge = new Charge(_jurisdictionId, _agencyId, state, name, category, group, crimeAgainst, code, OffenseLevels.FromLegacy("Misdemeanor", stateClass)!.Value, false);
        if (!isActive) charge.Deactivate();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private sealed record SeedEntry(string Name, string Code, string Group, string CrimeAgainst, string Category, string Level);

    private static List<SeedEntry> ParseSeedFile()
    {
        var options = new System.Text.Json.JsonDocumentOptions
        {
            CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SeedFilePath()), options);
        return doc.RootElement.GetProperty("offenses").EnumerateArray()
            .Select(e => new SeedEntry(
                e.GetProperty("offenseName").GetString()!,
                e.GetProperty("ucrCode").GetString()!,
                e.GetProperty("nibrsGroup").GetString()!,
                e.GetProperty("crimeAgainst").GetString()!,
                e.GetProperty("ucrCategory").GetString()!,
                e.GetProperty("chargeLevel").GetString()!))
            .ToList();
    }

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
