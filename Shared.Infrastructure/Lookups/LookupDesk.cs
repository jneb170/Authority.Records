using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Lookups;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Lookups;

/// <summary>
/// Carries each lookup from the hand-over on (roadmap 1G.1, D17, D25): gives the ask to the connector, once, hears what comes for as long as anything may, and keeps in the log
/// how the lookup and each of its sources ended. The one place that calls <see cref="IInterfaceAsker.AskAsync"/>, and only <c>RunLookupHandler</c> has it do so (D5): it has no
/// queue, it reads no ask from the database, and it asks nothing again.
/// </summary>
/// <remarks>
/// It goes on listening after the answers are let go of, so that what comes then is noted by its time (D35) and discarded unread. Nothing of an ask or an answer reaches a log line:
/// an error is named by its type and the lookup's id, never by its message, which may quote what was asked.
/// </remarks>
public sealed class LookupDesk(IServiceScopeFactory scopes, TimeProvider clock, ILogger<LookupDesk> logger) : ILookupDesk, IDisposable
{
    /// <summary>How long a connector that was told to stop has to do so.</summary>
    private static readonly TimeSpan LastWord = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Guid, Task> _carrying = new();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether the connector may still say something of it.</summary>
    public bool IsCarrying(Guid lookupId) => _carrying.TryGetValue(lookupId, out var task) && !task.IsCompleted;

    /// <summary>Completes when the lookup is no longer carried: for the tests, and for nothing that a person waits on.</summary>
    internal Task CarriedAsync(Guid lookupId) => _carrying.GetValueOrDefault(lookupId, Task.CompletedTask);

    public void Carry(HeldLookup lookup, LookupAsk ask, IInterfaceAsker asker, InterfaceSendContext context)
    {
        // Not in the request's own flow: its user, its agency and its audit scope end with it, and none of them is this work's.
        using (ExecutionContext.SuppressFlow())
        {
            _carrying[lookup.Id] = Task.Run(async () =>
            {
                try
                {
                    await CarryAsync(lookup, ask, asker, context);
                }
                finally
                {
                    _carrying.TryRemove(lookup.Id, out _);
                }
            });
        }
    }

    private async Task CarryAsync(HeldLookup lookup, LookupAsk ask, IInterfaceAsker asker, InterfaceSendContext context)
    {
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        IAsyncEnumerator<LookupPart>? parts = null;
        Task<bool>? next = null;
        try
        {
            parts = asker.AskAsync(ask, context, listening.Token).GetAsyncEnumerator(listening.Token);
            while (true)
            {
                next ??= parts.MoveNextAsync().AsTask();
                if (!await ComesBeforeAsync(next, lookup.NextClock, listening.Token))
                {
                    lookup.Tick(Now);
                    await KeepAsync(lookup);
                    if (Now >= lookup.AskedAtUtc + LookupClocks.Listening)
                        break;
                    continue;
                }
                if (!await next)
                {
                    next = null;
                    break;
                }
                var part = parts.Current;
                next = null;
                lookup.Hear(part, Now);
                await KeepAsync(lookup);
                if (part is LookupRefusedByState && !lookup.Waiting)
                    break;
            }
        }
        catch (Exception exception)
        {
            if (!_stopping.IsCancellationRequested)
                logger.LogError("The connector of lookup {LookupId} broke off ({ErrorType}). What had not answered is marked as failed.", lookup.Id, exception.GetType().Name);
        }
        finally
        {
            await StopListeningAsync(listening, parts, next, lookup.Id);
        }
        // On the way down the row is left as it stands: the next start ends it, with what is known then (D28).
        if (_stopping.IsCancellationRequested)
            return;
        lookup.NothingMoreComes(Now);
        await KeepAsync(lookup);
    }

    /// <summary>True when the connector's next word is here before <paramref name="untilUtc"/>.</summary>
    private async Task<bool> ComesBeforeAsync(Task<bool> next, DateTime? untilUtc, CancellationToken stopping)
    {
        if (next.IsCompleted)
            return true;
        var left = (untilUtc ?? DateTime.MaxValue) - Now;
        if (left <= TimeSpan.Zero)
            return false;
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var first = await Task.WhenAny(next, Task.Delay(left, clock, enough.Token));
        await enough.CancelAsync();
        stopping.ThrowIfCancellationRequested();
        return first == next;
    }

    /// <summary>Tells the connector to stop and lets go of it. One that does not stop in time is left behind; it was asked once and hears nothing more from us.</summary>
    private async Task StopListeningAsync(CancellationTokenSource listening, IAsyncEnumerator<LookupPart>? parts, Task<bool>? next, Guid lookupId)
    {
        try
        {
            await listening.CancelAsync();
            // As a task without a result: only such a one can be waited for without its error, and with one this would throw before the connector is let go of.
            if (next is not null)
                await ((Task)next).WaitAsync(LastWord).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            // An enumerator that is still working cannot be disposed.
            if (parts is not null && next is null or { IsCompleted: true })
                await parts.DisposeAsync().AsTask().WaitAsync(LastWord);
            else if (parts is not null)
                logger.LogWarning("The connector of lookup {LookupId} did not stop when it was told to.", lookupId);
        }
        catch (Exception exception)
        {
            logger.LogWarning("The connector of lookup {LookupId} did not end well ({ErrorType}).", lookupId, exception.GetType().Name);
        }
    }

    /// <summary>
    /// Writes to the log what is known of the lookup and is not there yet: how it ended and how each source did, in words that are the same for a record and for "no record"
    /// (D11). False when it could not be saved: the sweep tries again, and the lookup stays in memory until it is.
    /// </summary>
    public async Task<bool> KeepAsync(HeldLookup lookup)
    {
        await lookup.Keeping.WaitAsync(CancellationToken.None);
        try
        {
            if (!lookup.Unkept)
                return true;
            var facts = lookup.Facts();
            using var scope = ScopeOf(scopes, lookup.JurisdictionId);
            using var system = SystemAccess.Begin();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.Lookups.IgnoreQueryFilters().Include(l => l.Sources)
                .SingleOrDefaultAsync(l => l.Id == lookup.Id && l.JurisdictionId == lookup.JurisdictionId && l.AgencyId == lookup.Owner.AgencyId);
            if (row is not null)
            {
                Write(row, facts);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            lookup.Kept(facts.Revision);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError("How lookup {LookupId} stands could not be saved to its log ({ErrorType}). It is tried again.", lookup.Id,
                (exception.InnerException ?? exception).GetType().Name);
            return false;
        }
        finally
        {
            lookup.Keeping.Release();
        }
    }

    private static void Write(Lookup row, LookupFacts facts)
    {
        foreach (var source in facts.Sources)
        {
            var line = row.Source(source.Key, source.Name);
            var at = source.EndedAtUtc ?? facts.EndedAtUtc ?? row.AskedAtUtc;
            switch (source.State)
            {
                case LookupSourceState.Answered:
                    line.Answered(at);
                    break;
                case LookupSourceState.NoAnswer:
                    line.SilentAt(at);
                    break;
                case LookupSourceState.Failed:
                    line.FailedAt(at);
                    break;
                case LookupSourceState.NotAsked:
                    line.NotAskedAt(at);
                    break;
            }
            if (source.ArrivedAfterUtc is { } arrived)
                line.ArrivedAfter(arrived);
        }
        // Under way again after "we do not know whether it was taken": its row keeps that until it ends.
        if (facts.Outcome != LookupOutcome.Asked)
            row.End(facts.Outcome, facts.EndedAtUtc ?? row.AskedAtUtc);
    }

    /// <summary>Work for the system in one agency's jurisdiction, as the engine's workers open theirs.</summary>
    internal static IServiceScope ScopeOf(IServiceScopeFactory scopes, Guid jurisdictionId)
    {
        var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        return scope;
    }

    /// <summary>The host stops: nothing more is heard. The rows are ended by the next start.</summary>
    public async Task StopAsync()
    {
        if (!_stopping.IsCancellationRequested)
            await _stopping.CancelAsync();
        await Task.WhenAll(_carrying.Values).WaitAsync(LastWord + LastWord).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>With the host's services, after <see cref="StopAsync"/>. What was still on its way is told to stop; the source of that word outlives it.</summary>
    public void Dispose() => _stopping.Cancel();
}
