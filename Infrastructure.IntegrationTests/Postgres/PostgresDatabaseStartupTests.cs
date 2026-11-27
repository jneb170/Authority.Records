using Infrastructure.IntegrationTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Shared.Infrastructure.Identity;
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
    /// A start whose account import fails (here the file is not an accounts file) leaves both databases built but empty,
    /// since a failed copy commits nothing. The next start, which the container makes by itself, finds them empty and
    /// imports, instead of letting the seeder fill the accounts (roadmap 1.6D, PR 4).
    /// </summary>
    [PostgresFact]
    public async Task AFailedImport_IsTriedAgain_ByTheNextStart()
    {
        await using var host = new ImportingStart();
        await host.WriteFileAsync("CREATE TABLE \"Incidents\" (\"Id\" TEXT PRIMARY KEY)");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(host.StartAsync);
        Assert.Contains("no AspNetUsers table", error.Message);
        Assert.Equal("0", await host.UsersAsync());

        await host.WriteAccountsFileAsync();
        await host.StartAsync();

        Assert.Equal("1", await host.UsersAsync());
    }

    /// <summary>
    /// After the cutover the records hold rows. An accounts database emptied then (every account deleted, the tables
    /// truncated) is not filled again from the file, which holds the accounts as they were on the day of the cutover.
    /// </summary>
    [PostgresFact]
    public async Task AnEmptiedAccountsDatabase_BesideRecordsThatHoldRows_IsNotFilledAgain()
    {
        await using var host = new ImportingStart();
        await host.WriteAccountsFileAsync();
        await host.StartAsync();
        Assert.Equal("1", await host.UsersAsync());

        await host.ExecuteAsync(host.AppName,
            "INSERT INTO \"NameDuplicateScanStates\" (\"Id\", \"JurisdictionId\", \"LastNamesScanned\", \"LastPairsFound\", \"LastPairsClosed\") " +
            "VALUES (gen_random_uuid(), gen_random_uuid(), 0, 0, 0)");
        await host.ExecuteAsync(host.AuthName,
            "TRUNCATE auth.\"AspNetUserTokens\", auth.\"AspNetUserLogins\", auth.\"AspNetUserClaims\", auth.\"AspNetUserRoles\", " +
            "auth.\"UserAgencies\", auth.\"AspNetUsers\", auth.\"AspNetRoleClaims\", auth.\"AspNetRoles\", auth.\"Agencies\", auth.\"Jurisdictions\" CASCADE");

        await host.StartAsync();

        Assert.Equal("0", await host.UsersAsync());
    }

    /// <summary>The host's startup path with its real provider options, on two new databases and an import file.</summary>
    private sealed class ImportingStart : IAsyncDisposable
    {
        private readonly NpgsqlConnectionStringBuilder _server = new(PostgresTestServer.ConnectionString!) { Pooling = false };
        private readonly string _file = Path.Combine(Path.GetTempPath(), $"import-{Guid.NewGuid():N}.db");
        private readonly IConfiguration _configuration;
        private readonly ServiceProvider _services;

        public ImportingStart()
        {
            var suffix = Guid.NewGuid().ToString("N");
            AppName = $"authority_test_{suffix}_app";
            AuthName = $"authority_test_{suffix}_auth";
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DefaultDatabaseProvider"] = "Postgres",
                    ["ConnectionStrings:PostgresAppConnection"] = On(AppName),
                    ["ConnectionStrings:PostgresAuthConnection"] = On(AuthName),
                    [PostgresDatabaseStartup.WaitSecondsKey] = "5",
                    [LegacyAuthImport.SqlitePathKey] = _file,
                })
                .Build();
            var services = new ServiceCollection();
            services.AddScoped(_ =>
            {
                var options = new DbContextOptionsBuilder<AppDbContext>();
                Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: false, _configuration);
                return new AppDbContext(options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
            });
            services.AddScoped(_ =>
            {
                var options = new DbContextOptionsBuilder<AuthDbContext>();
                Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: true, _configuration);
                return new AuthDbContext(options.Options);
            });
            _services = services.BuildServiceProvider();
        }

        public string AppName { get; }

        public string AuthName { get; }

        public Task StartAsync() => PostgresDatabaseStartup.PrepareAsync(_services, _configuration, NullLogger.Instance);

        public async Task WriteFileAsync(string sql)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(_file);
            await using var sqlite = new SqliteConnection($"Data Source={_file};Pooling=False");
            await sqlite.OpenAsync();
            await using var command = sqlite.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>An accounts file with one user, as the demo's auth.db holds.</summary>
        public async Task WriteAccountsFileAsync()
        {
            SqliteConnection.ClearAllPools();
            File.Delete(_file);
            await using var sqlite = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite($"Data Source={_file};Pooling=False").Options);
            await sqlite.Database.EnsureCreatedAsync();
            sqlite.Users.Add(new ApplicationUser
            {
                UserName = "kept@example.test",
                NormalizedUserName = "KEPT@EXAMPLE.TEST",
                Email = "kept@example.test",
                NormalizedEmail = "KEPT@EXAMPLE.TEST",
                SecurityStamp = Guid.NewGuid().ToString(),
                FirstName = "Kept",
                LastName = "Account",
            });
            await sqlite.SaveChangesAsync();
        }

        public async Task<string?> UsersAsync()
        {
            await using var connection = new NpgsqlConnection(On(AuthName));
            await connection.OpenAsync();
            await using var count = new NpgsqlCommand("SELECT count(*)::text FROM auth.\"AspNetUsers\"", connection);
            return (string?)await count.ExecuteScalarAsync();
        }

        public async Task ExecuteAsync(string database, string sql)
        {
            await using var connection = new NpgsqlConnection(On(database));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private string On(string database) => new NpgsqlConnectionStringBuilder(_server.ConnectionString) { Database = database }.ConnectionString;

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await using (var connection = new NpgsqlConnection(Maintenance(_server)))
            {
                await connection.OpenAsync();
                foreach (var name in new[] { AppName, AuthName })
                {
                    await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
                    await drop.ExecuteNonQueryAsync();
                }
            }

            SqliteConnection.ClearAllPools();
            File.Delete(_file);
        }
    }

    private static string Maintenance(NpgsqlConnectionStringBuilder server) =>
        new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;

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
