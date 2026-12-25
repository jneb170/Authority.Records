using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Shared.Infrastructure;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// How the PostgreSQL provider is selected and wired (roadmap 1.6D). No server needed, but to ask a session of its settings.
/// </summary>
public sealed class PostgresProviderWiringTests
{
    private static IConfiguration Configuration(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => s.Value))
            .Build();

    [Theory]
    [InlineData("Postgres", DatabaseProvider.Postgres)]
    [InlineData("postgres", DatabaseProvider.Postgres)]
    [InlineData("PostgreSQL", DatabaseProvider.Postgres)]
    [InlineData("Npgsql", DatabaseProvider.Postgres)]
    [InlineData(" Postgres ", DatabaseProvider.Postgres)]
    [InlineData("", DatabaseProvider.Postgres)]
    [InlineData(null, DatabaseProvider.Postgres)]
    [InlineData("Sqlite", DatabaseProvider.Sqlite)]
    [InlineData("sqlite", DatabaseProvider.Sqlite)]
    public void TheProvider_ComesFromDefaultDatabaseProvider(string? value, DatabaseProvider expected) =>
        Assert.Equal(expected, DatabaseProviderResolver.Resolve(Configuration(("DefaultDatabaseProvider", value))));

    // SQL Server was retired (spec section 9: refused since PR 6, its code deleted by PR 7). A setting that still names
    // it is refused with a message naming the item and what to use instead. Before the cutover an unknown value meant
    // SQL Server too.
    [Theory]
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    public void SqlServer_IsRefused_NamingTheRoadmapItem(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => DatabaseProviderResolver.Resolve(Configuration(("DefaultDatabaseProvider", value))));
        Assert.Contains("1.6D", error.Message);
        Assert.Contains("PostgresAppConnection", error.Message);
    }

    [Theory]
    [InlineData("Oracle")]
    [InlineData("MySql")]
    public void AnUnknownProvider_IsRefused(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => DatabaseProviderResolver.Resolve(Configuration(("DefaultDatabaseProvider", value))));
        Assert.Contains(value, error.Message);
    }

    [Fact]
    public void NoMember_HasTheValueSqlServerHad()
    {
        // An unset field (0, SQL Server's value before it was deleted) is no provider, not SQLite, the tests' database.
        Assert.False(Enum.IsDefined(typeof(DatabaseProvider), 0));
        Assert.Equal(1, (int)DatabaseProvider.Sqlite);
        Assert.Equal(2, (int)DatabaseProvider.Postgres);
    }

    [Fact]
    public void AnUnsetProvider_GetsNoConnectionString()
    {
        var configuration = Configuration(
            ("ConnectionStrings:SqliteAppConnection", "Data Source=:memory:"),
            ("ConnectionStrings:SqliteAuthConnection", "Data Source=:memory:"));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => DatabaseProviderResolver.GetConnectionString(configuration, default, isAuth: false));
    }

    [Theory]
    [InlineData(Npgsql.PostgresErrorCodes.DeadlockDetected, true)]
    [InlineData(Npgsql.PostgresErrorCodes.SerializationFailure, true)]
    [InlineData(Npgsql.PostgresErrorCodes.UniqueViolation, false)]
    public void TheAuditWriter_TakesAPostgresDeadlockForBusy(string sqlState, bool busy)
    {
        // The SQL Server deadlock retry (1205) went with the provider; PostgreSQL's own codes take its place.
        var error = new Npgsql.PostgresException("message", "ERROR", "ERROR", sqlState);

        Assert.Equal(busy, Shared.Infrastructure.Audit.AppDbContextAuditWriter.IsBusy(new DbUpdateException("save", error)));
    }

    [Theory]
    [InlineData("Host=db;Database=a", "-c jit=off")]
    [InlineData("Host=db;Database=a;Options=-c statement_timeout=90000", "-c statement_timeout=90000 -c jit=off")]
    [InlineData("Host=db;Database=a;Options=-c jit=on", "-c jit=on")]
    public void TheConnection_TurnsJitOff_UnlessItSaysOtherwise(string configured, string options)
    {
        var made = new Npgsql.NpgsqlConnectionStringBuilder(DatabaseProviderResolver.WithoutJit(configured));
        Assert.Equal(("db", "a", options), (made.Host, made.Database, made.Options));
    }

    [PostgresFact]
    public async Task ThePostgresSessions_CompileNoQuery()
    {
        var server = PostgresTestServer.ConnectionString + ";Database=postgres";
        foreach (var isAuth in new[] { false, true })
        {
            var options = new DbContextOptionsBuilder();
            DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth,
                Configuration(("ConnectionStrings:PostgresAppConnection", server), ("ConnectionStrings:PostgresAuthConnection", server)));
            await using var context = new DbContext(options.Options);

            Assert.Equal("off", (await context.Database.SqlQueryRaw<string>("SELECT current_setting('jit') AS \"Value\"").ToListAsync()).Single());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Postgres")]
    public void DotnetEf_TakesThePostgresConnection(string? provider)
    {
        var configuration = Configuration(
            ("DefaultDatabaseProvider", provider),
            ("ConnectionStrings:PostgresAppConnection", "Host=db;Database=authority_app"),
            ("ConnectionStrings:PostgresAuthConnection", "Host=db;Database=authority_auth"));

        Assert.Equal("Host=db;Database=authority_app", DesignTimeConfiguration.PostgresConnectionString(configuration, isAuth: false));
        Assert.Equal("Host=db;Database=authority_auth", DesignTimeConfiguration.PostgresConnectionString(configuration, isAuth: true));
    }

    [Fact]
    public void DotnetEf_RefusesSqlite_WhichHasNoMigrationSet()
    {
        // Otherwise "dotnet ef migrations add" with DefaultDatabaseProvider=Sqlite would start a SQLite set beside the
        // PostgreSQL one, which nothing applies.
        var configuration = Configuration(
            ("DefaultDatabaseProvider", "Sqlite"),
            ("ConnectionStrings:SqliteAppConnection", "Data Source=:memory:"),
            ("ConnectionStrings:SqliteAuthConnection", "Data Source=:memory:"));

        var error = Assert.Throws<InvalidOperationException>(
            () => DesignTimeConfiguration.PostgresConnectionString(configuration, isAuth: false));
        Assert.Contains("PostgreSQL migration sets only", error.Message);
    }

    [Fact]
    public void EachContext_HasItsOwnConnectionString()
    {
        var configuration = Configuration(
            ("ConnectionStrings:PostgresAppConnection", "Host=db;Database=authority_app"),
            ("ConnectionStrings:PostgresAuthConnection", "Host=db;Database=authority_auth"));

        Assert.Equal(
            "Host=db;Database=authority_app",
            DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth: false));
        Assert.Equal(
            "Host=db;Database=authority_auth",
            DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth: true));
    }

    [Fact]
    public void AConnectionString_IsUsedAsWritten()
    {
        // The SQLite strings expand %VARIABLES%. A PostgreSQL string carries a password, which may
        // contain a percent sign and must not be touched.
        Environment.SetEnvironmentVariable("AUTHORITY_TEST_EXPANSION", "expanded");
        try
        {
            var configuration = Configuration(
                ("ConnectionStrings:PostgresAppConnection", "Host=db;Password=a%AUTHORITY_TEST_EXPANSION%b"));

            Assert.Equal(
                "Host=db;Password=a%AUTHORITY_TEST_EXPANSION%b",
                DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth: false));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AUTHORITY_TEST_EXPANSION", null);
        }
    }

    [Theory]
    [InlineData(false, "PostgresAppConnection")]
    [InlineData(true, "PostgresAuthConnection")]
    public void AMissingConnectionString_IsNamedInTheError(bool isAuth, string name)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            DatabaseProviderResolver.GetConnectionString(Configuration(), DatabaseProvider.Postgres, isAuth));

        Assert.Contains(name, error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankConnectionString_IsMissingToo(string blank)
    {
        // An env file can carry the key with nothing after it. Npgsql would accept that and fail on the
        // first connection without naming the setting.
        var configuration = Configuration(("ConnectionStrings:PostgresAppConnection", blank));

        var error = Assert.Throws<InvalidOperationException>(() =>
            DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth: false));

        Assert.Contains("PostgresAppConnection", error.Message);
    }

    [Fact]
    public void ThePostgresContexts_UseNpgsql_AndTheirMigrationSetMatchesTheModel()
    {
        var configuration = Configuration(
            ("ConnectionStrings:PostgresAppConnection", "Host=127.0.0.1;Port=1;Database=none"),
            ("ConnectionStrings:PostgresAuthConnection", "Host=127.0.0.1;Port=1;Database=none"));

        var appOptions = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(appOptions, DatabaseProvider.Postgres, isAuth: false, configuration);
        var authOptions = new DbContextOptionsBuilder<AuthDbContext>();
        DependencyInjection.ConfigureProvider(authOptions, DatabaseProvider.Postgres, isAuth: true, configuration);

        using var app = new AppDbContext(
            appOptions.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
        using var auth = new AuthDbContext(authOptions.Options);

        Assert.True(app.Database.IsNpgsql());
        Assert.True(auth.Database.IsNpgsql());

        // The guard from the 1.6D cutover (Documents/specs/1.6D-postgresql.md, section 5): a PR that changes the
        // model adds a migration to the PostgreSQL set (the runbook's "Migrations" section), or this fails. No
        // connection is needed.
        Assert.NotEmpty(app.Database.GetMigrations());
        Assert.NotEmpty(auth.Database.GetMigrations());
        Assert.False(app.Database.HasPendingModelChanges(),
            "AppDbContext's model has changed since its last PostgreSQL migration: add one (runbook, \"Migrations\").");
        Assert.False(auth.Database.HasPendingModelChanges(),
            "AuthDbContext's model has changed since its last PostgreSQL migration: add one (runbook, \"Migrations\").");
    }

    [Fact]
    public void Sqlite_HasNoMigrationSet_SinceTheCutover()
    {
        var configuration = Configuration(
            ("ConnectionStrings:SqliteAppConnection", "Data Source=:memory:"),
            ("ConnectionStrings:SqliteAuthConnection", "Data Source=:memory:"));

        var appOptions = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(appOptions, DatabaseProvider.Sqlite, isAuth: false, configuration);

        using var app = new AppDbContext(
            appOptions.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());

        // SQLite is for the tests only, and builds its schema from the model (Program.cs, and EnsureCreated in the
        // fixtures). A SQLite migration added to the assembly would be ignored by both.
        Assert.True(app.Database.IsSqlite());
        Assert.Empty(app.Database.GetMigrations());
    }
}
