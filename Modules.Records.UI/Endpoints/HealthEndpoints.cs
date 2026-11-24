using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// <c>GET /health</c>: anonymous readiness check for the deploy workflow, the scheduled demo
/// check and an external uptime monitor. Returns 200 when both databases answer and 503 when
/// either does not. The body names only the overall status and the commit the image was built
/// from (<c>App:Revision</c>, set by the Dockerfile), so the deploy can confirm the new version
/// is the one answering. It never includes exception text or connection details.
/// </summary>
public static class HealthEndpoints
{
    public const string Path = "/health";
    public const string RevisionConfigKey = "App:Revision";

    public static IServiceCollection AddRecordsHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("databases", timeout: TimeSpan.FromSeconds(10));
        return services;
    }

    public static IEndpointConventionBuilder MapRecordsHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        var revision = endpoints.ServiceProvider.GetRequiredService<IConfiguration>()[RevisionConfigKey];
        if (string.IsNullOrWhiteSpace(revision))
            revision = "unknown";

        return endpoints.MapHealthChecks(Path, new HealthCheckOptions
        {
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
