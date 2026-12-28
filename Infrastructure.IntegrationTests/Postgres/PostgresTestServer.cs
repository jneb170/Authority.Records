using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The PostgreSQL server the tests in this folder use (roadmap 1.6D). It is named by the environment
/// variable <c>AUTHORITY_TEST_POSTGRES</c>: a connection string with no database, for a role that may
/// create databases, for example <c>Host=localhost;Username=postgres</c>. A superuser, or a role in
/// <c>pg_signal_backend</c>, cleans up at once; any other role with CREATEDB works too, a little slower.
/// </summary>
/// <remarks>
/// When the variable is not set, tests marked <see cref="PostgresFactAttribute"/> are skipped, so
/// <c>dotnet test</c> still works on a machine with no PostgreSQL. CI sets it, and
/// <see cref="PostgresTestsRunInCiTests"/> fails there if it is missing, so CI cannot pass by skipping.
/// </remarks>
public static class PostgresTestServer
{
    public const string EnvironmentVariable = "AUTHORITY_TEST_POSTGRES";

    public static string? ConnectionString
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(EnvironmentVariable);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public static bool IsConfigured => ConnectionString is not null;
}

/// <summary>A test that needs a real PostgreSQL server. Skipped when none is configured.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (!PostgresTestServer.IsConfigured)
            Skip = $"Needs a PostgreSQL server: set {PostgresTestServer.EnvironmentVariable}.";
    }
}

/// <summary>
/// One empty database with a random name, created with the collation the demo uses (ICU en-US) and
/// dropped on dispose. The contexts it hands out have no schema until the test builds one.
/// </summary>
public sealed class PostgresTestDatabase : IDisposable
{
    private readonly string _serverConnectionString;

    public PostgresTestDatabase()
    {
        _serverConnectionString = PostgresTestServer.ConnectionString
            ?? throw new InvalidOperationException($"{PostgresTestServer.EnvironmentVariable} is not set.");

        Name = "authority_test_" + Guid.NewGuid().ToString("N");

        // template0, because a database can only take a collation different from its template's when
        // the template is the pristine one. The name is generated here, so quoting it is safe.
        ExecuteOnServer(
            $"CREATE DATABASE \"{Name}\" TEMPLATE template0 ENCODING 'UTF8' LOCALE_PROVIDER icu ICU_LOCALE 'en-US'");

        // Pooling off: a pooled connection would keep the database busy after the test.
        ConnectionString = new NpgsqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = Name,
            Pooling = false,
        }.ConnectionString;
    }

    public string Name { get; }

    public string ConnectionString { get; }

    public Guid TenantId { get; } = Guid.NewGuid();

    public Guid AgencyId { get; } = Guid.NewGuid();

    public AppDbContext CreateAppContext() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options,
            new TestTenantProvider(TenantId, AgencyId),
            new TestDomainEventDispatcher());

    public AuthDbContext CreateAuthContext() =>
        new(new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>Runs a query on this database and returns the first column of each row as text.</summary>
    public List<string?> Query(string sql)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        using var reader = command.ExecuteReader();
        var rows = new List<string?>();
        while (reader.Read())
            rows.Add(reader.IsDBNull(0) ? null : reader.GetValue(0).ToString());
        return rows;
    }

    /// <summary>
    /// Waits until another session of this database waits for a lock, so that two saves have met. The guard is long: it is for a change that lets
    /// nobody wait any more, not for a slow machine.
    /// </summary>
    public async Task UntilSomebodyWaitsAsync()
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (Query("SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").Count == 0)
            await Task.Delay(20, guard.Token);
    }

    private string BackupName => Name + "_backup";
    private bool _backedUp;

    /// <summary>Copies the database as it is now, every table with its rows, as the deploy's own snapshot does (deploy.sh).</summary>
    public void BackUp()
    {
        ExecuteOnServer($"DROP DATABASE IF EXISTS \"{BackupName}\"");
        Copy(from: Name, to: BackupName);
        _backedUp = true;
    }

    /// <summary>Puts the copy <see cref="BackUp"/> made in the database's place. The copy is kept.</summary>
    public void Restore()
    {
        Assert.True(_backedUp);
        WhenFree(() => ExecuteOnServer($"DROP DATABASE \"{Name}\""));
        Copy(from: BackupName, to: Name);
    }

    private void Copy(string from, string to) => WhenFree(() => ExecuteOnServer($"CREATE DATABASE \"{to}\" TEMPLATE \"{from}\""));

    /// <summary>A database is copied or dropped only while nobody is in it, and an autovacuum worker may be for a moment.</summary>
    private static void WhenFree(Action act)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                act();
                return;
            }
            catch (PostgresException error) when (error.SqlState == "55006" && attempt < 150)
            {
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>
    /// Drops the database. Never throws: a clean-up that fails must not fail the test that passed.
    /// </summary>
    /// <remarks>
    /// The test's own connections are unpooled and already closed, but an autovacuum worker may be
    /// visiting a database this new. FORCE ends that session only for a superuser or a member of
    /// pg_signal_backend; for any other role the drop is refused (42501) until the worker leaves, so it
    /// is tried again for a few seconds, without FORCE once FORCE has been refused. A database that
    /// still cannot be dropped is left behind; its name starts with "authority_test_".
    /// </remarks>
    public void Dispose()
    {
        Drop(Name);
        if (_backedUp)
            Drop(BackupName);
    }

    private void Drop(string name)
    {
        var force = true;
        for (var attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                ExecuteOnServer($"DROP DATABASE IF EXISTS \"{name}\"" + (force ? " WITH (FORCE)" : string.Empty));
                return;
            }
            catch (PostgresException error) when (error.SqlState is "42501" or "55006")
            {
                // 42501: not allowed to end the other session. 55006: the database is still in use.
                force = force && error.SqlState != "42501";
                Thread.Sleep(200);
            }
            catch (NpgsqlException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Runs a statement on the server, outside this database: for what a connection to the database cannot do, such as
    /// dropping a role that owned it once it is gone.
    /// </summary>
    public void ExecuteOnServer(string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(_serverConnectionString) { Pooling = false };
        if (string.IsNullOrEmpty(builder.Database))
            builder.Database = "postgres";

        using var connection = new NpgsqlConnection(builder.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }
}

/// <summary>
/// CI must run the PostgreSQL tests, not skip them. GitHub Actions sets <c>CI=true</c>; the workflow
/// gives the job a PostgreSQL service and sets <see cref="PostgresTestServer.EnvironmentVariable"/>.
/// </summary>
public sealed class PostgresTestsRunInCiTests
{
    [Fact]
    public void InCi_ThePostgresServerIsConfigured()
    {
        var inCi = string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);
        if (!inCi)
            return;

        Assert.True(
            PostgresTestServer.IsConfigured,
            $"CI is set but {PostgresTestServer.EnvironmentVariable} is not, so every PostgreSQL test was skipped. " +
            "The build-and-test job in .github/workflows/deploy.yml must start the postgres service and set the variable.");
    }
}
