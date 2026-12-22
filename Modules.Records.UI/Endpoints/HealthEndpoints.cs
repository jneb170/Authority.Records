using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// The anonymous health endpoints. None of them names a user, a record, a connection or an
/// exception: only statuses, check names and the commit.
/// <list type="bullet">
/// <item><c>GET /health</c>: the contract the deploy workflow, the scheduled demo check and an
/// external uptime monitor rely on. Returns 200 when both databases answer and 503 when either
/// does not. The body names only the overall status and the commit the image was built from
/// (<c>App:Revision</c>, set by the Dockerfile), so the deploy can confirm the new version is the
/// one answering. It runs the database check only, so adding checks for the endpoints below does
/// not change it.</item>
/// <item><c>GET /health/live</c>: the process is up and answering requests. Checks nothing else,
/// so a database outage does not make a container orchestrator restart a healthy process
/// (issue #129).</item>
/// <item><c>GET /health/ready</c>: the process can serve users: both databases answer, neither has
/// migrations waiting, and the outbox is keeping up (issue #129). See
/// <see cref="ReadinessOptions"/>. It is <c>Degraded</c>, which still answers 200, while something a restored backup brought
/// back waits for a person (roadmap 1.20, D29).</item>
/// </list>
/// </summary>
public static class HealthEndpoints
{
    public const string Path = "/health";
    public const string LivePath = "/health/live";
    public const string ReadyPath = "/health/ready";
    public const string RevisionConfigKey = "App:Revision";

    internal const string DatabasesCheck = "databases";
    internal const string MigrationsCheck = "migrations";
    internal const string OutboxCheck = "outbox";
    internal const string RestoreCheck = "restore";
    private const string ReadyTag = "ready";

    public static IServiceCollection AddRecordsHealthChecks(this IServiceCollection services)
    {
        services.AddOptions<ReadinessOptions>()
            .BindConfiguration(ReadinessOptions.SectionName)
            .Validate(o => o.MaxOutboxLag > TimeSpan.Zero, $"{ReadinessOptions.SectionName}:MaxOutboxLag must be a positive time span, such as 00:05:00.")
            .ValidateOnStart();
        services.TryAddSingleton<OutboxProcessorStatus>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(DatabasesCheck, tags: [ReadyTag], timeout: TimeSpan.FromSeconds(10))
            .AddCheck<PendingMigrationsHealthCheck>(MigrationsCheck, tags: [ReadyTag], timeout: TimeSpan.FromSeconds(10))
            .AddCheck<OutboxLagHealthCheck>(OutboxCheck, tags: [ReadyTag], timeout: TimeSpan.FromSeconds(10))
            .AddCheck<RestoreHealthCheck>(RestoreCheck, tags: [ReadyTag]);
        return services;
    }

    public static IEndpointConventionBuilder MapRecordsHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        var revision = endpoints.ServiceProvider.GetRequiredService<IConfiguration>()[RevisionConfigKey];
        if (string.IsNullOrWhiteSpace(revision))
            revision = "unknown";

        endpoints.MapHealthChecks(LivePath, new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = WriteLiveAsync,
        }).AllowAnonymous();

        endpoints.MapHealthChecks(ReadyPath, new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResponseWriter = WriteReadyAsync,
        }).AllowAnonymous();

        return endpoints.MapHealthChecks(Path, new HealthCheckOptions
        {
            Predicate = check => check.Name == DatabasesCheck,
            ResponseWriter = (context, report) => WriteAsync(context, report, revision),
        }).AllowAnonymous();
    }

    internal static Task WriteAsync(HttpContext context, HealthReport report, string revision)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            revision,
        }));
    }

    private static Task WriteLiveAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new { status = report.Status.ToString() }));
    }

    /// <summary>The overall status and each check's status by name; never a description or an exception.</summary>
    private static Task WriteReadyAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => e.Value.Status.ToString()),
        }));
    }
}

/// <summary>
/// App configuration for <c>GET /health/ready</c> (section <c>Health:Ready</c>, so the environment
/// variable is <c>Health__Ready__MaxOutboxLag</c>). Host configuration, not agency configuration:
/// it describes the server, not an agency's practice.
/// </summary>
public sealed class ReadinessOptions
{
    public const string SectionName = "Health:Ready";

    /// <summary>
    /// The oldest domain event the outbox processor may leave unprocessed before the instance
    /// reports not ready. The processor polls every few seconds while users are active, so five
    /// minutes of backlog means it is stuck or failing, not busy.
    /// </summary>
    public TimeSpan MaxOutboxLag { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Both databases answer a query. Uses the same contexts the application does, so a missing
/// or locked database file, or a broken connection string, fails the check.
/// </summary>
public sealed class DatabaseHealthCheck(AppDbContext appDb, AuthDbContext authDb) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Real queries rather than CanConnect: SQLite creates a missing database file on
            // connect, so CanConnect would report an empty or unmigrated database as healthy.
            // The request is anonymous and reads no rows (only whether any exist), so the
            // tenant filter, which needs a signed-in user, is bypassed.
            await appDb.Incidents.IgnoreQueryFilters().AsNoTracking().AnyAsync(cancellationToken);
            await authDb.Roles.AsNoTracking().AnyAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("A database query failed.", ex);
        }
    }
}

/// <summary>
/// Neither database has a migration this build knows of that has not been applied. The PostgreSQL
/// databases are migrated on startup (<c>PostgresDatabaseStartup</c>), so this reports one whose
/// migrations did not run before this version started.
/// </summary>
public sealed class PendingMigrationsHealthCheck(AppDbContext appDb, AuthDbContext authDb) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var pending = (await appDb.Database.GetPendingMigrationsAsync(cancellationToken)).Any()
                          || (await authDb.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
            return pending
                ? HealthCheckResult.Unhealthy("A database has migrations that have not been applied.")
                : HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The applied migrations could not be read.", ex);
        }
    }
}

/// <summary>
/// The outbox processor is working through the outbox: it fails only when a domain event it should
/// still deliver is older than <see cref="ReadinessOptions.MaxOutboxLag"/> <b>and</b> the processor
/// has made no progress (<see cref="OutboxProcessorStatus"/>) for that long, so it is stuck or failing
/// on every pass. A processor busy with a large backlog, such as the demo seeder's ~6,000 events or the
/// events written while it was idle, makes progress with each message and passes. Events that failed for
/// good are dead letters and do not count. The processor deliberately stops polling while nobody is
/// signed in (<see cref="ApplicationMaintenanceOptions.InactivityThreshold"/>), so while the instance is
/// idle the check passes; activity in a Blazor circuit counts as well as requests.
/// </summary>
public sealed class OutboxLagHealthCheck(
    AppDbContext appDb,
    IApplicationActivityTracker activity,
    OutboxProcessorStatus processor,
    IOptions<ApplicationMaintenanceOptions> maintenance,
    IOptions<ReadinessOptions> readiness,
    TimeProvider time) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            if (!activity.HasRecentActivity(maintenance.Value.InactivityThreshold, now))
                return HealthCheckResult.Healthy("The outbox processor is idle.");

            var cutoff = now - readiness.Value.MaxOutboxLag;
            if (processor.LastProgressUtc >= cutoff)
                return HealthCheckResult.Healthy();

            var lagging = await appDb.OutboxMessages
                .AsNoTracking()
                .AnyAsync(m => m.ProcessedOnUtc == null && !m.IsFailedPermanently && m.OccurredOnUtc < cutoff, cancellationToken);
            return lagging
                ? HealthCheckResult.Unhealthy("The outbox processor has made no progress and is behind.")
                : HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The outbox could not be read.", ex);
        }
    }
}

/// <summary>
/// Whether a restored backup left something that somebody has to look at (roadmap 1.20, D29): what the last check after a restore
/// found, asked of nothing now. Never unhealthy: a deploy waits for readiness, and what waits for a person must not undo it.
/// </summary>
public sealed class RestoreHealthCheck(CourtOrderRestoreStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(status.Failed || status.Last is { NeedsAttention: true }
            ? HealthCheckResult.Degraded("The check after a restore did not end, or found something it could not put right.")
            : HealthCheckResult.Healthy());
}
