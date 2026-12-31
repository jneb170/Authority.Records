using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Lookups;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Lookups;

/// <summary>
/// Keeps the held lookups and their log honest (roadmap 1G.1, D12, D28). Each pass lets go of answers whose time is up or whose person may no longer read them, writes to the log
/// what could not be written before, and ends the rows that nothing carries any more: those a stop of the host caught, and those whose second save failed. Each of the holds is let
/// go of where the change is made as well (<see cref="SessionStore"/>, the operator's end); this is what catches the rest, a role taken away among them. When the host stops, all go.
/// </summary>
/// <remarks>It asks the state system nothing: it has no way to (D5). Register it, as the workers of the engine, in the one host.</remarks>
public sealed class LookupSweeper(
    IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, LookupHold hold, LookupDesk desk, ISessionStore sessions, TimeProvider clock, ILogger<LookupSweeper> logger)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>How long a row may stand between its two saves: longer than any request lives.</summary>
    internal static readonly TimeSpan BetweenSaves = TimeSpan.FromMinutes(2);

    private const int RowsAtOnce = 200;

    /// <summary>When this host began: a row asked before it was another run's, and nothing here carries it.</summary>
    internal DateTime StartedAtUtc { get; set; }

    private bool _readUnknown;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Before the host takes its first request.</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        StartedAtUtc = Now;
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The migrations and the first data come first.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Every, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: StopAsync lets go of what is held.
        }
    }

    /// <summary>The host stops (D12): nothing more is heard, and every answer goes.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        hold.DropAll();
        await base.StopAsync(cancellationToken);
        await desk.StopAsync();
        hold.DropAll();
    }

    /// <summary>One pass. What fails is tried again at the next.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        foreach (var held in hold.All)
        {
            try
            {
                held.Tick(Now);
                if (!held.Dropped && !await MayStillReadAsync(held.Owner, cancellationToken))
                    held.Drop();
                // Forgotten only once nothing more can come and the log says all there is.
                if (await desk.KeepAsync(held) && held.Dropped && !held.Waiting && !desk.IsCarrying(held.Id))
                    hold.Forget(held);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("The hold of lookup {LookupId} could not be checked ({ErrorType}). It is tried again.", held.Id, exception.GetType().Name);
            }
        }
        try
        {
            await EndLeftRowsAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("The lookups that a stop left under way could not be ended ({ErrorType}). It is tried again.", (exception.InnerException ?? exception).GetType().Name);
        }
    }

    /// <summary>
    /// Whether the session is open and works in the agency it asked in, and the person still holds <c>lookup.run</c> and an operator record there. A locked session keeps its
    /// answers: it is refused every read until it is unlocked. A failure to tell is an error, not a no: the hold's own end is never far.
    /// </summary>
    private async Task<bool> MayStillReadAsync(LookupOwner owner, CancellationToken cancellationToken)
    {
        if (await sessions.FindAsync(owner.SessionId, cancellationToken) is not { Ended: false } session || ActiveAgency.Resolve(session) != owner.AgencyId)
            return false;
        using var scope = scopes.CreateScope();
        using var system = SystemAccess.Begin();
        var services = scope.ServiceProvider;
        var held = services.GetRequiredService<IUserAgencyRoles>().RolesOf(owner.AgencyId, owner.UserId);
        return services.GetRequiredService<IAgencyRolePermissions>().IsGrantedToUser(owner.AgencyId, owner.AgencyId, owner.UserId, Permissions.LookupRun, held.Contains)
            && await services.GetRequiredService<AppDbContext>().LookupOperators.IgnoreQueryFilters()
                .AnyAsync(o => o.AgencyId == owner.AgencyId && o.UserId == owner.UserId && o.EndedAtUtc == null, cancellationToken);
    }

    /// <summary>
    /// Ends the rows that say "under way" and that nothing here carries (D28). One the last run left was not sent if it was never handed over, and may have been searched for if it
    /// was: its answers were not shown. One of this run is a lookup whose second save failed, so nothing was sent (D17).
    /// </summary>
    private async Task EndLeftRowsAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        using var system = SystemAccess.Begin();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = Now;
        var (started, before) = (StartedAtUtc, now - BetweenSaves);
        var all = db.Lookups.IgnoreQueryFilters().Include(l => l.Sources);
        var rows = await all.Where(l => l.Outcome == LookupOutcome.Asked && (l.AskedAtUtc < started || l.AskedAtUtc < before))
            .OrderBy(l => l.AskedAtUtc).Take(RowsAtOnce).ToListAsync(cancellationToken);
        // Those the last run did not know to have been taken say so already; their sources were still waited for. They are read once.
        if (!_readUnknown)
            rows.AddRange(await all.Where(l => l.Outcome == LookupOutcome.NotKnownTaken && l.AskedAtUtc < started && l.Sources.Any(s => s.State == LookupSourceState.Waiting))
                .ToListAsync(cancellationToken));
        foreach (var row in rows.Where(r => hold.Find(r.Id) is null))
        {
            row.End(row.AskedAtUtc >= started ? LookupOutcome.NotLogged : row.HandedOverAtUtc is null ? LookupOutcome.RestartedNotSent : LookupOutcome.RestartedNotShown, now);
            foreach (var source in row.Sources)
                source.SilentAt(now);
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(row.JurisdictionId);
            await db.SaveChangesAsync(cancellationToken);
        }
        _readUnknown = true;
    }
}
