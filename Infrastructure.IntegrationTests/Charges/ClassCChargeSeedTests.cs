using System.Text.Json;
using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The Texas Class C rows of the charge catalog seed (<c>Documents/charges.tx.json</c>, post-MVP item 8, from the
/// Patrol review's finding 11): the common traffic charges and Class C offenses a patrol officer writes, each with its
/// statute, its base grade and citation eligibility, and no DPS code (the DPS list codes no Class C offense). The
/// statutes were read on 2026-12-20; the seed file's comments say where each was read.
/// </summary>
public sealed class ClassCChargeSeedTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ClassCChargeSeedTests()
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

    /// <summary>The Class C rows that were in the seed before item 8, which gave them their statutes.</summary>
    private static readonly string[] RowsGivenAStatute =
    [
        "Bad Checks", "Public Intoxication", "Disorderly Conduct", "Theft Under $100", "Possession of Drug Paraphernalia",
        "Minor in Possession of Alcohol", "Open Container", "Driving Without License", "No Insurance (FMFR)",
    ];

    /// <summary>The rows item 8 added.</summary>
    private static readonly string[] RowsAdded =
    [
        "Speeding", "Speeding in a School Zone", "Speeding in a Construction or Maintenance Work Zone (Workers Present)",
        "Failure to Control Speed", "Ran Red Light (Steady Red Signal)", "Ran Stop Sign",
        "Failure to Yield Right of Way (Left Turn)", "Failure to Drive in a Single Lane", "Unsafe Lane Change",
        "Following Too Closely", "Failure to Signal Turn or Lane Change", "Expired Registration (Expired License Plate)",
        "Failure to Display Driver's License", "Driving While License Invalid", "Seat Belt Violation (Age 15 or Older)",
        "Child Not Secured by Seat Belt", "Child Passenger Safety Seat Violation", "Texting While Driving (Electronic Messaging)",
        "Assault by Threat", "Assault by Contact", "Criminal Mischief Under $100", "Consumption of Alcohol by a Minor",
    ];

    // Name, statute code, section, NIBRS code ("" for a traffic offense, which the UCR Program does not collect), and
    // whether a citation may be issued (CCP 14.06(b): any Class C misdemeanor but public intoxication).
    [Theory]
    [InlineData("Bad Checks", "PC", "32.41", "90Z", true)]
    [InlineData("Public Intoxication", "PC", "49.02", "90Z", false)]
    [InlineData("Disorderly Conduct", "PC", "42.01", "90C", true)]
    [InlineData("Theft Under $100", "PC", "31.03(e)(1)", "23H", true)]
    [InlineData("Possession of Drug Paraphernalia", "HSC", "481.125(a)", "35B", true)]
    [InlineData("Minor in Possession of Alcohol", "ABC", "106.05", "90G", true)]
    [InlineData("Consumption of Alcohol by a Minor", "ABC", "106.04", "90G", true)]
    [InlineData("Open Container", "PC", "49.031", "90G", true)]
    [InlineData("Assault by Threat", "PC", "22.01(a)(2)", "13C", true)]
    [InlineData("Assault by Contact", "PC", "22.01(a)(3)", "13B", true)]
    [InlineData("Criminal Mischief Under $100", "PC", "28.03(b)(1)(A)", "290", true)]
    [InlineData("Driving Without License", "TRC", "521.021", "", true)]
    [InlineData("No Insurance (FMFR)", "TRC", "601.191", "", true)]
    [InlineData("Speeding", "TRC", "545.351", "", true)]
    [InlineData("Speeding in a School Zone", "TRC", "545.351", "", true)]
    [InlineData("Speeding in a Construction or Maintenance Work Zone (Workers Present)", "TRC", "545.351", "", true)]
    [InlineData("Failure to Control Speed", "TRC", "545.351(b)(2)", "", true)]
    [InlineData("Ran Red Light (Steady Red Signal)", "TRC", "544.007(d)", "", true)]
    [InlineData("Ran Stop Sign", "TRC", "544.010", "", true)]
    [InlineData("Failure to Yield Right of Way (Left Turn)", "TRC", "545.152", "", true)]
    [InlineData("Failure to Drive in a Single Lane", "TRC", "545.060(a)(1)", "", true)]
    [InlineData("Unsafe Lane Change", "TRC", "545.060(a)(2)", "", true)]
    [InlineData("Following Too Closely", "TRC", "545.062", "", true)]
    [InlineData("Failure to Signal Turn or Lane Change", "TRC", "545.104", "", true)]
    [InlineData("Expired Registration (Expired License Plate)", "TRC", "502.407", "", true)]
    [InlineData("Failure to Display Driver's License", "TRC", "521.025", "", true)]
    [InlineData("Driving While License Invalid", "TRC", "521.457", "", true)]
    [InlineData("Seat Belt Violation (Age 15 or Older)", "TRC", "545.413(a)", "", true)]
    [InlineData("Child Not Secured by Seat Belt", "TRC", "545.413(b)", "", true)]
    [InlineData("Child Passenger Safety Seat Violation", "TRC", "545.412", "", true)]
    [InlineData("Texting While Driving (Electronic Messaging)", "TRC", "545.4251", "", true)]
    public async Task SeedFile_GivesEachClassCRow_ItsStatute_BaseGrade_AndNibrsCode(
        string name, string statuteCode, string citation, string nibrsCode, bool citationEligible)
    {
        await SeedAsync(SeedJson());

        await using var db = NewDb();
        var charge = await db.Charges.SingleAsync(c => c.OffenseName == name);
        Assert.True(charge.IsActive);
        Assert.Equal(UsStates.Texas, charge.State);
        Assert.Equal(OffenseLevel.ClassCMisdemeanor, charge.OffenseLevel);
        Assert.Equal(("Misdemeanor", "Class C"), (charge.ChargeLevel, charge.StateClass));
        Assert.Equal(citationEligible, charge.IsCitationEligible);
        Assert.Equal((statuteCode, citation), (charge.StatuteCode, charge.StatuteCitation));
        // The DPS list (version 20) codes no Class C offense, only 43 generic codes by subject, so no row carries one.
        Assert.Null(charge.DpsOffenseCode);
        Assert.Null(charge.DpsListVersion);

        Assert.Equal(nibrsCode, charge.UcrCode);
        if (nibrsCode == "")
        {
            Assert.Equal(("", "", ""), (charge.NibrsGroup, charge.CrimeAgainst, charge.UcrCategory));
            return;
        }
        var offense = NibrsOffenses.Find(nibrsCode)!;
        Assert.Equal(offense.GroupName, charge.NibrsGroup);
        if (offense.Group == NibrsOffenseGroup.GroupA)
            Assert.Equal(offense.CrimeAgainst, charge.CrimeAgainst);
    }

    [Fact]
    public async Task EveryClassCRowOfTheSeed_CitesAStatute()
    {
        await SeedAsync(SeedJson());

        await using var db = NewDb();
        var classC = await db.Charges.Where(c => c.OffenseLevel == OffenseLevel.ClassCMisdemeanor).ToListAsync();
        Assert.Equal(RowsGivenAStatute.Length + RowsAdded.Length + 2, classC.Count); // and the two refusal rows
        Assert.All(classC, c => Assert.False(
            string.IsNullOrWhiteSpace(c.StatuteCode) || string.IsNullOrWhiteSpace(c.StatuteCitation),
            $"{c.OffenseName} is Class C but cites no statute."));
    }

    [Theory]
    [InlineData("TRC 545.351")]
    [InlineData("trc 545.351")]
    [InlineData("545.351")]
    public async Task AStatuteSearch_FindsTheSpeedingRows(string term)
    {
        await SeedAsync(SeedJson());

        var found = await SearchAsync(new SearchChargesQuery(term, CitationEligibleOnly: true));

        Assert.Equal(
            ["Failure to Control Speed", "Speeding", "Speeding in a Construction or Maintenance Work Zone (Workers Present)", "Speeding in a School Zone"],
            found.Select(c => c.OffenseName).Order());
    }

    // "speeding" is also shorthand for TRC 545.351 (post-MVP item 11), so it adds that section's fourth row, Failure to
    // Control Speed, after the three named for speeding.
    [Theory]
    [InlineData("speeding", 4)]
    [InlineData("red light", 1)]
    [InlineData("stop sign", 1)]
    [InlineData("seat belt", 2)]
    [InlineData("insurance", 1)]
    public async Task APatrolWord_FindsItsRows_OnTheCitationsPicker(string term, int expected)
    {
        await SeedAsync(SeedJson());

        var found = await SearchAsync(new SearchChargesQuery(term, CitationEligibleOnly: true));

        Assert.Equal(expected, found.Count);
        Assert.All(found, c => Assert.True(c.IsCitationEligible));
    }

    [Fact]
    public async Task TheTextingRow_IsInEffectFromItsStatutesDate()
    {
        await SeedAsync(SeedJson());
        const string texting = "Texting While Driving (Electronic Messaging)";

        // H.B. 62 (85th Legislature) added TRC 545.4251 effective 2017-09-01, so an offense date before that is
        // offered no texting charge (roadmap 1.2, section 2A).
        var before = await SearchAsync(new SearchChargesQuery("texting", EffectiveOn: new DateOnly(2017, 8, 31)));
        var on = await SearchAsync(new SearchChargesQuery("texting", EffectiveOn: new DateOnly(2017, 9, 1)));

        Assert.DoesNotContain(before, c => c.OffenseName == texting);
        Assert.Contains(on, c => c.OffenseName == texting);
    }

    [Fact]
    public async Task TrafficRows_GoOnACitation_WhichPrintsTheirStatutes()
    {
        await SeedAsync(SeedJson());
        await using var db = NewDb();
        var ids = await db.Charges.Where(c => c.OffenseName == "Speeding" || c.OffenseName == "Ran Stop Sign")
            .Select(c => c.Id).ToListAsync();
        var citation = new Citation(_jurisdictionId, _agencyId, "Stop sign at 14th St and H Ave", new DateTime(2026, 6, 2, 22, 15, 0), "CT-1");
        db.Citations.Add(citation);
        foreach (var id in ids)
            db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citation.Id, id, Guid.NewGuid()));
        await db.SaveChangesAsync();

        // What the Texas citation prints in its "Sec." blank when the officer leaves it empty: each linked charge's
        // statute, in offense name order.
        await using var check = NewDb();
        var statute = await new GetCitationChargeStatuteHandler(check, Tenant())
            .Handle(new GetCitationChargeStatuteQuery(citation.Id), CancellationToken.None);
        Assert.Equal("TRC 544.010; TRC 545.351", statute?.Text);
    }

    [Fact]
    public async Task Reseed_OfACatalogSeededBeforeItem8_AddsTheNewRows_AndGivesTheOthersTheirStatutesInPlace()
    {
        // The catalog as the file seeded it before item 8: no new rows, and the Class C rows without a statute.
        var before = await SeedAsync(AsBeforeItem8(SeedJson()));
        Dictionary<string, Guid> original;
        Guid citationId;
        await using (var db = NewDb())
        {
            Assert.False(await db.Charges.AnyAsync(c => RowsAdded.Contains(c.OffenseName)));
            original = await db.Charges.Where(c => RowsGivenAStatute.Contains(c.OffenseName))
                .ToDictionaryAsync(c => c.OffenseName, c => c.Id);
            Assert.Equal(RowsGivenAStatute.Length, original.Count);
            Assert.All(await db.Charges.Where(c => RowsGivenAStatute.Contains(c.OffenseName)).ToListAsync(),
                c => Assert.Null(c.StatuteCitation));

            // A citation written then, for no insurance.
            var citation = new Citation(_jurisdictionId, _agencyId, "No insurance after a collision", new DateTime(2026, 6, 2, 22, 15, 0), "CT-1");
            db.Citations.Add(citation);
            db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citation.Id, original["No Insurance (FMFR)"], Guid.NewGuid()));
            await db.SaveChangesAsync();
            citationId = citation.Id;
        }

        var reseeded = await SeedAsync(SeedJson());

        // Only the new rows are inserted; every row already there is matched on its name and NIBRS code and updated.
        Assert.Equal(RowsAdded.Length, reseeded.Inserted);
        Assert.Equal(before.Inserted, reseeded.Updated);
        await using (var check = NewDb())
        {
            foreach (var (name, id) in original)
            {
                var row = await check.Charges.SingleAsync(c => c.OffenseName == name);
                Assert.Equal(id, row.Id);
                Assert.NotNull(row.StatuteCitation);
            }
            Assert.Equal(RowsAdded.Order(), (await check.Charges.Where(c => RowsAdded.Contains(c.OffenseName))
                .Select(c => c.OffenseName).ToListAsync()).Order());
            Assert.Equal([original["No Insurance (FMFR)"]],
                await check.CitationChargeLinks.Where(l => l.CitationId == citationId).Select(l => l.ChargeId).ToListAsync());
        }

        // A further re-seed adds nothing.
        Assert.Equal(0, (await SeedAsync(SeedJson())).Inserted);
    }

    /// <summary>The seed file as it was before item 8: without the rows it added, and without the statutes it gave.</summary>
    private static string AsBeforeItem8(string seedJson)
    {
        var root = JsonNode.Parse(seedJson, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!;
        var offenses = root["offenses"]!.AsArray();
        foreach (var name in RowsAdded)
            offenses.Remove(Assert.Single(offenses, o => (string?)o!["offenseName"] == name));
        foreach (var name in RowsGivenAStatute)
        {
            var row = Assert.Single(offenses, o => (string?)o!["offenseName"] == name)!.AsObject();
            Assert.True(row.Remove("statuteCode") && row.Remove("statuteCitation"));
        }
        return root.ToJsonString();
    }

    private async Task<ChargeSeedResult> SeedAsync(string json)
    {
        await using var db = NewDb();
        return await new SeedChargesHandler(db, Tenant()).Handle(new SeedChargesCommand(json), CancellationToken.None);
    }

    private async Task<IReadOnlyList<ChargeDto>> SearchAsync(SearchChargesQuery query)
    {
        await using var db = NewDb();
        return await new SearchChargesHandler(db, Tenant()).Handle(query, CancellationToken.None);
    }

    private static string SeedJson() => File.ReadAllText(ChargeSeedFile.Path);

    private TestTenantProvider Tenant() => new(_jurisdictionId, _agencyId);

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
