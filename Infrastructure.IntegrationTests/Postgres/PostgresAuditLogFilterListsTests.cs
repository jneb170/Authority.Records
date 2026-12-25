using Infrastructure.IntegrationTests.Restrictions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>The audit log's filter lists on PostgreSQL, whose order of a column's values is a language's and not the bytes', as SQLite's is.</summary>
public sealed class PostgresAuditLogFilterListsTests
{
    [PostgresFact]
    public async Task However_few_rows_are_read_first_the_lists_are_each_columns_values()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        await db.Database.EnsureCreatedAsync();
        await AuditLogFilterListsTests.AssertAreEachColumnsValuesAsync(db, database.TenantId, database.AgencyId);
    }
}
