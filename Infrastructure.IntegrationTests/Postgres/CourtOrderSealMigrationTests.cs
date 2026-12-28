using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.20 PR 7b-1b on a real PostgreSQL: its migration adds <c>WasSealed</c> to an order's lines, with a constant default, and the table of what the
/// names on a sealed record keep. Several merges deploy together and a deploy can be rolled back, so the image before it has to go on working on the new
/// schema: it writes an order and its line as it always did, naming neither, and the line is one that sealed nothing.
/// </summary>
public sealed class CourtOrderSealMigrationTests
{
    private const string Before = "AddIncidentRecordsChecks";

    [PostgresFact]
    public async Task The_previous_image_still_writes_an_order_and_its_line_on_the_new_schema_and_the_line_sealed_nothing()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);
        // The statements of the image before: every column the schema had then, and none it has since.
        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var order = InsertAsItWas(database, "CourtOrders", new() { ["Id"] = orderId });
        var line = InsertAsItWas(database, "CourtOrderScopeLines", new() { ["Id"] = lineId, ["OrderId"] = orderId });
        Assert.DoesNotContain("WasSealed", line);

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            foreach (var statement in new[] { order, line })
            {
                await using var command = new NpgsqlCommand(statement, connection);
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }
        }

        Assert.Equal(["false"], database.Query($"SELECT \"WasSealed\"::text FROM \"CourtOrderScopeLines\" WHERE \"Id\" = '{lineId}'"));
        Assert.Equal(["0"], database.Query("SELECT count(*)::text FROM \"CourtOrderLineNameFields\""));
        // And the new image reads what the old one wrote.
        await using var read = database.CreateAppContext();
        var stored = await read.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
        var storedLine = Assert.Single(stored.ScopeLines);
        Assert.False(storedLine.WasSealed);
        Assert.Empty(storedLine.NameFields);
    }

    /// <summary>
    /// An INSERT of one row into <paramref name="table"/> that names the columns the table has now and that take no value by themselves, each with a value
    /// of its type: what an image built for this schema sends.
    /// </summary>
    private static string InsertAsItWas(PostgresTestDatabase database, string table, Dictionary<string, Guid> ids)
    {
        var columns = database.Query(
                "SELECT column_name || '|' || data_type FROM information_schema.columns " +
                $"WHERE table_schema = current_schema() AND table_name = '{table}' AND is_nullable = 'NO' AND column_default IS NULL AND is_identity = 'NO' " +
                "ORDER BY ordinal_position")
            .Select(c => c!.Split('|')).Select(c => (Name: c[0], Type: c[1])).ToList();
        Assert.NotEmpty(columns);
        string Value((string Name, string Type) column) => column.Type switch
        {
            "uuid" => $"'{(ids.TryGetValue(column.Name, out var id) ? id : column.Name == "JurisdictionId" ? database.TenantId : Guid.NewGuid())}'",
            "boolean" => "false",
            "integer" or "bigint" or "smallint" or "numeric" => "0",
            "date" => "current_date",
            "bytea" => "'\\x00'",
            var type when type.StartsWith("timestamp", StringComparison.Ordinal) => "now()",
            _ => "''",
        };
        return $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) VALUES ({string.Join(", ", columns.Select(Value))})";
    }
}
