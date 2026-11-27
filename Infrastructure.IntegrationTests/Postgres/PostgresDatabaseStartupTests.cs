using Infrastructure.IntegrationTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// What the host's PostgreSQL startup path refuses (roadmap 1.6D, PR 3): before it touches a database, which needs no
/// server, and a database that lacks the model's tables or columns, which does. The path itself, creating and filling
/// both databases, is exercised by <c>Modules.Records.UI.Tests/Postgres/PostgresHostTests</c>.
/// </summary>
public sealed class PostgresDatabaseStartupTests
{
    private const string Secret = "not-to-be-printed-7f3a";

    [Fact]
    public async Task BothContextsOnOneDatabase_IsRefused_NamingBothSettings()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            $"Host=db;Database=authority;Username=a;Password={Secret}",
            $"Host=db;Database=authority;Username=a;Password={Secret}"));

        Assert.Contains("PostgresAppConnection", error.Message);
        Assert.Contains("PostgresAuthConnection", error.Message);
        Assert.Contains("decision 2", error.Message);
        Assert.DoesNotContain(Secret, error.Message);
    }

    [Fact]
    public async Task AConnectionStringWithNoDatabase_IsRefused()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            $"Host=db;Username=a;Password={Secret}",
            "Host=db;Database=authority_auth;Username=a"));

        Assert.Contains("ConnectionStrings:PostgresAppConnection must name a database", error.Message);
        Assert.DoesNotContain(Secret, error.Message);
    }

    [Fact]
    public async Task AServerThatNeverAnswers_FailsAfterTheWait_NamingTheSettingAndNotTheValue()
    {
        // Port 1 on the loopback: nothing listens, so every attempt is refused at once.
        var started = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(
            $"Host=127.0.0.1;Port=1;Database=authority_app;Username=a;Password={Secret}",
            $"Host=127.0.0.1;Port=1;Database=authority_auth;Username=a;Password={Secret}",
            waitSeconds: 2));

        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromSeconds(2), "it waited before giving up");
        Assert.Contains("ConnectionStrings:PostgresAppConnection", error.Message);
        Assert.Contains(PostgresDatabaseStartup.WaitSecondsKey, error.Message);
        Assert.DoesNotContain(Secret, error.ToString());
    }

    [PostgresFact]
    public async Task DatabasesBuiltFromTheModel_PassTheSchemaCheck_OnEveryStart()
    {
        using var database = new PostgresTestDatabase();
        await using (var app = database.CreateAppContext())
        {
            Assert.True(await app.Database.EnsureCreatedAsync());
            await PostgresDatabaseStartup.RequireTheModelsTablesAsync(app, database.Name);
        }
        await using (var again = database.CreateAppContext())
        {
            Assert.False(await again.Database.EnsureCreatedAsync()); // the next start finds the schema present
            await PostgresDatabaseStartup.RequireTheModelsTablesAsync(again, database.Name);
        }

        using var accounts = new PostgresTestDatabase();
        await using var auth = accounts.CreateAuthContext();
        Assert.True(await auth.Database.EnsureCreatedAsync());
        await PostgresDatabaseStartup.RequireTheModelsTablesAsync(auth, accounts.Name);
    }

    /// <summary>
    /// A connection whose search path starts with another schema (set on the role, or with <c>Search Path</c> in the
    /// connection string) builds the records' tables there: the check looks for them in the current schema, not in
    /// <c>public</c>.
    /// </summary>
    [PostgresFact]
    public async Task TablesBuiltInTheConnectionsCurrentSchema_PassTheSchemaCheck()
    {
        using var database = new PostgresTestDatabase();
        database.Query("CREATE SCHEMA records");
        var connectionString = new NpgsqlConnectionStringBuilder(database.ConnectionString) { SearchPath = "records" }.ConnectionString;
        await using var app = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options,
            new TestTenantProvider(database.TenantId, database.AgencyId),
            new TestDomainEventDispatcher());

        Assert.True(await app.Database.EnsureCreatedAsync());
        Assert.NotEmpty(database.Query("SELECT 1 FROM pg_tables WHERE schemaname = 'records' AND tablename = 'Incidents'"));
        Assert.Empty(database.Query("SELECT 1 FROM pg_tables WHERE schemaname = 'public' AND tablename = 'Incidents'"));

        await PostgresDatabaseStartup.RequireTheModelsTablesAsync(app, database.Name);
    }

    /// <summary>
    /// A start that fails after building the databases (here the account import refuses its file) drops what it built,
    /// so the next start, which the container makes by itself, meets the same empty server and fails the same way: it
    /// never goes on with an empty accounts database beside a records database that now has tables, which the import
    /// would no longer fill and the seeder would (roadmap 1.6D, PR 4).
    /// </summary>
    [PostgresFact]
    public async Task AFailedStart_DropsTheDatabasesItBuilt_SoTheNextStartDecidesTheSameWay()
    {
        var server = new NpgsqlConnectionStringBuilder(PostgresTestServer.ConnectionString!) { Pooling = false };
        var suffix = Guid.NewGuid().ToString("N");
        var appName = $"authority_test_{suffix}_app";
        var authName = $"authority_test_{suffix}_auth";
        var file = Path.Combine(Path.GetTempPath(), $"not-accounts-{suffix}.db");
        await using (var sqlite = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            await sqlite.OpenAsync();
            await using var create = sqlite.CreateCommand();
            create.CommandText = "CREATE TABLE \"Incidents\" (\"Id\" TEXT PRIMARY KEY)";
            await create.ExecuteNonQueryAsync();
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DefaultDatabaseProvider"] = "Postgres",
                ["ConnectionStrings:PostgresAppConnection"] = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = appName }.ConnectionString,
                ["ConnectionStrings:PostgresAuthConnection"] = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = authName }.ConnectionString,
                [PostgresDatabaseStartup.WaitSecondsKey] = "5",
                [LegacyAuthImport.SqlitePathKey] = file,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: false, configuration);
            return new AppDbContext(options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
        });
        services.AddScoped(_ =>
        {
            var options = new DbContextOptionsBuilder<AuthDbContext>();
            Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: true, configuration);
            return new AuthDbContext(options.Options);
        });
        await using var provider = services.BuildServiceProvider();

        try
        {
            foreach (var start in new[] { "first", "second" })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => PostgresDatabaseStartup.PrepareAsync(provider, configuration, NullLogger.Instance));
                Assert.Contains("no AspNetUsers table", error.Message);
                Assert.True(await DatabaseCountAsync(server, appName, authName) == 0, $"the {start} start left a database it built");
            }
        }
        finally
        {
            await using var connection = new NpgsqlConnection(Maintenance(server));
            await connection.OpenAsync();
            foreach (var name in new[] { appName, authName })
            {
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
                await drop.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    private static string Maintenance(NpgsqlConnectionStringBuilder server) =>
        new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;

    private static async Task<long> DatabaseCountAsync(NpgsqlConnectionStringBuilder server, params string[] names)
    {
        await using var connection = new NpgsqlConnection(Maintenance(server));
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = ANY(@names)", connection);
        count.Parameters.AddWithValue("names", names);
        return (long)(await count.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// The accounts' setting names a database that already has a table of something else, as when both settings reach
    /// one database under different host names: EnsureCreated leaves it as it is, and the check refuses it.
    /// </summary>
    [PostgresFact]
    public async Task ADatabaseWithoutTheContextsTables_IsRefused_NamingTheDatabaseAndTheContext()
    {
        using var database = new PostgresTestDatabase();
        database.Query("CREATE TABLE stray (id integer)");
        await using var auth = database.CreateAuthContext();
        Assert.False(await auth.Database.EnsureCreatedAsync());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostgresDatabaseStartup.RequireTheModelsTablesAsync(auth, database.Name));

        Assert.Contains($"'{database.Name}' (AuthDbContext)", error.Message);
        Assert.Contains("table auth.", error.Message);
    }

    [PostgresFact]
    public async Task ADatabaseBuiltByAnEarlierModel_IsRefused_NamingTheMissingColumn()
    {
        using var database = new PostgresTestDatabase();
        await using (var built = database.CreateAppContext())
            await built.Database.EnsureCreatedAsync();
        database.Query("ALTER TABLE \"Incidents\" DROP COLUMN \"RecordNumber\" CASCADE");
        await using var app = database.CreateAppContext();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostgresDatabaseStartup.RequireTheModelsTablesAsync(app, database.Name));

        Assert.Contains($"'{database.Name}' (AppDbContext)", error.Message);
        Assert.Contains("0 table(s) and 1 column(s)", error.Message);
        Assert.Contains("column public.Incidents.RecordNumber", error.Message);
    }

    private static Task PrepareAsync(string app, string auth, int waitSeconds = 1)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DefaultDatabaseProvider"] = "Postgres",
                ["ConnectionStrings:PostgresAppConnection"] = app,
                ["ConnectionStrings:PostgresAuthConnection"] = auth,
                [PostgresDatabaseStartup.WaitSecondsKey] = waitSeconds.ToString(),
            })
            .Build();
        return PostgresDatabaseStartup.PrepareAsync(new ServiceCollection().BuildServiceProvider(), configuration, NullLogger.Instance);
    }
}
