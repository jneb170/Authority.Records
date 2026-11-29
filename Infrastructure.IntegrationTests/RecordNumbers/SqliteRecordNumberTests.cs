using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.RecordNumbers;

/// <summary>
/// SQLite has no IDENTITY columns, so RecordNumber is assigned in
/// AppDbContext.SaveChanges. This locks in the short, sequential, URL-friendly
/// numbering that mirrors the identity columns of PostgreSQL. SQLite is the tests'
/// database only since roadmap 1.6D PR 6, built from the model for each test, so no
/// table holds a number the old demo file's ABS(RANDOM()) default gave.
/// </summary>
public sealed class SqliteRecordNumberTests : IDisposable
{
    private const long CitationSeed = 10000;

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public SqliteRecordNumberTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task NewRecords_GetShortSequentialRecordNumbers_StartingAtSeed()
    {
        await using var context = CreateContext();

        var first = new Citation(_tenantId, _agencyId, "First", new DateTime(2026, 01, 01), "CT-1");
        var second = new Citation(_tenantId, _agencyId, "Second", new DateTime(2026, 01, 02), "CT-2");

        context.Citations.Add(first);
        await context.SaveChangesAsync();
        context.Citations.Add(second);
        await context.SaveChangesAsync();

        Assert.Equal(CitationSeed, first.RecordNumber);
        Assert.Equal(CitationSeed + 1, second.RecordNumber);
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private SqliteTestAppDbContext CreateContext()
    {
        return new SqliteTestAppDbContext(
            _options,
            new TestTenantProvider(_tenantId, _agencyId),
            new TestDomainEventDispatcher());
    }
}
