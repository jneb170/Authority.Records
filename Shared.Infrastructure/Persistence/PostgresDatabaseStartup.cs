using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Brings both PostgreSQL databases to the model before the host serves anything (roadmap 1.6D,
/// <c>Documents/specs/1.6D-postgresql.md</c>). Called from <c>Program</c> when
/// <c>DefaultDatabaseProvider</c> is PostgreSQL; a SQLite test host builds its schema from the model instead.
/// </summary>
/// <remarks>
/// <para>
/// It first waits for the server, for up to <see cref="WaitSecondsKey"/> seconds (60 by default): on the
/// demo host the app does not depend on the database container in Docker Compose (a rollback to a SQLite
/// image must start without it), so the two may start together.
/// </para>
/// <para>
/// Then, for each context, it creates the database if it does not exist (so the role needs CREATEDB) and EF's empty
/// history table, and <c>Migrate</c> applies the context's PostgreSQL migration set, which starts at the 1.6D cutover
/// (<c>InitialPostgres</c>, <c>InitialPostgresAuth</c>). It refuses a database that <c>EnsureCreated</c> built before
/// the cutover, since migrating it would fail half way, and one that holds the other context's migrations, which is one
/// database reached under two names (see <see cref="CreateOrMigrateAsync"/>). Last, it checks that every table and
/// column of the model is there.
/// </para>
/// <para>Errors and log lines name the setting, never the connection string, which carries the password.</para>
/// </remarks>
public static class PostgresDatabaseStartup
{
    /// <summary>How long startup waits for the PostgreSQL server to accept connections, in seconds.</summary>
    public const string WaitSecondsKey = "Database:StartupWaitSeconds";

    public const int DefaultWaitSeconds = 60;

    // A connection refused before the server listens, or one it ends while starting or shutting down.
    private static readonly string[] StartingUpStates = { "57P03", "57P01", "53300" };

    /// <returns>Whether the records database was created, or had no table, before this start (roadmap 1.4 PR 5: the audit
    /// chain heads then move to a new epoch).</returns>
    public static async Task<bool> PrepareAsync(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var app = Parse(configuration, isAuth: false);
        var auth = Parse(configuration, isAuth: true);

        // Decision 2: two databases, as SQLite had two files. One database would give both contexts one migration
        // history table. Names that differ but reach one database are caught in CreateOrMigrateAsync.
        if (string.Equals(app.Host, auth.Host, StringComparison.OrdinalIgnoreCase)
            && app.Port == auth.Port
            && string.Equals(app.Database, auth.Database, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{DatabaseProviderResolver.PostgresAppConnectionStringName} and " +
                $"ConnectionStrings:{DatabaseProviderResolver.PostgresAuthConnectionStringName} name the same database. " +
                "The records and the accounts need a database each (Documents/specs/1.6D-postgresql.md, decision 2).");
        }

        var wait = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue(WaitSecondsKey, DefaultWaitSeconds)));
        await WaitForServerAsync(app, DatabaseProviderResolver.PostgresAppConnectionStringName, wait, logger, cancellationToken);
        if (!string.Equals(app.Host, auth.Host, StringComparison.OrdinalIgnoreCase) || app.Port != auth.Port)
            await WaitForServerAsync(auth, DatabaseProviderResolver.PostgresAuthConnectionStringName, wait, logger, cancellationToken);

        using var scope = services.CreateScope();
        var records = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var recordsCreated = await CreateOrMigrateAsync(records, app.Database!, accounts, logger, cancellationToken);
        await CreateOrMigrateAsync(accounts, auth.Database!, records, logger, cancellationToken);

        // The demo's accounts, once, from its SQLite file (PR 4), and only while neither database holds a row: at the
        // cutover, or on any start after one that failed before the seeder ran, since a failed import commits nothing
        // (the container restarts by itself). Never into an accounts database emptied beside records that are there.
        // Before the bootstrapper and the seeder, which run after this returns, so neither creates an account the
        // copy is about to bring. Fails closed.
        if (LegacyAuthImport.HasFile(configuration))
        {
            var empty = await HoldsNoRowsAsync(records, cancellationToken) && await HoldsNoRowsAsync(accounts, cancellationToken);
            await LegacyAuthImport.RunIfNeededAsync(configuration, accounts, databasesAreEmpty: empty, logger, cancellationToken);
        }

        return recordsCreated;
    }

    /// <summary>
    /// Whether no table of the context's model holds a row (the migrations history is not one of them). Decided from
    /// queries that succeeded, never from a failed connection, which Npgsql's <c>Exists</c> can report as a missing
    /// database.
    /// </summary>
    internal static async Task<bool> HoldsNoRowsAsync(DbContext db, CancellationToken cancellationToken)
    {
        var model = db.GetService<IDesignTimeModel>().Model;
        var defaultSchema = model.GetDefaultSchema();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            foreach (var table in model.GetRelationalModel().Tables.Where(t => !t.IsExcludedFromMigrations))
            {
                var schema = table.Schema ?? defaultSchema;
                var name = schema is null ? Quote(table.Name) : $"{Quote(schema)}.{Quote(table.Name)}";
                await using var command = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {name})", connection);
                if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
                    return false;
            }

            return true;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// Whether the database does not exist yet or has no table but EF's migrations history, which is all a first
    /// migration that failed leaves behind. Only the refusal to migrate a database <c>EnsureCreated</c> built reads it,
    /// so a reset connection misread as a missing database just lets the start fail and try again; the accounts import
    /// never decides by it (<see cref="HoldsNoRowsAsync"/>).
    /// </summary>
    private static async Task<bool> IsNewAsync(DbContext db, CancellationToken cancellationToken)
    {
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(cancellationToken))
            return true;

        const string otherTables =
            "SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') " +
            "AND n.nspname NOT LIKE 'pg\\_toast%' AND c.relname <> '" + HistoryRepository.DefaultTableName + "') AS \"Value\"";
        return !await db.Database.SqlQueryRaw<bool>(otherTables).SingleAsync(cancellationToken);
    }

    private static NpgsqlConnectionStringBuilder Parse(IConfiguration configuration, bool isAuth)
    {
        var name = isAuth
            ? DatabaseProviderResolver.PostgresAuthConnectionStringName
            : DatabaseProviderResolver.PostgresAppConnectionStringName;
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(
                DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth));
        }
        catch (ArgumentException)
        {
            // The parser's message can quote the string; this one does not.
            throw new InvalidOperationException($"ConnectionStrings:{name} is not a valid PostgreSQL connection string.");
        }

        if (string.IsNullOrWhiteSpace(builder.Database))
            throw new InvalidOperationException($"ConnectionStrings:{name} must name a database (Database=...).");
        return builder;
    }

    /// <summary>
    /// Returns once the server answers: either the database exists, or the server says it does not (it is
    /// up, and the context will create it). Refused credentials fail at once; waiting would not help.
    /// </summary>
    internal static async Task WaitForServerAsync(
        NpgsqlConnectionStringBuilder target,
        string settingName,
        TimeSpan wait,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var probe = new NpgsqlConnectionStringBuilder(target.ConnectionString)
        {
            Pooling = false,
            Timeout = 5,
        };
        var deadline = DateTime.UtcNow + wait;
        var attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                await using var connection = new NpgsqlConnection(probe.ConnectionString);
                await connection.OpenAsync(cancellationToken);
                return;
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InvalidCatalogName)
            {
                return; // 3D000: the server is up and the database is not there yet.
            }
            catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.InvalidPassword
                                                       or PostgresErrorCodes.InvalidAuthorizationSpecification)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL refused the credentials in ConnectionStrings:{settingName} ({error.SqlState}).", error);
            }
            catch (Exception error) when (IsWorthWaitingFor(error) && DateTime.UtcNow < deadline)
            {
                if (attempt == 1 || attempt % 10 == 0)
                {
                    // Npgsql's connection messages name the host and port, never the password.
                    logger.LogWarning(
                        "Waiting for the PostgreSQL server named by ConnectionStrings:{Setting}: {Reason}",
                        settingName, error.Message);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (Exception error) when (IsWorthWaitingFor(error))
            {
                throw new InvalidOperationException(
                    $"The PostgreSQL server named by ConnectionStrings:{settingName} did not accept a connection within " +
                    $"{wait.TotalSeconds:0} seconds ({WaitSecondsKey}): {error.Message}", error);
            }
            catch (PostgresException error)
            {
                // Any other refusal, such as no CONNECT privilege (42501): name the setting, as the others do.
                throw new InvalidOperationException(
                    $"PostgreSQL refused the connection named by ConnectionStrings:{settingName} ({error.SqlState}).", error);
            }
            catch (NpgsqlException error)
            {
                // A failure that waiting would not change, such as no password given or TLS refused.
                throw new InvalidOperationException(
                    $"Could not connect with ConnectionStrings:{settingName}: {error.Message}", error);
            }
        }
    }

    private static bool IsWorthWaitingFor(Exception error) => error switch
    {
        PostgresException postgres => StartingUpStates.Contains(postgres.SqlState),
        // No answer at all: refused, unreachable, timed out, or the name not yet in DNS (a socket, I/O or timeout
        // error inside). Not a missing password or a refused TLS handshake, which waiting would not change.
        NpgsqlException npgsql => npgsql.IsTransient,
        TimeoutException => true,
        _ => false,
    };

    /// <returns>Whether the database was new: missing, or with no table but EF's history.</returns>
    private static async Task<bool> CreateOrMigrateAsync(
        DbContext db, string database, DbContext other, ILogger logger, CancellationToken cancellationToken)
    {
        var context = db.GetType().Name;
        if (!db.Database.GetMigrations().Any())
        {
            // Both contexts have had a PostgreSQL migration set since the 1.6D cutover; PostgresProviderWiringTests
            // fails the build without one.
            throw new InvalidOperationException($"{context} has no PostgreSQL migrations, so its database cannot be built.");
        }

        var isNew = await IsNewAsync(db, cancellationToken);
        if (!isNew)
        {
            var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            if (applied.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The PostgreSQL database '{database}' ({context}) has tables but no applied migrations: it was built " +
                    "from the model before the PostgreSQL migration set existed. Migrating it would fail half way. Drop " +
                    "it and start again (on the demo, deploy.sh does this when it rolls back a cutover).");
            }

            // Both contexts keep their history in the same table name, so the two connection strings reaching one
            // database (localhost and 127.0.0.1, say) shows as the other context's migrations here. Migrating would put
            // this context's tables into the other's database.
            if (applied.Intersect(other.Database.GetMigrations(), StringComparer.Ordinal).Any())
            {
                throw new InvalidOperationException(
                    $"The PostgreSQL database '{database}' ({context}) holds {other.GetType().Name}'s migrations: " +
                    $"ConnectionStrings:{DatabaseProviderResolver.PostgresAppConnectionStringName} and " +
                    $"ConnectionStrings:{DatabaseProviderResolver.PostgresAuthConnectionStringName} reach one database " +
                    "under different names. The records and the accounts need a database each " +
                    "(Documents/specs/1.6D-postgresql.md, decision 2).");
            }
        }

        // EF's migrator learns whether its history table exists by reading it, and logs the read that fails on a new
        // database as a failed command (an error) on every first start: the smoke job fails on any, and at the cutover
        // it reads as a fault. So the database and the empty table come first, as Migrate would make them, and its read
        // finds them.
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(cancellationToken))
            await creator.CreateAsync(cancellationToken);
        await db.GetService<IHistoryRepository>().CreateIfNotExistsAsync(cancellationToken);

        await db.Database.MigrateAsync(cancellationToken);
        await RequireTheModelsTablesAsync(db, database, cancellationToken);
        logger.LogInformation("PostgreSQL database {Database} ({Context}) is migrated.", database, context);
        return isNew;
    }

    /// <summary>
    /// Refuses to start unless every table and column of the context's model is in the database, after migrating: a
    /// migration set that does not build the model (an empty migration regenerated on top of a snapshot that already held
    /// the change, see the runbook's "Regenerating a migration"), or a database that belongs to something else, would
    /// otherwise fail only when a page reads what is missing. Column types are not compared.
    /// </summary>
    public static async Task RequireTheModelsTablesAsync(DbContext db, string database, CancellationToken cancellationToken = default)
    {
        // The design-time model: the runtime one does not keep which tables migrations leave out.
        var model = db.GetService<IDesignTimeModel>().Model;
        var tables = model.GetRelationalModel().Tables.Where(t => !t.IsExcludedFromMigrations).ToList();

        var present = new HashSet<(string, string, string)>();
        string? currentSchema;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            // A table the model gives no schema is created in the connection's current schema, the first on its
            // search path that exists: public by default, but not when the role or the connection string sets it.
            await using (var schema = new NpgsqlCommand("SELECT current_schema()", connection))
                currentSchema = await schema.ExecuteScalarAsync(cancellationToken) as string;

            await using var command = new NpgsqlCommand(
                "SELECT n.nspname, c.relname, a.attname FROM pg_catalog.pg_attribute a " +
                "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid " +
                "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace " +
                "WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped " +
                "AND n.nspname NOT IN ('pg_catalog', 'information_schema')",
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                present.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        var defaultSchema = model.GetDefaultSchema() ?? currentSchema
            ?? throw new InvalidOperationException(
                $"The search path of the connection to the PostgreSQL database '{database}' ({db.GetType().Name}) names no " +
                "schema that exists, so the app's tables cannot be found. Fix the role's search_path or Search Path= in the " +
                "connection string.");
        var expected = tables
            .SelectMany(t => t.Columns.Select(c => (Schema: t.Schema ?? defaultSchema, Table: t.Name, Column: c.Name)))
            .ToList();
        var presentTables = present.Select(p => (p.Item1, p.Item2)).ToHashSet();
        var missingTables = expected.Select(e => (e.Schema, e.Table)).Distinct().Where(t => !presentTables.Contains(t)).ToList();
        var missingColumns = expected.Where(e => presentTables.Contains((e.Schema, e.Table)) && !present.Contains(e)).ToList();
        if (missingTables.Count == 0 && missingColumns.Count == 0)
            return;

        var examples = missingTables.Select(t => $"table {t.Schema}.{t.Table}")
            .Concat(missingColumns.Select(c => $"column {c.Schema}.{c.Table}.{c.Column}"))
            .Take(3);
        throw new InvalidOperationException(
            $"The PostgreSQL database '{database}' ({db.GetType().Name}) lacks {missingTables.Count} table(s) and " +
            $"{missingColumns.Count} column(s) of the model, such as {string.Join(", ", examples)}. Either an earlier " +
            "commit's model built it, or it belongs to something else, or both connection strings reach one database " +
            "under different names. Point the setting at the right database, or drop this one so it is built again " +
            "(scripts/run-local-demo.sh --fresh does that locally).");
    }
}
