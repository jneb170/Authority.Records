using System.Text.Json;
using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.ActivateCharge;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// Offense levels and citation eligibility in the charge catalog seed (<c>Documents/charges.tx.json</c>),
/// checked against the Texas Penal Code and the DPS offense code list (version 20) on 2026-11-25,
/// the specific fraud rows that replace the retired generic "Fraud" row (#210, checked 2026-11-26), the two
/// Class C Failure to Identify rows, for refusal after arrest, PC 38.02(a) (#210), and for a detained driver's
/// refusal, PC 38.02(b-1) (owner's decision of 2026-11-26), neither of which has a DPS code,
/// how an incident, arrest or citation keeps a retired row it carries but links none anew,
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
    [InlineData("Credit Card or Debit Card Abuse", OffenseLevel.StateJailFelony, false)]                          // PC 32.31, DPS 26050014
    [InlineData("Fraudulent Use or Possession of Identifying Information (Fewer Than 5 Items)", OffenseLevel.StateJailFelony, false)] // PC 32.51(c)(1), DPS 26040042
    // PC 38.02, read 2026-11-26: false information, (b), is Class B under (c)(2); refusal after a lawful arrest,
    // (a), and a detained driver's refusal, (b-1), are Class C under (c)(1), and CCP 14.06(b) allows a citation
    // for either.
    [InlineData("Failure to Identify", OffenseLevel.ClassBMisdemeanor, false)]
    [InlineData(RefusalAfterArrest, OffenseLevel.ClassCMisdemeanor, true)]
    [InlineData(RefusalByDetainedDriver, OffenseLevel.ClassCMisdemeanor, true)]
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

    // Statute, level, DPS code and literal: DPS offense code list version 20 (Documents/dps/v20offensecodes.xls,
    // sheet "Version 20 Code Order"). NIBRS code: Texas UCR Offense Code Table (Documents/dps/txucroffensecodetable.xlsx,
    // sheet "TX Code Table 12.2025"), where each of these DPS codes maps to the one NIBRS code below (#210).
    [Theory]
    [InlineData("Credit Card or Debit Card Abuse", "32.31", "26050014", "26B")]                          // CREDIT CARD OR DEBIT CARD ABUSE
    [InlineData("Fraudulent Use or Possession of Identifying Information (Fewer Than 5 Items)", "32.51(c)(1)", "26040042", "26A")] // FRAUD USE/POSS IDENTIFYING INFO # OF ITEMS <5
    public async Task SeedFile_GivesTheSpecificFraudRows_TheirDpsStatuteAndNibrsCode(
        string name, string citation, string dpsCode, string nibrsCode)
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var db = NewDb();
        var charge = await db.Charges.SingleAsync(c => c.OffenseName == name);
        Assert.True(charge.IsActive);
        Assert.Equal("PC", charge.StatuteCode);
        Assert.Equal(citation, charge.StatuteCitation);
        Assert.Equal(dpsCode, charge.DpsOffenseCode);
        Assert.Equal(nibrsCode, charge.UcrCode);
        var offense = NibrsOffenses.Find(nibrsCode)!;
        Assert.Equal("Property", charge.CrimeAgainst);
        Assert.Equal(offense.CrimeAgainst, charge.CrimeAgainst);
        Assert.Equal(offense.GroupName, charge.NibrsGroup);
    }

    [Theory]
    [InlineData(RefusalAfterArrest, "38.02(a)")]
    [InlineData(RefusalByDetainedDriver, "38.02(b-1)")]
    public async Task SeedFile_GivesEachRefusalRow_ItsStatuteAndNibrsCode_AndNoDpsCode(string name, string citation)
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var db = NewDb();
        var refusal = await db.Charges.SingleAsync(c => c.OffenseName == name);
        Assert.True(refusal.IsActive);
        Assert.Equal(("PC", citation), (refusal.StatuteCode, refusal.StatuteCitation));
        // The DPS list has no code for either (its Class C codes are generic), and the owner chose no code over the
        // generic 48999999 OBSTRUCT POLICE CLASS C (#210 for (a), 2026-11-26 for (b-1)), so none is stored and none
        // can print.
        Assert.Null(refusal.DpsOffenseCode);
        Assert.Null(refusal.DpsListVersion);
        // 90Z, All Other Offenses: a Group B code, reported only on an arrest, like the Class B row's. The Texas UCR
        // table maps the higher grades of both, 48990008 (38.02(d)(1)) and 48990031 (38.02(d-1)), to 90Z.
        Assert.Equal("90Z", refusal.UcrCode);
        var offense = NibrsOffenses.Find("90Z")!;
        Assert.Equal(offense.GroupName, refusal.NibrsGroup);
        Assert.Equal("Society", refusal.CrimeAgainst);
        // S.B. 1551 added (b-1) effective 2023-09-01; (a) has applied throughout (roadmap 1.2, section 2A).
        Assert.Equal(citation == "38.02(b-1)" ? new DateOnly(2023, 9, 1) : null, refusal.EffectiveFrom);
        Assert.Null(refusal.EffectiveTo);
    }

    [Fact]
    public async Task Reseeding_GivesARowSeededWithoutAPeriodTheFilesPeriod()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        await using (var db = NewDb())
        {
            var row = await db.Charges.SingleAsync(c => c.OffenseName == RefusalByDetainedDriver);
            row.SetEffectivePeriod(null, null);
            await db.SaveChangesAsync();
        }

        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var check = NewDb();
        Assert.Equal(new DateOnly(2023, 9, 1), (await check.Charges.SingleAsync(c => c.OffenseName == RefusalByDetainedDriver)).EffectiveFrom);
    }

    [Fact]
    public async Task SeedFile_OffersTheThreeFailureToIdentifyRows_EachWithItsOwnLevelAndStatute()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        // The Class B row stays 90Z although the Texas UCR table maps the DPS false-information codes to "26A, 26C":
        // the owner decided in #196 that those fraud codes need something of value obtained. It also stands for the
        // Class B grades of both refusals, (d)(1) and (d-1), which depend on facts shown at trial.
        await using (var db = NewDb())
        {
            var classB = await db.Charges.SingleAsync(c => c.OffenseName == "Failure to Identify");
            Assert.Equal(("90Z", "Group B", "Society"), (classB.UcrCode, classB.NibrsGroup, classB.CrimeAgainst));
        }

        // A search for the offense offers the three rows, told apart by name, level and statute. The two that cite a
        // statute come first, the Class B row, which cites none, last (SearchChargesHandler, write-flow audit item 6).
        var offered = await SearchAsync(new SearchChargesQuery(Term: "Failure to Identify"));
        Assert.Equal(
            [
                (RefusalAfterArrest, "Class C misdemeanor", "PC 38.02(a)", "90Z"),
                (RefusalByDetainedDriver, "Class C misdemeanor", "PC 38.02(b-1)", "90Z"),
                ("Failure to Identify", "Class B misdemeanor", null, "90Z"),
            ],
            offered.Select(c => (c.OffenseName, c.LevelLabel, c.StatuteLabel, c.NibrsLabel)).ToList());
        Assert.All(offered, c => Assert.Null(c.DpsOffenseCode));

        // A statute search finds each by its own subsection, and both under the section.
        var bySection = (await SearchAsync(new SearchChargesQuery(Term: "PC 38.02"))).Select(c => c.OffenseName).ToList();
        Assert.Contains(RefusalAfterArrest, bySection);
        Assert.Contains(RefusalByDetainedDriver, bySection);
        Assert.Equal([RefusalAfterArrest],
            (await SearchAsync(new SearchChargesQuery(Term: "PC 38.02(a)"))).Select(c => c.OffenseName).ToList());
        Assert.Equal([RefusalByDetainedDriver],
            (await SearchAsync(new SearchChargesQuery(Term: "PC 38.02(b-1)"))).Select(c => c.OffenseName).ToList());
    }

    [Theory]
    [InlineData(RefusalAfterArrest, "PC 38.02(a)")]
    [InlineData(RefusalByDetainedDriver, "PC 38.02(b-1)")]
    public async Task RefusalRow_GoesOnACitation_WhichPrintsItsStatute(string name, string printed)
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        Guid refusalId;
        await using (var db = NewDb())
            refusalId = (await db.Charges.SingleAsync(c => c.OffenseName == name)).Id;
        var citationId = await AddCitationAsync("CT-1");

        // The citation link takes it: an active Texas row that is eligible for citation use.
        await SaveCitationAsync(citationId, [refusalId]);

        await using var check = NewDb();
        Assert.Equal([refusalId], await check.CitationChargeLinks.Where(l => l.CitationId == citationId).Select(l => l.ChargeId).ToListAsync());
        // What the Texas citation prints in its "Sec." blank when the officer leaves it empty: the statute alone,
        // since the citation never prints a DPS code and this row has none.
        var statute = await new GetCitationChargeStatuteHandler(check, new TestTenantProvider(_jurisdictionId, _agencyId))
            .Handle(new GetCitationChargeStatuteQuery(citationId), CancellationToken.None);
        Assert.Equal(printed, statute?.Text);
    }

    /// <summary>
    /// Catalogs seeded before a refusal row was added: before #210 added the row for refusal after arrest (neither
    /// refusal row), and before the row for a detained driver's refusal (that one only).
    /// </summary>
    public static TheoryData<string[]> CatalogsSeededBeforeARefusalRow => new()
    {
        new[] { RefusalAfterArrest, RefusalByDetainedDriver },
        new[] { RefusalByDetainedDriver },
    };

    [Theory]
    [MemberData(nameof(CatalogsSeededBeforeARefusalRow))]
    public async Task Reseed_OfACatalogSeededBeforeARefusalRow_AddsIt_AndLeavesTheFailureToIdentifyRowsAndTheirLinksAlone(string[] missing)
    {
        // A catalog seeded from the file as it was then, with each Failure to Identify row it has on an incident, an
        // arrest and a citation.
        var before = await SeedAsync(WithoutOffenses(File.ReadAllText(SeedFilePath()), missing));
        var incidentId = await AddIncidentAsync("INC-1");
        var arrestId = await AddArrestAsync(await AddNameAsync(), "A26-0001");
        var citationId = await AddCitationAsync("CT-1");
        List<Charge> originals;
        await using (var db = NewDb())
        {
            Assert.False(await db.Charges.AnyAsync(c => missing.Contains(c.OffenseName)));
            originals = await db.Charges.AsNoTracking().Where(c => c.OffenseName.StartsWith("Failure to Identify"))
                .OrderBy(c => c.OffenseName).ToListAsync();
            Assert.Equal(3 - missing.Length, originals.Count);
            foreach (var original in originals)
            {
                db.IncidentChargeLinks.Add(new IncidentChargeLink(_jurisdictionId, incidentId, original.Id, Guid.NewGuid()));
                db.ArrestChargeLinks.Add(new ArrestChargeLink(_jurisdictionId, arrestId, original.Id, Guid.NewGuid()));
                if (original.IsCitationEligible)
                    db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citationId, original.Id, Guid.NewGuid()));
            }
            await db.SaveChangesAsync();
        }
        var originalIds = originals.Select(c => c.Id).ToList();

        var reseeded = await SeedAsync(File.ReadAllText(SeedFilePath()));

        // Only the missing rows are new; every row already there is matched, not inserted again.
        Assert.Equal(missing.Length, reseeded.Inserted);
        Assert.Equal(before.Inserted, reseeded.Updated);
        await using (var check = NewDb())
        {
            var added = await check.Charges.Where(c => missing.Contains(c.OffenseName)).ToListAsync();
            Assert.Equal(missing.Order(), added.Select(c => c.OffenseName).Order());
            Assert.All(added, c => Assert.Equal(
                (OffenseLevel.ClassCMisdemeanor, true, "90Z", (string?)null), (c.OffenseLevel!.Value, c.IsCitationEligible, c.UcrCode, c.DpsOffenseCode)));
            Assert.DoesNotContain(added, c => originalIds.Contains(c.Id));

            // Each row already there is the same row, with the same name, level, codes and status.
            foreach (var original in originals)
            {
                var row = Assert.Single(await check.Charges.Where(c => c.OffenseName == original.OffenseName).ToListAsync());
                Assert.Equal(original.Id, row.Id);
                Assert.Equal(
                    (original.OffenseLevel, original.ChargeLevel, original.StateClass, original.UcrCode, original.NibrsGroup, original.CrimeAgainst),
                    (row.OffenseLevel, row.ChargeLevel, row.StateClass, row.UcrCode, row.NibrsGroup, row.CrimeAgainst));
                Assert.Equal(
                    (original.StatuteCode, original.StatuteCitation, original.DpsOffenseCode, original.IsCitationEligible, original.IsActive),
                    (row.StatuteCode, row.StatuteCitation, row.DpsOffenseCode, row.IsCitationEligible, row.IsActive));
            }

            // Records charged with them still are, and with nothing else.
            Assert.Equal(originalIds.Order(), (await check.ArrestChargeLinks.Where(l => l.ArrestId == arrestId).Select(l => l.ChargeId).ToListAsync()).Order());
            Assert.Equal(
                originals.Where(c => c.IsCitationEligible).Select(c => c.Id).Order(),
                (await check.CitationChargeLinks.Where(l => l.CitationId == citationId).Select(l => l.ChargeId).ToListAsync()).Order());
            var addedIds = added.Select(c => c.Id).ToList();
            Assert.False(await check.IncidentChargeLinks.AnyAsync(l => addedIds.Contains(l.ChargeId)));
            Assert.False(await check.ArrestChargeLinks.AnyAsync(l => addedIds.Contains(l.ChargeId)));
            Assert.False(await check.CitationChargeLinks.AnyAsync(l => addedIds.Contains(l.ChargeId)));
        }
        await using (var db = NewDb())
        {
            var linked = await new GetChargesByIncidentHandler(db).Handle(new GetChargesByIncidentQuery(incidentId), CancellationToken.None);
            Assert.Equal(
                originals.Select(c => (c.Id, c.OffenseName)).Order(),
                linked.Select(c => (c.ChargeId, c.OffenseName)).Order());
        }

        // A further re-seed adds nothing.
        Assert.Equal(0, (await SeedAsync(File.ReadAllText(SeedFilePath()))).Inserted);
        await using (var check = NewDb())
            Assert.Equal(3, await check.Charges.CountAsync(c => c.OffenseName.StartsWith("Failure to Identify")));
    }

    [Fact]
    public async Task SeedFile_SeedsTheGenericFraudRow_Retired()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var db = NewDb();
        var fraud = await db.Charges.SingleAsync(c => c.OffenseName == "Fraud");
        Assert.False(fraud.IsActive);
        Assert.Equal("26A", fraud.UcrCode);

        var offered = await SearchAsync(new SearchChargesQuery(Term: "Fraud"));
        Assert.DoesNotContain(offered, c => c.Id == fraud.Id);
    }

    [Fact]
    public async Task Reseed_RetiresTheGenericFraudRow_InPlace_AndRecordsLinkedToItStillResolve()
    {
        // A catalog seeded before #210: the generic Fraud row, active, linked to an incident.
        var incidentId = await AddIncidentAsync("INC-1");
        Guid fraudId;
        await using (var db = NewDb())
        {
            var fraud = new Charge(_jurisdictionId, _agencyId, UsStates.Texas, "Fraud", "Part II", "Group A", "Property", "26A",
                OffenseLevel.MisdemeanorUnspecified, false);
            db.Charges.Add(fraud);
            db.IncidentChargeLinks.Add(new IncidentChargeLink(_jurisdictionId, incidentId, fraud.Id, Guid.NewGuid()));
            await db.SaveChangesAsync();
            fraudId = fraud.Id;
        }

        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using (var check = NewDb())
        {
            // The same row, now inactive: not deleted, not duplicated.
            var fraud = Assert.Single(await check.Charges.Where(c => c.OffenseName == "Fraud").ToListAsync());
            Assert.Equal(fraudId, fraud.Id);
            Assert.False(fraud.IsActive);
            Assert.True(await check.Charges.AnyAsync(c => c.OffenseName == "Credit Card or Debit Card Abuse" && c.IsActive));
        }

        // The incident still shows the charge it was linked to.
        await using (var db = NewDb())
        {
            var linked = await new GetChargesByIncidentHandler(db).Handle(new GetChargesByIncidentQuery(incidentId), CancellationToken.None);
            var charge = Assert.Single(linked);
            Assert.Equal(fraudId, charge.ChargeId);
            Assert.Equal("Fraud", charge.OffenseName);
        }

        // New entry no longer offers it or links it; the admin list (inactive included) still has it.
        Assert.DoesNotContain(await SearchAsync(new SearchChargesQuery()), c => c.Id == fraudId);
        Assert.Contains(await SearchAsync(new SearchChargesQuery(IncludeInactive: true)), c => c.Id == fraudId);
        var otherIncident = await AddIncidentAsync("INC-2");
        await using (var db = NewDb())
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new LinkChargeToIncidentHandler(db, new UserTenantProvider(_jurisdictionId, _agencyId))
                    .Handle(new LinkChargeToIncidentCommand(otherIncident, fraudId), CancellationToken.None));
            Assert.Contains("active", ex.Message);
        }
    }

    [Fact]
    public async Task Reseed_LeavesTheRetiredFraudRowInactive_WithoutRetiringItAgain()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        Guid fraudId;
        await using (var db = NewDb())
            fraudId = (await db.Charges.SingleAsync(c => c.OffenseName == "Fraud")).Id;

        var reseeded = await SeedAsync(File.ReadAllText(SeedFilePath()));

        Assert.Equal(0, reseeded.Inserted);
        await using var check = NewDb();
        var fraud = Assert.Single(await check.Charges.Where(c => c.OffenseName == "Fraud").ToListAsync());
        Assert.Equal(fraudId, fraud.Id);
        Assert.False(fraud.IsActive);
        // Retired once, when first seeded: a re-seed over the inactive row records no second deactivation.
        Assert.Equal(1, await check.OutboxMessages.CountAsync(o =>
            o.AggregateId == fraudId && o.Type.Contains(nameof(ChargeDeactivatedDomainEvent))));
    }

    [Fact]
    public async Task Reseed_RetiresTheFraudRowAgain_AfterAnAdminReactivatedIt()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        Guid fraudId;
        await using (var db = NewDb())
        {
            fraudId = (await db.Charges.SingleAsync(c => c.OffenseName == "Fraud")).Id;
            await new ActivateChargeHandler(db, new UserTenantProvider(_jurisdictionId, _agencyId)).Handle(new ActivateChargeCommand(fraudId), CancellationToken.None);
        }
        await using (var db = NewDb())
            Assert.True((await db.Charges.SingleAsync(c => c.Id == fraudId)).IsActive);

        // A re-seed overwrites the rows it seeded, retirement included, as it does their codes and levels.
        await SeedAsync(File.ReadAllText(SeedFilePath()));

        await using var check = NewDb();
        var fraud = Assert.Single(await check.Charges.Where(c => c.OffenseName == "Fraud").ToListAsync());
        Assert.Equal(fraudId, fraud.Id);
        Assert.False(fraud.IsActive);
    }

    [Fact]
    public async Task SaveIncidentPage_KeepsTheRetiredFraudRowAReportCarries_ButLinksItToNoNewReport()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        var incidentId = await AddIncidentAsync("INC-1");
        Guid fraudId;
        await using (var db = NewDb())
        {
            // A report charged with the generic Fraud row before it was retired.
            fraudId = (await db.Charges.SingleAsync(c => c.OffenseName == "Fraud")).Id;
            db.IncidentChargeLinks.Add(new IncidentChargeLink(_jurisdictionId, incidentId, fraudId, Guid.NewGuid()));
            await db.SaveChangesAsync();
        }

        // Saving the report again with the charge it already carries is not a new link, so it is not refused.
        await SaveIncidentAsync(incidentId, [fraudId]);

        var otherIncident = await AddIncidentAsync("INC-2");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveIncidentAsync(otherIncident, [fraudId]));
        Assert.Equal("Only active charges can be linked.", ex.Message);

        await using var check = NewDb();
        Assert.Equal([incidentId], await check.IncidentChargeLinks.Where(l => l.ChargeId == fraudId).Select(l => l.IncidentId).ToListAsync());
    }

    [Fact]
    public async Task SaveArrestPage_KeepsTheRetiredFraudRowAnArrestCarries_ButLinksItToNoNewArrest()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        var nameId = await AddNameAsync();
        var arrestId = await AddArrestAsync(nameId, "A26-0001");
        Guid fraudId, cardAbuseId;
        await using (var db = NewDb())
        {
            // An arrest charged with the generic Fraud row before it was retired.
            fraudId = (await db.Charges.SingleAsync(c => c.OffenseName == "Fraud")).Id;
            cardAbuseId = (await db.Charges.SingleAsync(c => c.OffenseName == "Credit Card or Debit Card Abuse")).Id;
            db.ArrestChargeLinks.Add(new ArrestChargeLink(_jurisdictionId, arrestId, fraudId, Guid.NewGuid()));
            await db.SaveChangesAsync();
        }

        // Saving the arrest again with the charge it already carries, and a new active one, refuses neither.
        await SaveArrestAsync(arrestId, [fraudId, cardAbuseId]);

        var otherArrest = await AddArrestAsync(nameId, "A26-0002");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveArrestAsync(otherArrest, [fraudId]));
        Assert.Equal("Only active charges can be linked.", ex.Message);

        await using var check = NewDb();
        Assert.Equal([arrestId], await check.ArrestChargeLinks.Where(l => l.ChargeId == fraudId).Select(l => l.ArrestId).ToListAsync());
        Assert.Equal(2, await check.ArrestChargeLinks.CountAsync(l => l.ArrestId == arrestId));
        Assert.False(await check.ArrestChargeLinks.AnyAsync(l => l.ArrestId == otherArrest));
    }

    [Fact]
    public async Task SaveCitationPage_KeepsARetiredOrUncitableChargeACitationCarries_ButLinksNeitherToANewCitation()
    {
        await SeedAsync(File.ReadAllText(SeedFilePath()));
        var citationId = await AddCitationAsync("CT-1");
        Guid disorderlyId, badChecksId;
        await using (var db = NewDb())
        {
            // A citation written for two Class C charges. The agency has since retired the first row and taken the
            // second off citation use; the first is still citation eligible, the second still active.
            var disorderly = await db.Charges.SingleAsync(c => c.OffenseName == "Disorderly Conduct");
            var badChecks = await db.Charges.SingleAsync(c => c.OffenseName == "Bad Checks");
            db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citationId, disorderly.Id, Guid.NewGuid()));
            db.CitationChargeLinks.Add(new CitationChargeLink(_jurisdictionId, citationId, badChecks.Id, Guid.NewGuid()));
            await db.SaveChangesAsync();

            disorderly.Deactivate();
            badChecks.Update(badChecks.OffenseName, badChecks.UcrCategory, badChecks.NibrsGroup, badChecks.CrimeAgainst,
                badChecks.UcrCode, badChecks.OffenseLevel!.Value, isCitationEligible: false,
                badChecks.StatuteCode, badChecks.StatuteCitation, badChecks.DpsOffenseCode);
            await db.SaveChangesAsync();
            (disorderlyId, badChecksId) = (disorderly.Id, badChecks.Id);
        }

        // Saving the citation again with the charges it already carries makes no new link, so neither is refused.
        await SaveCitationAsync(citationId, [disorderlyId, badChecksId]);

        // On another citation each is a new link: one to a retired row, one to a row not eligible for citation use.
        var otherCitation = await AddCitationAsync("CT-2");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveCitationAsync(otherCitation, [disorderlyId]));
        Assert.Equal("Only active charges can be linked.", ex.Message);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveCitationAsync(otherCitation, [badChecksId]));
        Assert.Equal("This charge is not eligible for citation use.", ex.Message);

        await using var check = NewDb();
        Assert.Equal(2, await check.CitationChargeLinks.CountAsync(l => l.CitationId == citationId));
        Assert.False(await check.CitationChargeLinks.AnyAsync(l => l.CitationId == otherCitation));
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

    private async Task<ChargeSeedResult> SeedAsync(string json)
    {
        await using var db = NewDb();
        var handler = new SeedChargesHandler(db, new TestTenantProvider(_jurisdictionId, _agencyId));
        return await handler.Handle(new SeedChargesCommand(json), CancellationToken.None);
    }

    private async Task SaveIncidentAsync(Guid incidentId, IReadOnlyCollection<Guid> add)
    {
        await using var db = NewDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        var tenant = new UserTenantProvider(_jurisdictionId, _agencyId);
        var handler = new SaveIncidentPageHandler(db, tenant, new UserModificationContext(tenant.GetUserId()), new Modules.Records.Application.Common.Behaviors.NullCurrentUserContext());
        await handler.Handle(new SaveIncidentPageCommand(incidentId,
            new IncidentDetails { Description = incident.Description, IncidentNum = incident.IncidentNum, LocalNum = incident.LocalNum },
            ChargeIdsToAdd: add), CancellationToken.None);
    }

    private async Task SaveArrestAsync(Guid arrestId, IReadOnlyCollection<Guid> add)
    {
        await using var db = NewDb();
        var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        var tenant = new UserTenantProvider(_jurisdictionId, _agencyId);
        var handler = new SaveArrestPageHandler(db, tenant, new UserModificationContext(tenant.GetUserId()));
        await handler.Handle(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId,
            arrest.ArrestNum, ChargeIdsToAdd: add), CancellationToken.None);
    }

    private async Task SaveCitationAsync(Guid citationId, IReadOnlyCollection<Guid> add)
    {
        await using var db = NewDb();
        var citation = await db.Citations.SingleAsync(c => c.Id == citationId);
        var tenant = new UserTenantProvider(_jurisdictionId, _agencyId);
        var handler = new SaveCitationPageHandler(db, tenant, new UserModificationContext(tenant.GetUserId()));
        await handler.Handle(new SaveCitationPageCommand(citationId, citation.DefendantNameId, citation.Description, citation.IssueDate,
            citation.CourtId, citation.CitationNum, ChargeIdsToAdd: add), CancellationToken.None);
    }

    private async Task<IReadOnlyList<Modules.Records.Application.DTOs.ChargeDto>> SearchAsync(SearchChargesQuery query)
    {
        await using var db = NewDb();
        return await new SearchChargesHandler(db, new TestTenantProvider(_jurisdictionId, _agencyId)).Handle(query, CancellationToken.None);
    }

    private async Task<Guid> AddIncidentAsync(string number)
    {
        await using var db = NewDb();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { Description = "Card used at a gas station", IncidentNum = number, LocalNum = number },
        });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    private async Task<Guid> AddNameAsync()
    {
        await using var db = NewDb();
        var name = new Name(_jurisdictionId, _agencyId, NameTypes.Person, "DOYLE", "MARTY", null, null, null,
            new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
        db.Names.Add(name);
        await db.SaveChangesAsync();
        return name.Id;
    }

    private async Task<Guid> AddArrestAsync(Guid nameId, string number)
    {
        await using var db = NewDb();
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, nameId, new DateTime(2026, 6, 1, 14, 30, 0), number);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> AddCitationAsync(string number)
    {
        await using var db = NewDb();
        var citation = new Citation(_jurisdictionId, _agencyId, "Disturbance outside a bar", new DateTime(2026, 6, 2, 22, 15, 0), number);
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private const string RefusalAfterArrest = "Failure to Identify (Refusal After Arrest)";
    private const string RefusalByDetainedDriver = "Failure to Identify (Refusal by Detained Driver)";

    /// <summary>The seed file with some entries taken out, as the file was before those entries were added.</summary>
    private static string WithoutOffenses(string seedJson, IEnumerable<string> offenseNames)
    {
        var root = JsonNode.Parse(seedJson, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!;
        var offenses = root["offenses"]!.AsArray();
        foreach (var offenseName in offenseNames)
            offenses.Remove(Assert.Single(offenses, o => (string?)o!["offenseName"] == offenseName));
        return root.ToJsonString();
    }

    private static string SeedFilePath() => ChargeSeedFile.Path;

    /// <summary>The shared <see cref="TestTenantProvider"/> has no user; links record who made them.</summary>
    private sealed class UserTenantProvider(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        private Guid _jurisdictionId = jurisdictionId;
        private readonly Guid _userId = Guid.NewGuid();
        public Guid GetAgencyId() => agencyId;
        public Guid GetJurisdictionId() => _jurisdictionId;
        public Guid GetUserId() => _userId;
        public void SetJurisdictionId(Guid id) => _jurisdictionId = id;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
