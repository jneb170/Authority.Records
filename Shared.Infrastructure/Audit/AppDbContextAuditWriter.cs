using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// Writes an access row through a context of its own (roadmap 1.4), from <see cref="IApplicationDbContextFactory"/>,
/// which this host maps to <see cref="OwnedAppDbContextFactory"/>: created for the write, disposed after it, and not the
/// request's, so it never saves a failed command's unsaved changes, and not tracked by the container, so a long-lived
/// Blazor circuit does not pile up contexts. A busy database is retried once before the write is reported failed.
/// </summary>
/// <remarks>
/// Each attempt is bounded by its command timeout, not only by the caller's token: Microsoft.Data.Sqlite runs an async
/// command synchronously and checks the token only before it starts, and waits on a locked database for the command
/// timeout (30 s by default). Two attempts of <see cref="AttemptTimeout"/> and the delay between them fit inside
/// <c>AuditBehavior.WriteTimeout</c>, so a long write elsewhere (a read-model rebuild) refuses a read after about four
/// seconds, not thirty, and the retry still runs.
/// </remarks>
internal sealed class AppDbContextAuditWriter(
    IApplicationDbContextFactory contexts,
    AuditDisplayNameCache names,
    IServiceScopeFactory scopes) : IAuditWriter
{
    /// <summary>How long one attempt waits for a locked database.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(200);

    public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        if (!names.TryGetCached(entry.UserId, out var displayName))
        {
            // A scope of its own: the request's (a Blazor circuit's) AuthDbContext is scoped, and two audited reads
            // running at once (a page loading its parts with Task.WhenAll) must not share it. Only on a cache miss, so
            // a read whose actor's name is cached builds no Identity services.
            await using var scope = scopes.CreateAsyncScope();
            displayName = await names.GetAsync(entry.UserId, scope.ServiceProvider.GetService<IUserLookupService>(), cancellationToken);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var lease = contexts.Create();
                BoundOnSqlite(lease.Context);
                lease.Context.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(entry, displayName));
                await lease.Context.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (attempt == 1 && IsBusy(exception) && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(BusyRetryDelay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// On SQLite, every wait of the attempt: its commands' (the insert) and its connection's (the <c>BEGIN</c> of the
    /// transaction a row with several subjects is saved in). SQL Server honours the token, so it keeps its own timeouts.
    /// </summary>
    private static void BoundOnSqlite(IApplicationDbContext db)
    {
        if (db is not DbContext context || context.Database.GetDbConnection() is not SqliteConnection connection)
            return;

        context.Database.SetCommandTimeout(AttemptTimeout);
        connection.DefaultTimeout = (int)AttemptTimeout.TotalSeconds;
    }

    /// <summary>SQLite's "database is locked" or "busy", or a SQL Server deadlock: worth one more try.</summary>
    private static bool IsBusy(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqliteException { SqliteErrorCode: 5 or 6 })
                return true;
            if (e is Microsoft.Data.SqlClient.SqlException { Number: 1205 })
                return true;
        }
        return false;
    }
}
