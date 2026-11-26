using System.Linq;
using Microsoft.Extensions.Configuration;

namespace Shared.Infrastructure.Persistence;

public enum DatabaseProvider
{
    SqlServer,
    Sqlite,

    /// <summary>
    /// PostgreSQL through Npgsql (roadmap 1.6D). Selectable, but not what the image runs until the
    /// cutover: see <c>Documents/specs/1.6D-postgresql.md</c>.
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

    public static DatabaseProvider Resolve(IConfiguration configuration)
    {
        var value = configuration[ProviderConfigKey];
        // The other two spellings people type for it. Any other unknown value still means SQL Server, as
        // it always has; that becomes an error when SQL Server is retired (roadmap 1.6D).
        if (PostgresNames.Contains(value ?? string.Empty, System.StringComparer.OrdinalIgnoreCase))
            return DatabaseProvider.Postgres;

        return string.Equals(value, "Sqlite", System.StringComparison.OrdinalIgnoreCase)
            ? DatabaseProvider.Sqlite
            : DatabaseProvider.SqlServer;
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
