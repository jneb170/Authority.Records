using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Tests.Postgres;
using Npgsql;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Health;

/// <summary>
/// <c>GET /health/live</c> and <c>GET /health/ready</c> (issue #129) over a test server with the production checks.
/// Most run against in-memory SQLite databases built from the model, as the tests build SQLite since the 1.6D cutover;
/// the migration check's tests run on PostgreSQL, the one provider with a migration set (they need a server, see
/// <see cref="PostgresFactAttribute"/>).
/// </summary>
public sealed class ReadinessEndpointTests : IAsyncLifetime
{
    // Named shared-cache in-memory databases, kept alive by the two open connections below.
    // Each context opens its own connection: /health/ready runs its checks concurrently, and
    // one SqliteConnection shared between them failed checks at random under a loaded test run.
    private readonly string _appDatabase = InMemoryDatabase("app");
    private readonly string _authDatabase = InMemoryDatabase("auth");
    private readonly SqliteConnection _appConnection;
    private readonly SqliteConnection _authConnection;

    public ReadinessEndpointTests()
    {
        _appConnection = new SqliteConnection(_appDatabase);
        _authConnection = new SqliteConnection(_authDatabase);
    }

    private static string InMemoryDatabase(string name) => new SqliteConnectionStringBuilder
    {
        DataSource = $"readiness-{name}-{Guid.NewGuid():N}",
        Mode = SqliteOpenMode.Memory,
        Cache = SqliteCacheMode.Shared,
    }.ToString();
    private readonly MovableTime _time = new(DateTimeOffset.UtcNow);
    private readonly ApplicationActivityTracker _activity = new();
    private readonly OutboxProcessorStatus _processor = new();
    private readonly CourtOrderRestoreStatus _restore = new();
    private WebApplication? _app;
    private readonly List<string> _postgresDatabases = new();

    [Fact]
    public async Task Live_IsHealthy_WithoutTouchingTheDatabases()
    {
        // No database at all: liveness must not depend on one.
        var client = await StartAsync(Databases.None);

        var response = await client.GetAsync(HealthEndpoints.LivePath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Healthy"}""", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Ready_MigratedDatabasesAndNoBacklog_Returns200()
    {
        var client = await StartAsync(Databases.Migrated);

        var response = await client.GetAsync(HealthEndpoints.ReadyPath);
        var checks = await ChecksAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", checks[HealthEndpoints.DatabasesCheck]);
        Assert.Equal("Healthy", checks[HealthEndpoints.MigrationsCheck]);
        Assert.Equal("Healthy", checks[HealthEndpoints.OutboxCheck]);
    }

    [PostgresFact]
    public async Task Ready_MigratedPostgresDatabases_ReportNoPendingMigrations()
    {
        var client = await StartAsync(Databases.Migrated, onPostgres: true);

        var response = await client.GetAsync(HealthEndpoints.ReadyPath);
        var checks = await ChecksAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", checks[HealthEndpoints.MigrationsCheck]);
    }

    [PostgresFact]
    public async Task Ready_UnmigratedDatabase_Returns503()
    {
        // Created from the model without the migrations history, as a database whose migrations
        // were never run looks to EF.
        var client = await StartAsync(Databases.CreatedWithoutMigrations, onPostgres: true);

        var response = await client.GetAsync(HealthEndpoints.ReadyPath);
        var checks = await ChecksAsync(response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", checks[HealthEndpoints.MigrationsCheck]);
        Assert.Equal("Healthy", checks[HealthEndpoints.DatabasesCheck]);
    }

    [Fact]
    public async Task Ready_NoDatabase_Returns503WithoutDetails()
    {
        var client = await StartAsync(Databases.None);

        var response = await client.GetAsync(HealthEndpoints.ReadyPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("SQLite", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("table", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["checks", "status"], JsonDocument.Parse(body).RootElement.EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task Ready_OutboxEventOlderThanTheLimit_Returns503()
    {
        var client = await StartAsync(Databases.Migrated);
        await AddOutboxMessageAsync();

        _time.Advance(TimeSpan.FromMinutes(4));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime); // users are active, so the processor should be running
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);

        _time.Advance(TimeSpan.FromMinutes(2));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);
        var response = await client.GetAsync(HealthEndpoints.ReadyPath);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", (await ChecksAsync(response))[HealthEndpoints.OutboxCheck]);
    }

    [Fact]
    public async Task Ready_OutboxLimitIsConfigurable()
    {
        var client = await StartAsync(Databases.Migrated, maxOutboxLag: "00:30:00");
        await AddOutboxMessageAsync();

        _time.Advance(TimeSpan.FromMinutes(10));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);
    }

    /// <summary>
    /// Roadmap 1.20, D29: a deploy waits for readiness and rolls back without it, so what a restored backup left for a person to look at
    /// is said and is never a reason to answer 503.
    /// </summary>
    [Theory]
    [InlineData("everything in order", "Healthy")]
    [InlineData("removed again", "Healthy")]
    [InlineData("a record could not be removed", "Degraded")]
    [InlineData("an entry cannot be read", "Degraded")]
    [InlineData("the check failed", "Degraded")]
    public async Task Ready_WhatARestoredBackupLeftForAPerson_IsSaid_AndNeverKeepsTheAppFromServing(string found, string expected)
    {
        var client = await StartAsync(Databases.Migrated);
        Assert.Equal("Healthy", (await ChecksAsync(await client.GetAsync(HealthEndpoints.ReadyPath)))[HealthEndpoints.RestoreCheck]); // before any

        _restore.Set(new CourtOrderRestoreReport(Entries: 3, RemovedAgain: found == "removed again" ? 2 : 0,
            Unresolved: found == "a record could not be removed" ? 1 : 0, Held: 0, Damaged: found == "an entry cannot be read" ? 1 : 0));
        if (found == "the check failed")
            _restore.SetFailed();
        var response = await client.GetAsync(HealthEndpoints.ReadyPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, (await ChecksAsync(response))[HealthEndpoints.RestoreCheck]);
    }

    [Fact]
    public async Task Ready_WaitingEventWhileIdle_IsNotLag()
    {
        // The processor stops polling while nobody is signed in and catches up on the next activity.
        var client = await StartAsync(Databases.Migrated);
        await AddOutboxMessageAsync();

        _time.Advance(TimeSpan.FromHours(3));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);
    }

    [Fact]
    public async Task Ready_OldBacklog_IsNotLag_WhileTheProcessorMakesProgress()
    {
        // Events written while nobody was signed in (the seeder's after the nightly reset) are already older than
        // the limit when someone signs in. A processor working through them is not stuck; one that stops is.
        var client = await StartAsync(Databases.Migrated);
        await AddOutboxMessageAsync();

        _time.Advance(TimeSpan.FromHours(3));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);
        _processor.RecordProgress(_time.GetUtcNow().UtcDateTime);   // woke
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);

        // Still draining ten minutes later: each message handled is progress.
        _time.Advance(TimeSpan.FromMinutes(10));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);
        _processor.RecordProgress(_time.GetUtcNow().UtcDateTime);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);

        // Then it stops while users are still active, with the backlog still there.
        _time.Advance(TimeSpan.FromMinutes(4));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);
        _time.Advance(TimeSpan.FromMinutes(2));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);
        var response = await client.GetAsync(HealthEndpoints.ReadyPath);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", (await ChecksAsync(response))[HealthEndpoints.OutboxCheck]);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:05:00")]
    public async Task Ready_OutboxLimitThatIsNotPositive_StopsTheAppStarting(string maxOutboxLag)
    {
        // A zero or negative limit would report every waiting event as lag; refuse it rather than run with it.
        var error = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(
            () => StartAsync(Databases.Migrated, maxOutboxLag: maxOutboxLag));
        Assert.Contains("MaxOutboxLag", error.Message);
    }

    [Fact]
    public async Task Ready_DeadLetteredEvent_IsNotLag()
    {
        var client = await StartAsync(Databases.Migrated);
        await AddOutboxMessageAsync(failedPermanently: true);

        _time.Advance(TimeSpan.FromMinutes(30));
        _activity.RecordActivity(_time.GetUtcNow().UtcDateTime);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HealthEndpoints.ReadyPath)).StatusCode);
    }

    [PostgresFact]
    public async Task Health_KeepsItsContract_WhenReadinessFails()
    {
        // /health checks the databases only: the deploy relies on its body and status.
        var client = await StartAsync(Databases.CreatedWithoutMigrations, revision: "abc123", onPostgres: true);

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Healthy","revision":"abc123"}""", await response.Content.ReadAsStringAsync());
    }

    private enum Databases { None, CreatedWithoutMigrations, Migrated }

    private async Task<HttpClient> StartAsync(
        Databases databases, string? maxOutboxLag = null, string? revision = null, bool onPostgres = false)
    {
        _appConnection.Open();
        _authConnection.Open();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (maxOutboxLag is not null)
            builder.Configuration["Health:Ready:MaxOutboxLag"] = maxOutboxLag;
        if (revision is not null)
            builder.Configuration[HealthEndpoints.RevisionConfigKey] = revision;

        var services = builder.Services;
        services.AddHttpContextAccessor();
        if (onPostgres)
        {
            var app = NewPostgresDatabase("app");
            var auth = NewPostgresDatabase("auth");
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(app)
                .ReplaceService<IMigrationsAssembly, PostgresMigrationsAssembly>(), ServiceLifetime.Transient);
            services.AddDbContext<AuthDbContext>(o => o.UseNpgsql(auth)
                .ReplaceService<IMigrationsAssembly, PostgresMigrationsAssembly>());
        }
        else
        {
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(_appDatabase)
                .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>(), ServiceLifetime.Transient);
            services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_authDatabase)
                .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>());
        }
        services.AddScoped<ITenantProvider, HttpTenantProvider>();
        services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        services.AddSingleton<IApplicationActivityTracker>(_activity);
        services.AddSingleton(_processor);
        services.AddSingleton(_restore);
        services.AddSingleton<TimeProvider>(_time);
        services.AddAuthentication();
        services.AddAuthorization(o => o.FallbackPolicy =
            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        services.AddRecordsHealthChecks();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRecordsHealthChecks();
        await _app.StartAsync();

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var appDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var authDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            if (databases == Databases.Migrated && onPostgres)
            {
                await appDb.Database.MigrateAsync();
                await authDb.Database.MigrateAsync();
            }
            else if (databases == Databases.Migrated)
            {
                // SQLite has no migration set since the 1.6D cutover: the schema comes from the model, as for the
                // host on SQLite (Program.cs), and nothing is ever pending.
                await appDb.Database.EnsureCreatedAsync();
                await authDb.Database.EnsureCreatedAsync();
            }
            else if (databases == Databases.CreatedWithoutMigrations)
            {
                if (!onPostgres)
                    throw new NotSupportedException("Only PostgreSQL has a migration set to leave unapplied.");
                await appDb.Database.EnsureCreatedAsync();
                await authDb.Database.EnsureCreatedAsync();
            }
        }

        return _app.GetTestClient();
    }

    private async Task AddOutboxMessageAsync(bool failedPermanently = false)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var message = new OutboxMessage(new ReadinessTestEvent(Guid.NewGuid(), 1), Guid.NewGuid());
        if (failedPermanently)
            message.MarkFailed("handler threw", maxRetries: 1);
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
    }

    private static async Task<Dictionary<string, string>> ChecksAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("checks").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>A connection string to a PostgreSQL database that does not exist yet; dropped on dispose.</summary>
    private string NewPostgresDatabase(string name)
    {
        var database = $"authority_test_{Guid.NewGuid():N}_{name}";
        _postgresDatabases.Add(database);
        return new NpgsqlConnectionStringBuilder(PostgresTestServer.ConnectionString) { Database = database, Pooling = false }
            .ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _appConnection.Dispose();
        _authConnection.Dispose();
        foreach (var database in _postgresDatabases)
            await PostgresTestServer.DropAsync(database);
    }

    private sealed class MovableTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class NoOpDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}

/// <summary>An event for the outbox rows above. Top level and public: the outbox stores only public event types.</summary>
public sealed record ReadinessTestEvent(Guid AggregateId, long AggregateVersion) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredOnUtc { get; } = DateTime.UtcNow;
}
