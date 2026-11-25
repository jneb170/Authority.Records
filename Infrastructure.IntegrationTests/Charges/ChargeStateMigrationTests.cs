using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The SQLite migration that adds <c>Charges.State</c> (production runs SQLite): rows already in the catalog
/// follow Texas law unless their agency is set to another state and nothing about the row is Texas.
/// </summary>
public sealed class ChargeStateMigrationTests : IDisposable
{
    private const string Before = "20261124041245_AddIncidentReopenAndSupplements";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();

    public ChargeStateMigrationTests() => _connection.Open();

    [Theory]
    [InlineData("CA", "MisdemeanorUnspecified", false, "CA")]  // typed for the agency's own law
    [InlineData("CA", null, false, "CA")]                      // legacy level that could not be read
    [InlineData("CA", "ClassCMisdemeanor", false, "TX")]       // a Texas level, e.g. from the Texas seed
    [InlineData("CA", "FelonyUnspecified", true, "TX")]        // a DPS list row
    [InlineData(" ca ", "FelonyUnspecified", false, "CA")]     // the setting is read as the app reads it
    [InlineData("TX", "MisdemeanorUnspecified", false, "TX")]
    [InlineData("XX", "MisdemeanorUnspecified", false, "TX")]  // not a state: the app falls back to Texas
    [InlineData(null, "MisdemeanorUnspecified", false, "TX")]  // no setting: Texas, the default
    public async Task Migration_BackfillsTheState(string? agencyState, string? level, bool dpsRow, string expected)
    {
        await using var db = NewDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        var agencyId = Guid.NewGuid();
        if (agencyState is not null)
            Insert("AgencyConfigurations", new() { ["AgencyId"] = agencyId, ["Key"] = "AgencyState", ["Value"] = agencyState });
        var chargeId = Guid.NewGuid();
        Insert("Charges", new()
        {
            ["Id"] = chargeId, ["AgencyId"] = agencyId, ["OffenseName"] = "Disorderly Conduct", ["UcrCode"] = "90C",
            ["OffenseLevel"] = level, ["DpsListVersion"] = dpsRow ? 20 : null, ["DpsOffenseCode"] = dpsRow ? "73990001" : null,
        });

        await migrator.MigrateAsync();

        Assert.Equal(expected, Scalar($"SELECT State FROM Charges WHERE Id = '{chargeId.ToString().ToUpperInvariant()}'"));
    }

    [Fact]
    public async Task Migration_IgnoresADeletedSetting()
    {
        await using var db = NewDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        var agencyId = Guid.NewGuid();
        Insert("AgencyConfigurations", new() { ["AgencyId"] = agencyId, ["Key"] = "AgencyState", ["Value"] = "CA", ["IsDeleted"] = 1 });
        Insert("Charges", new() { ["AgencyId"] = agencyId, ["OffenseName"] = "X", ["OffenseLevel"] = "MisdemeanorUnspecified" });

        await migrator.MigrateAsync();

        Assert.Equal("TX", Scalar("SELECT State FROM Charges"));
    }

    /// <summary>
    /// Inserts a row with raw SQL, as the schema stood before the migration: <paramref name="values"/> plus a
    /// type default for every other NOT NULL column without one.
    /// </summary>
    private void Insert(string table, Dictionary<string, object?> values)
    {
        values.TryAdd("Id", Guid.NewGuid());
        values.TryAdd("JurisdictionId", _jurisdictionId);

        using (var info = _connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                var (name, type, notNull, hasDefault) = (reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), !reader.IsDBNull(4));
                if (notNull && !hasDefault && !values.ContainsKey(name))
                    values[name] = type switch { "INTEGER" => 0, "BLOB" => Array.Empty<byte>(), _ => "" };
            }
        }

        using var insert = _connection.CreateCommand();
        insert.CommandText = $"INSERT INTO {table} ({string.Join(", ", values.Keys.Select(k => $"[{k}]"))}) " +
                             $"VALUES ({string.Join(", ", values.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var value in values.Values)
            insert.Parameters.AddWithValue($"$p{n++}", value switch
            {
                null => DBNull.Value,
                Guid g => g.ToString().ToUpperInvariant(), // EF Core's SQLite GUID format
                _ => value,
            });
        insert.ExecuteNonQuery();
    }

    private string? Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private AppDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>()
            .Options;
        return new AppDbContext(options, new TestTenantProvider(_jurisdictionId), new TestDomainEventDispatcher());
    }

    public void Dispose() => _connection.Dispose();
}
