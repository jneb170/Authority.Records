using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.UI.Endpoints;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Health;

/// <summary>
/// <c>GET /health</c> over a test server with the production health check against
/// in-memory SQLite databases. The deploy workflow rolls back when this endpoint does not
/// report the new revision, so its status code and body are a contract.
/// </summary>
public sealed class HealthEndpointTests : IAsyncLifetime
{
    private readonly SqliteConnection _appConnection = new("DataSource=:memory:");
    private readonly SqliteConnection _authConnection = new("DataSource=:memory:");
    private WebApplication? _app;

    [Fact]
    public async Task BothDatabasesReady_Returns200WithRevision()
    {
        var client = await StartAsync(createAppDb: true, createAuthDb: true, revision: "abc123");

        var response = await client.GetAsync(HealthEndpoints.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Healthy","revision":"abc123"}""", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task RevisionNotConfigured_ReportsUnknown()
    {
        var client = await StartAsync(createAppDb: true, createAuthDb: true, revision: null);

        var body = await client.GetStringAsync(HealthEndpoints.Path);

        Assert.Equal("unknown", JsonDocument.Parse(body).RootElement.GetProperty("revision").GetString());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task EmptyDatabase_Returns503WithoutDetails(bool createAppDb, bool createAuthDb)
    {
        var client = await StartAsync(createAppDb, createAuthDb, revision: "abc123");

        var response = await client.GetAsync(HealthEndpoints.Path);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("""{"status":"Unhealthy","revision":"abc123"}""", body);
    }

    private async Task<HttpClient> StartAsync(bool createAppDb, bool createAuthDb, string? revision)
    {
        _appConnection.Open();
        _authConnection.Open();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (revision is not null)
            builder.Configuration[HealthEndpoints.RevisionConfigKey] = revision;

        var services = builder.Services;
        services.AddHttpContextAccessor();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_appConnection), ServiceLifetime.Transient);
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_authConnection));
        services.AddScoped<ITenantProvider, HttpTenantProvider>();
        services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        // The app requires a signed-in user everywhere unless an endpoint opts out, so this
        // proves /health is reachable anonymously.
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
            if (createAppDb)
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
            if (createAuthDb)
                await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreatedAsync();
        }

        return _app.GetTestClient();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _appConnection.Dispose();
        _authConnection.Dispose();
    }

    private sealed class NoOpDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
