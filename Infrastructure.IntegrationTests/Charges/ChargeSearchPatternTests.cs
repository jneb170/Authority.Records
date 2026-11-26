using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The charge picker's search treats what the user typed as literal text: <c>_</c> and <c>%</c> in a statute
/// section or a word match only themselves, and letters match whatever their case (both sides lower-cased, so
/// PostgreSQL agrees with SQLite).
/// </summary>
public sealed class ChargeSearchPatternTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ChargeSearchPatternTests()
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
    public async Task AStatuteSection_FindsItsRows()
    {
        await SeedTexasAsync();

        var found = await SearchAsync("PC 38.02(b-1)");

        Assert.NotEmpty(found);
        Assert.All(found, c => Assert.Equal("38.02(b-1)", c.StatuteCitation));
    }

    [Theory]
    [InlineData("PC 32._1")]    // would match 32.31 if _ were a wildcard
    [InlineData("PC 38.02(_")]  // would match 38.02(a) and 38.02(b-1)
    [InlineData("PC 38.0_(a)")] // would match 38.02(a)
    public async Task AnUnderscoreInTheSection_MatchesOnlyAnUnderscore(string term)
    {
        await SeedTexasAsync();

        Assert.Empty(await SearchAsync(term));
    }

    [Theory]
    [InlineData("Dis_rderly")]
    [InlineData("Disorderly%Conduct")]
    public async Task AWildcardInAWord_MatchesOnlyItself(string term)
    {
        await SeedTexasAsync();

        Assert.Empty(await SearchAsync(term));
    }

    [Theory]
    [InlineData("pc 38.02(B-1)")]
    [InlineData("disorderly CONDUCT")]
    public async Task Letters_MatchWhateverTheirCase(string term)
    {
        await SeedTexasAsync();

        Assert.NotEmpty(await SearchAsync(term));
    }

    private async Task<IReadOnlyList<ChargeDto>> SearchAsync(string term)
    {
        await using var db = NewDb();
        return await new SearchChargesHandler(db, Tenant()).Handle(new SearchChargesQuery(term), CancellationToken.None);
    }

    private async Task SeedTexasAsync()
    {
        await using var db = NewDb();
        await new SeedChargesHandler(db, Tenant()).Handle(new SeedChargesCommand(File.ReadAllText(SeedFilePath())), CancellationToken.None);
    }

    private TestTenantProvider Tenant() => new(_jurisdictionId, _agencyId);

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    internal static string SeedFilePath()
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
