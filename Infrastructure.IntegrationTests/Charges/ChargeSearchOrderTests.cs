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
/// A generic row is an agency-defined row with no statute or a DPS generic Class C code (statute "X CLASS C"). Generic
/// rows are still found and still say so (<see cref="ChargeDto.CitesStatute"/>). The names are chosen so the old order,
/// by name alone, would put a generic row first on SQLite's binary collation too.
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

        Assert.Equal(["BURGLARY OF HABITATION", "Burglary of a Building", "Burglary"], found.Select(c => c.OffenseName));
        Assert.Equal([true, true, false], found.Select(c => c.CitesStatute));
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
        // The row keeps its DPS code and statute as published; only its place in the list and its label change.
        var generic = found.Single(c => c.DpsOffenseCode == "23999999");
        Assert.Equal("X CLASS C", generic.StatuteLabel);
    }

    /// <summary>
    /// "X" is the DPS list's marker only where the row carries a DPS code. An agency-defined row without one keeps the
    /// statute the agency typed, even "X".
    /// </summary>
    [Fact]
    public async Task TheDpsMarker_CountsOnlyOnARowThatCarriesADpsCode()
    {
        await AddAsync(
            Agency("Theft by Check (Agency X)", OffenseLevel.ClassCMisdemeanor, "90Z", "X", "1.01"),
            Agency("Theft Class C (Copied from DPS)", OffenseLevel.ClassCMisdemeanor, "90Z", "X", "CLASS C", dpsOffenseCode: "23999999"));

        var found = (await SearchAsync("theft")).ToDictionary(c => c.OffenseName, c => c.CitesStatute);

        Assert.True(found["Theft by Check (Agency X)"]);
        Assert.False(found["Theft Class C (Copied from DPS)"]);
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

        Assert.Equal(["BURGLARY OF HABITATION", "Burglary of a Building"], found.Select(c => c.OffenseName));
    }

    /// <summary>
    /// The order is the database's, applied before the result cap: when more rows than the cap match, the ones that cite
    /// a statute fill it, even though the generic row comes first by name.
    /// </summary>
    [Fact]
    public async Task MoreMatchesThanTheCap_KeepTheRowsThatCiteAStatute()
    {
        var rows = Enumerable.Range(1, SearchChargesHandler.MaxResults)
            .Select(i => Agency($"Offense {i:000}", OffenseLevel.ClassBMisdemeanor, "90Z", "PC", $"99.{i:000}"))
            .Append(Agency("Offense (generic)", OffenseLevel.MisdemeanorUnspecified, "90Z"))
            .ToArray();
        await AddAsync(rows);

        var found = await SearchAsync("offense");

        Assert.Equal(SearchChargesHandler.MaxResults, found.Count);
        Assert.All(found, c => Assert.True(c.CitesStatute));
        Assert.DoesNotContain(found, c => c.OffenseName == "Offense (generic)");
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
