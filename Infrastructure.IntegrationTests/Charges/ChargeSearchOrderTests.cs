using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The charge search lists the rows that cite a statute before the generic ones (write-flow audit item 6: "burglary"
/// offered the generic "Burglary, Felony, degree per statute" first, which puts a charge with no statute on the report).
/// A row cites none when it records none (a generic seed row, or an agency row typed without one) or is a DPS generic
/// Class C code (statute "X CLASS C"). Such rows are still found and say so (<see cref="ChargeDto.CitesStatute"/>).
/// Since post-MVP item 11 a picker's answer is ordered in memory (<c>ChargeRanking</c>): within a step the rows that cite
/// a statute still come first, then the name whatever its case, the same on SQLite and PostgreSQL (so "Burglary of a
/// Building" before "BURGLARY OF HABITATION", where SQLite's binary collation put the upper-case name first). None of
/// these rows is in the Texas list, so the agency's order plays no part here; ChargeSearchAgencyOrderTests has that.
/// </summary>
public sealed class ChargeSearchOrderTests : IDisposable
{
    private static readonly DateOnly ListDate = new(2025, 9, 1);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ChargeSearchOrderTests()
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
    public async Task Burglary_ListsTheRowsThatCiteAStatute_BeforeTheGenericRow()
    {
        await AddAsync(
            Agency("Burglary", OffenseLevel.FelonyUnspecified, "220"),
            Agency("Burglary of a Building", OffenseLevel.StateJailFelony, "220", "PC", "30.02(c)(1)"),
            Dps("22990003", "BURGLARY OF HABITATION", "PC", "30.02(c)(2)", OffenseLevel.SecondDegreeFelony));

        var found = await SearchAsync("burglary");

        Assert.Equal(["Burglary of a Building", "BURGLARY OF HABITATION", "Burglary"], found.Select(c => c.OffenseName));
        Assert.Equal([true, true, false], found.Select(c => c.CitesStatute));
        AssertCitingRowsFirst(found);
    }

    [Fact]
    public async Task ADpsGenericClassCCode_CountsAsCitingNoStatute()
    {
        await AddAsync(
            Agency("Theft Under $100", OffenseLevel.ClassCMisdemeanor, "23H"),
            Agency("Larceny-Theft", OffenseLevel.FelonyUnspecified, "23H"),
            Dps("23999999", "THEFT CLASS C", "X", "CLASS C", OffenseLevel.ClassCMisdemeanor),
            Dps("23990011", "THEFT PROP >=$100<$750", "PC", "31.03(e)(2)", OffenseLevel.ClassBMisdemeanor));

        var found = await SearchAsync("theft");

        Assert.Equal("THEFT PROP >=$100<$750", found[0].OffenseName);
        Assert.True(found[0].CitesStatute);
        Assert.Equal(["Larceny-Theft", "THEFT CLASS C", "Theft Under $100"], found.Skip(1).Select(c => c.OffenseName).Order(StringComparer.Ordinal));
        Assert.All(found.Skip(1), c => Assert.False(c.CitesStatute));
        AssertCitingRowsFirst(found);
        // The row keeps its DPS code and statute as published; only its place in the list and its label change.
        var generic = found.Single(c => c.DpsOffenseCode == "23999999");
        Assert.Equal("no statute", generic.StatuteLabel);
        Assert.Equal(("X", "CLASS C"), (generic.StatuteCode, generic.StatuteCitation));
    }

    /// <summary>
    /// "X" is the DPS list's marker for its generic Class C codes, also on an agency row copied without its DPS code: the
    /// citation gives no statute from either (CitationChargeStatutes), so the picker does not list them with the rows that
    /// cite one.
    /// </summary>
    [Fact]
    public async Task TheDpsMarker_CitesNoStatute_WithOrWithoutItsDpsCode()
    {
        await AddAsync(
            Agency("Theft by Check", OffenseLevel.ClassCMisdemeanor, "90Z", "PC", "32.41(f)"),
            Agency("Theft Class C (Copied without its code)", OffenseLevel.ClassCMisdemeanor, "90Z", "X", "CLASS C"),
            Agency("Theft Class C (Copied from DPS)", OffenseLevel.ClassCMisdemeanor, "90Z", "X", "CLASS C", dpsOffenseCode: "23999999"));

        var answer = await SearchAsync("theft");

        Assert.Equal(
            ["Theft by Check", "Theft Class C (Copied from DPS)", "Theft Class C (Copied without its code)"],
            answer.Select(c => c.OffenseName));
        Assert.Equal([true, false, false], answer.Select(c => c.CitesStatute));
        AssertCitingRowsFirst(answer);
    }

    /// <summary>A statute search ("PC 30.02") finds only rows that cite one, so its answer is ordered by name.</summary>
    [Fact]
    public async Task AStatuteSearch_StillFindsTheStatutesRows()
    {
        await AddAsync(
            Agency("Burglary", OffenseLevel.FelonyUnspecified, "220"),
            Agency("Burglary of a Building", OffenseLevel.StateJailFelony, "220", "PC", "30.02(c)(1)"),
            Dps("22990003", "BURGLARY OF HABITATION", "PC", "30.02(c)(2)", OffenseLevel.SecondDegreeFelony));

        var found = await SearchAsync("PC 30.02");

        Assert.Equal(["Burglary of a Building", "BURGLARY OF HABITATION"], found.Select(c => c.OffenseName));
    }

    /// <summary>
    /// A section cites a statute, with or without its code; a code alone ("PC") names none, so the citation would print
    /// no section from it either. The query's order agrees with <see cref="ChargeDto.CitesStatute"/>.
    /// </summary>
    [Fact]
    public async Task ASectionCites_ACodeAloneDoesNot()
    {
        await AddAsync(
            Agency("Assault", OffenseLevel.MisdemeanorUnspecified, "13B"),
            Agency("Assault by Contact", OffenseLevel.ClassCMisdemeanor, "13B", statuteCitation: "22.01(a)(3)"),
            Agency("Assault on a Sports Participant", OffenseLevel.ClassAMisdemeanor, "13B", statuteCode: "PC"));

        var found = await SearchAsync("assault");

        Assert.Equal(["Assault by Contact", "Assault", "Assault on a Sports Participant"], found.Select(c => c.OffenseName));
        Assert.Equal([true, false, false], found.Select(c => c.CitesStatute));
        AssertCitingRowsFirst(found);
    }

    /// <summary>
    /// The rows that cite a statute are ordered first before the result cap, in the database: when more of them match
    /// than the cap holds, they fill it but for the places kept for the rows that cite none, which a broad word such as
    /// "theft" must still offer (THEFT CLASS C is the only Class C theft code), even though the row that cites none comes
    /// first by name.
    /// </summary>
    [Fact]
    public async Task MoreRowsWithAStatuteThanTheCap_StillOfferTheRowsWithout()
    {
        await AddAsync(WithStatute(SearchChargesHandler.MaxResults + 5)
            .Append(Agency("Offense (no statute)", OffenseLevel.MisdemeanorUnspecified, "90Z"))
            .ToArray());

        var found = await SearchAsync("offense");

        Assert.Equal(SearchChargesHandler.MaxResults, found.Count);
        Assert.Equal("Offense (no statute)", found[^1].OffenseName);
        Assert.Equal("Offense 001", found[0].OffenseName);
        Assert.Equal(SearchChargesHandler.MaxResults - 1, found.Count(c => c.CitesStatute));
        AssertCitingRowsFirst(found);
    }

    /// <summary>When both kinds match in numbers, the rows that cite none keep only their reserve.</summary>
    [Fact]
    public async Task ManyRowsOfBothKinds_KeepTheReserveForTheRowsWithoutAStatute()
    {
        await AddAsync(WithStatute(SearchChargesHandler.MaxResults)
            .Concat(Enumerable.Range(1, 30).Select(i => Agency($"Offense without {i:000}", OffenseLevel.MisdemeanorUnspecified, "90Z")))
            .ToArray());

        var found = await SearchAsync("offense");

        Assert.Equal(SearchChargesHandler.MaxResults, found.Count);
        Assert.Equal(SearchChargesHandler.NoStatuteReserve, found.Count(c => !c.CitesStatute));
        Assert.Equal("Offense without 001", found[SearchChargesHandler.MaxResults - SearchChargesHandler.NoStatuteReserve].OffenseName);
        AssertCitingRowsFirst(found);
    }

    /// <summary>When few rows cite a statute, the rows that cite none take every other place.</summary>
    [Fact]
    public async Task FewRowsWithAStatute_LeaveTheRestOfTheCapToTheRowsWithout()
    {
        await AddAsync(WithStatute(10)
            .Concat(Enumerable.Range(1, SearchChargesHandler.MaxResults).Select(i =>
                Agency($"Offense without {i:000}", OffenseLevel.MisdemeanorUnspecified, "90Z")))
            .ToArray());

        var found = await SearchAsync("offense");

        Assert.Equal(SearchChargesHandler.MaxResults, found.Count);
        Assert.Equal(10, found.Count(c => c.CitesStatute));
        AssertCitingRowsFirst(found);
    }

    /// <summary>The admin catalog asks for the order by name alone, so its list stays alphabetical.</summary>
    [Fact]
    public async Task TheAdminCatalog_KeepsTheOrderByName()
    {
        await AddAsync(
            Agency("Burglary", OffenseLevel.FelonyUnspecified, "220"),
            Agency("Burglary of a Building", OffenseLevel.StateJailFelony, "220", "PC", "30.02(c)(1)"));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var found = await new SearchChargesHandler(db, Tenant())
            .Handle(new SearchChargesQuery("burglary", IncludeOtherStates: true, StatuteFirst: false), CancellationToken.None);

        Assert.Equal(["Burglary", "Burglary of a Building"], found.Select(c => c.OffenseName));
    }

    /// <summary>
    /// The query's order (its SQL rule) agrees with <see cref="ChargeDto.CitesStatute"/> (the C# rule): every row that
    /// cites a statute comes before every row that cites none.
    /// </summary>
    private static void AssertCitingRowsFirst(IReadOnlyList<ChargeDto> found) =>
        Assert.Equal(found.Select(c => c.CitesStatute).OrderByDescending(x => x), found.Select(c => c.CitesStatute));

    private IEnumerable<Charge> WithStatute(int count) =>
        Enumerable.Range(1, count).Select(i => Agency($"Offense {i:000}", OffenseLevel.ClassBMisdemeanor, "90Z", "PC", $"99.{i:000}"));

    private Charge Agency(
        string name, OffenseLevel level, string ucrCode, string? statuteCode = null, string? statuteCitation = null,
        string? dpsOffenseCode = null) =>
        new(_jurisdictionId, _agencyId, UsStates.Texas, name, "", "", "", ucrCode, level, level.IsFineOnly(),
            statuteCode, statuteCitation, dpsOffenseCode);

    private Charge Dps(string code, string literal, string statuteCode, string statuteCitation, OffenseLevel level) =>
        Charge.FromDpsList(_jurisdictionId, _agencyId, code, literal, statuteCode, statuteCitation, level, 20, ListDate);

    private async Task AddAsync(params Charge[] charges)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Charges.AddRange(charges);
        await db.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<ChargeDto>> SearchAsync(string term)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await new SearchChargesHandler(db, Tenant()).Handle(new SearchChargesQuery(term), CancellationToken.None);
    }

    private TestTenantProvider Tenant() => new(_jurisdictionId, _agencyId);

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
