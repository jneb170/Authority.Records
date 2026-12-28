using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces;

/// <summary>
/// Keeps the choices made on the release before PR 22 (roadmap 1G.0, automatic acceptance, A27). That release knows one checkbox on a
/// connection, "Accept incoming data automatically"; this one keeps a rule per kind of data and keeps the checkbox's column true only while
/// both of its kinds are on and nothing is stopped. After a rollback, somebody may clear or tick the checkbox on the older release, which
/// writes the column and knows no rules. At each start, after the migrations, this step finds what only that release could have written:
/// <list type="bullet">
/// <item>both rules on, not stopped, the column false: the checkbox was cleared there. Both rules are set to "a person decides", by
/// nobody, and the connection's history says why.</item>
/// <item>the column true while the two rules are not both on, or while acceptance is stopped: it was ticked there. Accepting more takes a
/// person on this release, so the column goes back to false, the rules and the stop stay, and the history says that the tick was not
/// carried over.</item>
/// </list>
/// It writes nothing where the column and the rules agree, so a second start does nothing. Each connection is its own save, in system
/// mode, in its agency's jurisdiction; one that fails is logged and the rest go on, and the engine itself accepts nothing meanwhile for a
/// connection whose checkbox was cleared (<c>EngineAnswer.RuleAsync</c>).
/// <para>
/// Taken out by PR 25, a deploy before PR 26 stops writing the column: left in, it would read that unwritten column after a rollback and
/// turn off what people turned on.
/// </para>
/// </summary>
public static class AcceptanceCarryOver
{
    /// <summary>Runs the step. Returns how many connections it changed.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, TimeProvider? time = null, CancellationToken cancellationToken = default)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        using var system = SystemAccess.Begin();
        List<Candidate> candidates;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var on = nameof(InterfaceAcceptancePosition.On);
            var rules = db.InterfaceConnectionAcceptances.IgnoreQueryFilters();
            // Every connection the two could disagree on: the column says yes, or a rule says on. Few, and most agree.
            candidates = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(c => !c.IsDeleted && c.Status != InterfaceConnectionStatus.Retired
                            && (c.AcceptsAutomatically || rules.Any(r => r.ConnectionId == c.Id && r.Position == on)))
                .Select(c => new Candidate(c.Id, c.JurisdictionId, c.AgencyId))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The choices made for automatic acceptance on the release before could not be read. Continuing startup; the next start tries again.");
            return 0;
        }

        var changed = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                if (await CarryAsync(services, candidate, now, cancellationToken))
                    changed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex,
                    "A choice made for automatic acceptance on the release before could not be kept for connection {ConnectionId}. Continuing startup; the next start tries again.",
                    candidate.ConnectionId);
            }
        }
        if (changed > 0)
            logger.LogWarning(
                "Connections whose choice for automatic acceptance was changed on the release before (roadmap 1G.0 PR 22): {Count}. Each one's history says what was done.",
                changed);
        return changed;
    }

    private static async Task<bool> CarryAsync(IServiceProvider services, Candidate candidate, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(candidate.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // The step works in no agency, so each read names the connection's.
        var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(c => c.Id == candidate.ConnectionId && c.AgencyId == candidate.AgencyId, cancellationToken);
        if (connection is null)
            return false;
        var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == candidate.AgencyId).ToListAsync(cancellationToken);
        if (!connection.TakeOlderReleasesOff(rules, nowUtc) && !connection.RefuseOlderReleasesTick(rules, nowUtc))
            return false;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private sealed record Candidate(Guid ConnectionId, Guid JurisdictionId, Guid AgencyId);
}
