using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Records.UI.Tests.Api;
using Npgsql;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Postgres;

/// <summary>
/// The server the tests in this folder use (roadmap 1.6D): the environment variable
/// <c>AUTHORITY_TEST_POSTGRES</c>, a connection string with no database for a role that may create databases,
/// as for <c>Infrastructure.IntegrationTests/Postgres</c>. Tests marked <see cref="PostgresFactAttribute"/> are
/// skipped without it; CI sets it, and the guard there fails a CI run that has not.
/// </summary>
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

    /// <summary>Runs a statement on the server's maintenance database.</summary>
    public static async Task ExecuteAsync(string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false };
        if (string.IsNullOrEmpty(builder.Database))
            builder.Database = "postgres";
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a query on <paramref name="database"/> and returns the first column of each row as text.</summary>
    public static async Task<List<string?>> QueryAsync(string database, string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false, Database = database };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string?>();
        while (await reader.ReadAsync())
            rows.Add(reader.IsDBNull(0) ? null : reader.GetValue(0).ToString());
        return rows;
    }

    /// <summary>Drops a test database. Never throws: a clean-up that fails must not fail a test that passed.</summary>
    public static async Task DropAsync(string database)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                await ExecuteAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
                return;
            }
            catch (PostgresException error) when (error.SqlState is "42501" or "55006")
            {
                await Task.Delay(200);
            }
            catch (NpgsqlException)
            {
                return;
            }
        }
    }
}

/// <summary>A test that needs a real PostgreSQL server. Skipped when none is configured.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (PostgresTestServer.ConnectionString is null)
            Skip = $"Needs a PostgreSQL server: set {PostgresTestServer.EnvironmentVariable}.";
    }
}

/// <summary>
/// The real UI host (<c>Program</c>) on PostgreSQL, as the demo will run it after the cutover: the Production
/// environment, <c>DefaultDatabaseProvider=Postgres</c>, the demo seeder on, two databases. The records database is
/// created empty beforehand with the ICU collation the demo uses; the accounts database does not exist, so the host's
/// startup path creates it (the demo's role may create databases). Only the background services are removed, so
/// nothing races the tests. Both databases are dropped afterwards.
/// </summary>
public sealed class PostgresHost : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = Modules.Records.UI.Demo.DemoUserDefaults.Password;

    private readonly string _suffix = Guid.NewGuid().ToString("N");

    /// <summary>The attachments' files (roadmap 1.8): a temporary directory, not the source tree's App_Data.</summary>
    private readonly string _attachmentDirectory = Directory.CreateTempSubdirectory("postgres-test-attachments-").FullName;

    public string AppDatabase => $"authority_test_host_app_{_suffix}";

    public string AuthDatabase => $"authority_test_host_auth_{_suffix}";

    // Match the demo and production pool cap (deploy/aws/deploy.sh, scripts/run-local-demo.sh) so the
    // 70-way concurrency tests in PostgresHostTests cannot exhaust PostgreSQL's default max_connections (100).
    private string ConnectionTo(string database) =>
        new NpgsqlConnectionStringBuilder(PostgresTestServer.ConnectionString)
        {
            Database = database,
            MaxPoolSize = 15,
        }.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Production);
        builder.UseSetting("DefaultDatabaseProvider", "Postgres");
        builder.UseSetting("ConnectionStrings:PostgresAppConnection", ConnectionTo(AppDatabase));
        builder.UseSetting("ConnectionStrings:PostgresAuthConnection", ConnectionTo(AuthDatabase));
        builder.UseSetting("Demo:Enabled", "true");
        builder.UseSetting("About:Enabled", "false");
        builder.UseSetting("Api:SignIn:PermitLimit", "10000");
        builder.UseSetting("Database:StartupWaitSeconds", "10");
        builder.UseSetting("Attachments:StoragePath", Path.Combine(_attachmentDirectory, "store"));
        builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
    }

    public async Task InitializeAsync()
    {
        if (PostgresTestServer.ConnectionString is null)
            return; // every test here is skipped

        await PostgresTestServer.ExecuteAsync(
            $"CREATE DATABASE \"{AppDatabase}\" TEMPLATE template0 ENCODING 'UTF8' LOCALE_PROVIDER icu ICU_LOCALE 'en-US'");

        // Starts the host: Program prepares both databases and seeds the demo, as on the demo's first start.
        _ = Services;
    }

    /// <summary>A client on HTTPS with its own cookie jar, so the Secure session cookie is kept and sent.</summary>
    public ApiClient NewClient() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    }), NextCodeAsync);

    /// <summary>As <see cref="ApiTestHost.NextCodeAsync"/>, for an account known by its email.</summary>
    private async Task<string> NextCodeAsync(TestAccount account)
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users
            .Where(u => u.Email == account.Email)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)null));
        return Totp.Code(account.AuthenticatorKey!);
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        try { Directory.Delete(_attachmentDirectory, recursive: true); } catch (IOException) { }
        NpgsqlConnection.ClearAllPools();
        if (PostgresTestServer.ConnectionString is null)
            return;
        await PostgresTestServer.DropAsync(AppDatabase);
        await PostgresTestServer.DropAsync(AuthDatabase);
    }
}

/// <summary>
/// CI must run the UI PostgreSQL tests, not skip them. GitHub Actions sets <c>CI=true</c>; the
/// <c>ui-tests</c> job in <c>.github/workflows/deploy.yml</c> starts PostgreSQL and sets
/// <see cref="PostgresTestServer.EnvironmentVariable"/>.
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
            PostgresTestServer.ConnectionString is not null,
            $"CI is set but {PostgresTestServer.EnvironmentVariable} is not, so every UI PostgreSQL test was skipped. " +
            "The ui-tests job in .github/workflows/deploy.yml must start PostgreSQL and set the variable.");
    }
}
