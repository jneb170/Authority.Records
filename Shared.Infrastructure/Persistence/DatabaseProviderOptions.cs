using System.Linq;
using Microsoft.Extensions.Configuration;

namespace Shared.Infrastructure.Persistence;

public enum DatabaseProvider
{
    /// <summary>
    /// Retired by roadmap 1.6D: <see cref="DatabaseProviderResolver.Resolve"/> refuses it, and PR 7 deletes the code that
    /// still names it.
    /// </summary>
    SqlServer,

    /// <summary>In-memory SQLite, the tests' database (decision D2), with its schema built from the model.</summary>
    Sqlite,

    /// <summary>
    /// PostgreSQL through Npgsql (roadmap 1.6D): the database of the demo, of every deployment and of development, and
    /// the default. See <c>Documents/specs/1.6D-postgresql.md</c>.
    /// </summary>
    Postgres,
}

public static class DatabaseProviderResolver
{
    public const string ProviderConfigKey = "DefaultDatabaseProvider";

    public const string SqlServerConnectionStringName = "DefaultConnection";
    public const string SqliteAppConnectionStringName = "SqliteAppConnection";
    public const string SqliteAuthConnectionStringName = "SqliteAuthConnection";

    /// <summary>The records database (<see cref="AppDbContext"/>) on PostgreSQL.</summary>
    public const string PostgresAppConnectionStringName = "PostgresAppConnection";

    /// <summary>The accounts database (<see cref="AuthDbContext"/>) on PostgreSQL. A separate database, as on SQLite.</summary>
    public const string PostgresAuthConnectionStringName = "PostgresAuthConnection";

    private static readonly string[] PostgresNames = { "Postgres", "PostgreSQL", "Npgsql" };

    /// <summary>
    /// The provider <c>DefaultDatabaseProvider</c> selects: PostgreSQL when it is unset, SQLite for the tests. SQL Server
    /// and any other value are refused, rather than read as SQL Server as they were before the cutover: SQL Server has
    /// no migration set since roadmap 1.6D, so nothing would create or check its schema.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">The setting names SQL Server or an unknown provider.</exception>
    public static DatabaseProvider Resolve(IConfiguration configuration)
    {
        var value = configuration[ProviderConfigKey]?.Trim();
        if (string.IsNullOrEmpty(value) || PostgresNames.Contains(value, System.StringComparer.OrdinalIgnoreCase))
            return DatabaseProvider.Postgres;

        if (string.Equals(value, "Sqlite", System.StringComparison.OrdinalIgnoreCase))
            return DatabaseProvider.Sqlite;

        if (string.Equals(value, nameof(DatabaseProvider.SqlServer), System.StringComparison.OrdinalIgnoreCase))
            throw new System.InvalidOperationException(
                $"{ProviderConfigKey}=SqlServer is no longer supported: SQL Server was retired by roadmap 1.6D " +
                "(Documents/specs/1.6D-postgresql.md, section 9). Use Postgres, with the connection strings " +
                $"'{PostgresAppConnectionStringName}' and '{PostgresAuthConnectionStringName}'.");

        throw new System.InvalidOperationException(
            $"{ProviderConfigKey}='{value}' names an unknown database provider. Use Postgres (the default), or Sqlite for the tests.");
    }

    public static string GetConnectionString(IConfiguration configuration, DatabaseProvider provider, bool isAuth)
    {
        if (provider == DatabaseProvider.SqlServer)
        {
            var conn = configuration.GetConnectionString(SqlServerConnectionStringName)
                       ?? configuration[SqlServerConnectionStringName]
                       ?? throw new System.InvalidOperationException(
                           $"Missing connection string '{SqlServerConnectionStringName}'.");
            return conn;
        }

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

        var key = isAuth ? SqliteAuthConnectionStringName : SqliteAppConnectionStringName;
        var raw = configuration.GetConnectionString(key)
                  ?? throw new System.InvalidOperationException(
                      $"Missing connection string '{key}' for SQLite provider.");
        return System.Environment.ExpandEnvironmentVariables(raw);
    }
}
