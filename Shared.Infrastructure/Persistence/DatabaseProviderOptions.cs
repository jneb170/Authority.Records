using System.Linq;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The database providers the application runs on. SQL Server was retired by roadmap 1.6D (PR 6 refused it, PR 7 deleted
/// its code); <see cref="DatabaseProviderResolver.Resolve"/> still names the item when a setting asks for it. The values
/// are those the members had beside SQL Server's 0, so an unset field is no provider rather than SQLite.
/// </summary>
public enum DatabaseProvider
{
    /// <summary>In-memory SQLite, the tests' database (decision D2), with its schema built from the model.</summary>
    Sqlite = 1,

    /// <summary>
    /// PostgreSQL through Npgsql (roadmap 1.6D): the database of the demo, of every deployment and of development, and
    /// the default. See <c>Documents/specs/1.6D-postgresql.md</c>.
    /// </summary>
    Postgres = 2,
}

public static class DatabaseProviderResolver
{
    public const string ProviderConfigKey = "DefaultDatabaseProvider";

    public const string SqliteAppConnectionStringName = "SqliteAppConnection";
    public const string SqliteAuthConnectionStringName = "SqliteAuthConnection";

    /// <summary>The records database (<see cref="AppDbContext"/>) on PostgreSQL.</summary>
    public const string PostgresAppConnectionStringName = "PostgresAppConnection";

    /// <summary>The accounts database (<see cref="AuthDbContext"/>) on PostgreSQL. A separate database, as on SQLite.</summary>
    public const string PostgresAuthConnectionStringName = "PostgresAuthConnection";

    private static readonly string[] PostgresNames = { "Postgres", "PostgreSQL", "Npgsql" };

    /// <summary>
    /// The provider <c>DefaultDatabaseProvider</c> selects: PostgreSQL when it is unset, SQLite for the tests. SQL Server
    /// and any other value are refused, rather than read as SQL Server as they were before the cutover: SQL Server was
    /// retired by roadmap 1.6D, and the application has no code for it.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">The setting names SQL Server or an unknown provider.</exception>
    public static DatabaseProvider Resolve(IConfiguration configuration)
    {
        var value = configuration[ProviderConfigKey]?.Trim();
        if (string.IsNullOrEmpty(value) || PostgresNames.Contains(value, System.StringComparer.OrdinalIgnoreCase))
            return DatabaseProvider.Postgres;

        if (string.Equals(value, "Sqlite", System.StringComparison.OrdinalIgnoreCase))
            return DatabaseProvider.Sqlite;

        if (string.Equals(value, "SqlServer", System.StringComparison.OrdinalIgnoreCase))
            throw new System.InvalidOperationException(
                $"{ProviderConfigKey}=SqlServer is no longer supported: SQL Server was retired by roadmap 1.6D " +
                "(Documents/specs/1.6D-postgresql.md, section 9). Use Postgres, with the connection strings " +
                $"'{PostgresAppConnectionStringName}' and '{PostgresAuthConnectionStringName}'.");

        throw new System.InvalidOperationException(
            $"{ProviderConfigKey}='{value}' names an unknown database provider. Use Postgres (the default), or Sqlite for the tests.");
    }

    public static string GetConnectionString(IConfiguration configuration, DatabaseProvider provider, bool isAuth)
    {
        if (provider == DatabaseProvider.Postgres)
        {
            // No environment-variable expansion: the value carries a password, and a '%' in one must stay as typed.
            // A blank value (an env file with the key and nothing after it) is missing too: Npgsql would
            // take it and fail on the first connection with an error that does not name the setting.
            var name = isAuth ? PostgresAuthConnectionStringName : PostgresAppConnectionStringName;
            var value = configuration.GetConnectionString(name);
            if (string.IsNullOrWhiteSpace(value))
                throw new System.InvalidOperationException(
                    $"Missing connection string '{name}' for the PostgreSQL provider.");
            return value;
        }

        // An unset value (0, SQL Server's before it was deleted) is no provider: refused, not taken for SQLite.
        if (provider != DatabaseProvider.Sqlite)
            throw new System.ArgumentOutOfRangeException(nameof(provider), provider, "Not a database provider.");

        var key = isAuth ? SqliteAuthConnectionStringName : SqliteAppConnectionStringName;
        var raw = configuration.GetConnectionString(key)
                  ?? throw new System.InvalidOperationException(
                      $"Missing connection string '{key}' for SQLite provider.");
        return System.Environment.ExpandEnvironmentVariables(raw);
    }

    /// <summary>
    /// The connection string with PostgreSQL's JIT compilation off for the application's sessions, unless its own <c>Options</c> say
    /// something of <c>jit</c>. PostgreSQL costs the tests that say who may see a row once a row, so a list of a few thousand names
    /// crosses the threshold at which it compiles the whole statement first: the count of 100,000 names took 2 to 4 seconds of
    /// compiling and 40 ms of reading (1.17 PR 6a). Nothing the application asks runs long enough to earn that back.
    /// </summary>
    public static string WithoutJit(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.Options?.Contains("jit", System.StringComparison.OrdinalIgnoreCase) != true)
            builder.Options = $"{builder.Options} -c jit=off".TrimStart();
        return builder.ConnectionString;
    }
}
