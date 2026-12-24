using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Plays the dispatch system on the other side of each Northline CAD connection (roadmap 1G.0 PR 10; the connector is
/// <see cref="NorthlineCadConnector"/>). It calls the systems routes with the connection's key, as a real one would (PR 11,
/// <see cref="NorthlineCadLine"/>), and stops there: the inbound worker reads, maps and applies its messages like any other.
/// Registered only where the demo is on.
/// <list type="bullet">
/// <item>It sends nothing to a connection whose key it does not hold (<see cref="NorthlineCadKeys"/>): one with no key for its mode,
/// or whose key was revoked, until a new one is made.</item>
/// <item>A connection just turned on is sent <see cref="DemoDispatchCalls.Opening"/>: most of a day's calls, five needing a report.</item>
/// <item>When fewer than <see cref="TopUpBelow"/> of what it sent still wait for a person, it sends calls that need a report until
/// <see cref="KeptWaiting"/> do: visitors share one agency, all day or longer between two resets.</item>
/// <item>A connection in test is sent <see cref="DemoDispatchCalls.Trial"/> while it holds no test message, so again after the
/// week test messages are kept.</item>
/// <item>One in set-up, paused or retired is sent nothing, and so is every one of an agency whose interfaces module is off.</item>
/// </list>
/// </summary>
/// <remarks>
/// The newest messages count as waiting while they are held, for <see cref="HeldCounts"/>: a matching somebody broke is sent five calls
/// an hour and no more, and once it is mended the calls come again by themselves. Older held ones do not count, so the queue is never
/// left empty for good. So do the calls whose draft report was started by itself (D17, off in the demo until an administrator chooses it),
/// which leave nothing waiting. A matching that makes every call "no report needed" would be sent calls for ever, so
/// <see cref="MostInADay"/> bounds each connection.
/// </remarks>
public sealed class NorthlineCadSimulator(
    IServiceScopeFactory scopes, NorthlineCadKeys keys, NorthlineCadLine line, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<NorthlineCadSimulator> logger) : BackgroundService
{
    internal const int TopUpBelow = 3, KeptWaiting = 5, MostInADay = 200;

    /// <summary>The number the agency's first simulated call takes; each one after it takes the next.</summary>
    internal const int FirstNumber = 104_401;

    /// <summary>How long a held message, or a draft started by itself, keeps others from being sent.</summary>
    internal static readonly TimeSpan HeldCounts = TimeSpan.FromHours(1);

    /// <summary>How often it looks at its connections.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await StartedAsync(stoppingToken); // after the migrations and the seeder
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: what was sent is stored, and the next start goes on from it.
        }
    }

    /// <summary>One look at every Northline connection of the installation. Returns how many messages it sent.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        // What to send is decided by looking at what the agency has answered, as nobody of the agency; every message goes in by the
        // front door, with a key.
        using var system = SystemAccess.Begin();
        List<InterfaceConnection> connections;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            connections = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectorKey == NorthlineCadConnector.ConnectorKey
                            && (c.Status == InterfaceConnectionStatus.Live || c.Status == InterfaceConnectionStatus.Test))
                .OrderBy(c => c.Id)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The simulated dispatch system could not list its connections. It looks again in {Interval}.", Interval);
            return 0;
        }

        // By the token and not by the kind of exception, here and above: an answer that takes too long ends as a cancelled call too, and
        // must not end the simulator for good.
        var sent = 0;
        foreach (var connection in connections)
        {
            try
            {
                sent += await SendAsync(connection, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The simulated dispatch system could not send to connection {ConnectionId}. It looks again in {Interval}.",
                    connection.Id, Interval);
            }
        }
        return sent;
    }

    private async Task<int> SendAsync(InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var mode = connection.Status == InterfaceConnectionStatus.Test ? InterfaceKeyMode.Test : InterfaceKeyMode.Live;
        if (keys.For(connection.Id, mode) is not { } key)
            return 0;
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (!sp.GetRequiredService<IAgencyModules>().IsEnabled(connection.AgencyId, ModuleCatalog.Interfaces))
            return 0; // Switched off, no connection moves anything (ModuleCatalog).
        sp.GetRequiredService<ITenantProvider>().SetJurisdictionId(connection.JurisdictionId);
        var db = sp.GetRequiredService<AppDbContext>();
        var test = connection.Status == InterfaceConnectionStatus.Test;
        var messages = db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.ConnectionId == connection.Id && m.TestMode == test);

        IReadOnlyList<DemoDispatchCalls.Call> calls;
        var next = await NextNumberAsync(db, connection, test, cancellationToken);
        if (!await messages.AnyAsync(cancellationToken))
            calls = test ? DemoDispatchCalls.Trial : DemoDispatchCalls.Opening;
        else if (test)
            return 0;
        else
            calls = await TopUpAsync(db, connection, messages, next, cancellationToken);

        var now = time.GetUtcNow();
        var zone = sp.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(connection.AgencyId);
        var sent = 0;
        foreach (var call in calls)
        {
            // The opening calls over the hours before, a top-up's over the last ones: each is cleared by now, the last a minute ago.
            var received = now.AddMinutes(-DemoDispatchCalls.MinutesLong - 1 - ((calls.Count - 1 - sent) * 47));
            var number = (test ? "T" : "N") + (next + sent).ToString(CultureInfo.InvariantCulture);
            // One after the other, so they are worked through in the order they were sent.
            var answer = await line.SendAsync(key, InterfaceMessageTypes.CallForService.Key, SourceIdOf(next + sent),
                DemoDispatchCalls.Message(call, number, TimeZoneInfo.ConvertTime(received, zone)), cancellationToken);
            if (answer is not (HttpStatusCode.Accepted or HttpStatusCode.OK))
            {
                // As a real one would: a key refused is not tried again, and anything else is, at the next look.
                if (answer == HttpStatusCode.Unauthorized)
                    keys.Forget(connection.Id, mode, key);
                logger.LogInformation("The simulated dispatch system stopped sending to connection {ConnectionId}: it was answered {Status}.",
                    connection.Id, answer);
                break;
            }
            sent++;
        }
        if (sent > 0)
            logger.LogInformation("The simulated dispatch system sent {Count} calls to connection {ConnectionId}.", sent, connection.Id);
        return sent;
    }

    /// <summary>The calls to send a connection that has had its opening ones: none while enough wait, or while some are still being worked through.</summary>
    private async Task<IReadOnlyList<DemoDispatchCalls.Call>> TopUpAsync(
        AppDbContext db, InterfaceConnection connection, IQueryable<InterfaceMessage> messages, int next, CancellationToken cancellationToken)
    {
        if (await messages.AnyAsync(m => m.Outcome == InterfaceMessageOutcome.Waiting, cancellationToken))
            return [];
        var now = time.GetUtcNow().UtcDateTime;
        var (since, lately) = (now.AddDays(-1), now - HeldCounts);
        var today = await messages.CountAsync(m => m.ReceivedUtc >= since, cancellationToken);
        var held = (await messages.Where(m => m.ReceivedUtc >= lately).OrderByDescending(m => m.ReceivedUtc).ThenByDescending(m => m.SourceMessageId).Take(KeptWaiting)
            .Select(m => m.Outcome).ToListAsync(cancellationToken)).Count(o => o is InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed);
        var drafted = await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .CountAsync(s => s.ConnectionId == connection.Id && s.DraftedForUserId != null && s.AnsweredUtc >= lately, cancellationToken);
        var waiting = held + drafted + await WaitingAsync(db, connection, cancellationToken);
        if (waiting >= TopUpBelow)
            return [];
        var pool = DemoDispatchCalls.ForReport;
        return Enumerable.Range(next, Math.Clamp(MostInADay - today, 0, KeptWaiting - waiting)).Select(n => pool[n % pool.Count]).ToList();
    }

    /// <summary>
    /// How many of the connection's suggestions of a new report still wait for an answer, as the review queue counts them: one whose
    /// call has a report that stands is settled.
    /// </summary>
    private static Task<int> WaitingAsync(AppDbContext db, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var links = db.CallIncidentLinks.IgnoreQueryFilters([QueryFilterNames.Agency]);
        var reports = db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(i => i.Status != RecordStatus.Voided);
        return db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.ConnectionId == connection.Id && s.Kind == InterfaceSuggestionKind.NewReport
                        && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted)
                        && !links.Any(l => l.CallId == s.CallId && reports.Any(i => i.Id == l.IncidentId)))
            .CountAsync(cancellationToken);
    }

    /// <summary>
    /// The number after the last one the agency's Northline connections were sent: one run of numbers for the agency, as one dispatch
    /// center gives, so two connections never bring two calls of one number. Test calls have a run of their own.
    /// </summary>
    private static async Task<int> NextNumberAsync(AppDbContext db, InterfaceConnection connection, bool test, CancellationToken cancellationToken)
    {
        var theirs = db.InterfaceConnections.IgnoreQueryFilters()
            .Where(c => c.AgencyId == connection.AgencyId && c.ConnectorKey == NorthlineCadConnector.ConnectorKey).Select(c => c.Id);
        // Zero-padded: the largest text is the largest number. One that somebody with a key made up is passed over.
        var last = await db.InterfaceMessages.IgnoreQueryFilters()
            .Where(m => theirs.Contains(m.ConnectionId) && m.TestMode == test && m.SourceMessageId!.Length == SourceIdDigits)
            .OrderByDescending(m => m.SourceMessageId).Select(m => m.SourceMessageId!).Take(100).ToListAsync(cancellationToken);
        foreach (var id in last)
            if (int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                return number + 1;
        return FirstNumber;
    }

    /// <summary>Northline's own id of a message: its call's number in nine digits.</summary>
    private static string SourceIdOf(int number) => number.ToString($"D{SourceIdDigits}", CultureInfo.InvariantCulture);

    private const int SourceIdDigits = 9;

    private async Task StartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        await started.Task;
    }
}
