using System.Linq.Expressions;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces;

/// <summary>Settings for <see cref="OutboundDeliveryWorker"/>, section <c>Interfaces:OutboundWorker</c>.</summary>
public sealed class OutboundDeliveryWorkerOptions
{
    public const string SectionName = "Interfaces:OutboundWorker";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for records that are due.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a record must have been left alone before it is looked at (D22): ten quick edits are one message.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a record that keeps changing is waited for; then it is looked at however busy it is.</summary>
    public TimeSpan LongestQuietWait { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a try may hold its claim before another worker takes the record as abandoned (it counts as a try). Longer than <see cref="SendTimeout"/>.</summary>
    public TimeSpan ClaimTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the other system has to answer.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many records of one connection one pass takes, the longest due first.</summary>
    public int BatchSize { get; init; } = 20;

    /// <summary>How many of a connection's records go at once (D22). Never two messages of one record.</summary>
    public int RecordsAtOnce { get; init; } = 2;

    /// <summary>How many connections are served at once, so a slow one does not hold up the others.</summary>
    public int ConnectionsAtOnce { get; init; } = 4;
}

/// <summary>
/// The delivery worker (roadmap 1G.0 PR 12b, D21, D22, D27, "Outbound, step by step"): takes each record that is due on a live connection and
/// quiet, looks at it as it stands, and sends it, holds it back with a line in the ledger, or finds nothing to do. In system
/// mode pinned to the connection's agency, one scope per record. Register it in one host only (the UI host); two that ran at once would
/// not send twice, because the send state's row version decides who tries.
/// </summary>
/// <remarks>
/// <para>
/// A try: claim the send state; find the live rule; ask <see cref="InterfaceOutbound.PrepareAsync"/>, the one way from a record to a message,
/// which decides on the record as it is now; compare a keyed digest of the message with the last one that arrived, and with one the other
/// system refused; save the ledger's line, the audit row, the message's id and what it says, encrypted; hand it over; save the answer. The save before the hand-over is why nothing
/// leaves that the ledger does not tell of: a server that stops between the two leaves a line that says "not confirmed", and the next try
/// sends the same message under the same id, which the other side keeps once.
/// </para>
/// <para>
/// A failure of the other system, or a refusal of us, is tried again with growing waits until the agency's number of tries
/// (<see cref="InterfaceSettings.SendTries"/>) is used up; the connection's other records then wait for the next pass. A refusal of the record is not
/// tried again until the record changes. After three failures in a row, or one refusal of us, all of the connection's records wait
/// (<see cref="InterfaceConnectionHealth"/>), and one goes out per wait, the one tried least first, so that a long outage does not use up the tries of one record.
/// The rest follow as soon as it is answered.
/// </para>
/// <para>
/// It sends nothing for a connection that is paused, in test or retired, whose connector is not offered in the agency's state (D6) or reaches a
/// real system while real traffic is off (D5), that lacks an approved address or a signing secret its connector needs (PR 13), or whose agency is inactive or has the
/// module off: what is due waits. Nor for any connection until
/// the check for records that a restored backup brought back has ended well (1.20, D29): such a record looks like any other. No content, no name and no
/// record number reaches a log line, and an error met while a message is open is logged by its type alone. The worker writes no record (D24):
/// the pass runs inside <see cref="InterfaceEngineWork"/>.
/// </para>
/// </remarks>
public sealed class OutboundDeliveryWorker(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    IOptions<OutboundDeliveryWorkerOptions> options,
    IOptionsMonitor<InterfaceHostOptions> host,
    CourtOrderRestoreStatus restored,
    InterfaceDeliveryWatch watch,
    TimeProvider time,
    ILogger<OutboundDeliveryWorker> logger) : BackgroundService
{
    /// <summary>A try's reason when anything on our side failed.</summary>
    public const string OurErrorReason = "An error on our side ended the try, logged by its kind and this record's send state.";

    /// <summary>A try's reason when the other system did not answer in time. It may have the message.</summary>
    public const string TimedOutReason = "The other system did not answer in time.";

    /// <summary>The reason of a record whose message the other system left for a later one that is not known here (<see cref="InterfaceSendState.KeptALaterOne"/>).</summary>
    public const string KeptALaterOneReason =
        "The other system has a later message about this record than we know of, as after a restored backup, and kept that one. Compare the two, then send it again: it goes as the latest.";

    /// <summary>How often a save of an answer is tried again when the record was raised again at the same moment.</summary>
    private const int SaveTries = 10;

    /// <summary>What a save has once the host is stopping: the answer of a message that left must not be lost with it.</summary>
    private static readonly TimeSpan LastSave = TimeSpan.FromSeconds(5);

    private readonly OutboundDeliveryWorkerOptions _options = options.Value;

    private bool _waitsForRestoreCheck;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Notes the start before the host takes its first request: until the alert's minutes after it nothing is told as late (<see cref="InterfaceDeliveryWatch"/>).</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (_options.Enabled)
            watch.Started(Now);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // A full batch says more may be waiting (a rule's first day, an outage that ended): go on at once.
                if (await RunOnceAsync(stoppingToken) < _options.BatchSize)
                    await Task.Delay(_options.PollInterval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: a try under way gave its claim back, or its claim runs out and counts as a try.
        }
    }

    /// <summary>Looks at the records that are due and quiet now, at most a batch of each connection. Returns how many looks ended.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (!MayTrustTheRecords())
        {
            watch.AllHeldUp(Now);
            return 0;
        }
        watch.NoLongerAllHeldUp();
        List<Served> connections;
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ready = db.InterfaceSendStates.IgnoreQueryFilters().Where(Ready(Now));
            connections = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.Status == InterfaceConnectionStatus.Live && ready.Any(s => s.ConnectionId == c.Id))
                .OrderBy(c => c.Id)
                .Select(c => new Served(c.Id, c.JurisdictionId, c.AgencyId, c.ConnectorKey))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The outbound interface worker could not list what is due. It will try again at the next interval.");
            return 0;
        }

        var ended = 0;
        await Parallel.ForEachAsync(connections,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.ConnectionsAtOnce), CancellationToken = cancellationToken },
            async (connection, ct) => Interlocked.Add(ref ended, await ServeAsync(connection, ct)));
        return ended;
    }

    /// <summary>
    /// Whether the last check after a restore (1.20 PR 4c) ended and could read every entry of the journal. A record that a court ordered destroyed
    /// and an old backup brought back has no mark and no order: only that check knows of it, and what has been sent cannot be taken back.
    /// </summary>
    private bool MayTrustTheRecords()
    {
        var trusted = !restored.Failed && restored.Last is { Damaged: 0 };
        if (_waitsForRestoreCheck == trusted)
        {
            _waitsForRestoreCheck = !trusted;
            if (trusted)
                logger.LogInformation("The check after a restore ended well. Records are sent to other systems again.");
            else
                logger.LogWarning(
                    "Nothing is sent to other systems: the check for records that a restored backup brought back has not ended, or the journal has a damaged entry "
                    + "(runbook, \"After a restore\"). What is due waits.");
        }
        return trusted;
    }

    /// <summary>
    /// One connection's part of a pass: the records longest due, a few at a time, until one could not be delivered. While the other system does not
    /// answer, nothing until the wait is over; then one at a time, so that only one goes out unless it is answered.
    /// </summary>
    private async Task<int> ServeAsync(Served connection, CancellationToken cancellationToken)
    {
        List<Guid> due;
        var probing = false;
        try
        {
            using var scope = ScopeOf(connection);
            using var system = SystemAccess.Begin();
            if (await MaySendAsync(scope.ServiceProvider, connection, cancellationToken) is null)
            {
                watch.HeldUp(connection.Id, Now);
                return 0;
            }
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await HealthAsync(db.InterfaceConnectionHealth.AsNoTracking(), connection, cancellationToken) is { HasProblem: true } health)
            {
                if (!health.MaySend(Now))
                    return 0;
                probing = true;
            }
            var ready = db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().Where(s => s.ConnectionId == connection.Id).Where(Ready(Now));
            // What a person had sent again in bulk lets what changes now go first.
            due = await (probing ? ready.OrderBy(s => s.Tries).ThenBy(s => s.BehindOthers) : ready.OrderBy(s => s.BehindOthers))
                .ThenBy(s => s.DueSinceUtc).ThenBy(s => s.Id)
                .Take(Math.Max(1, _options.BatchSize))
                .Select(s => s.Id).ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "What is due on interface connection {ConnectionId} could not be listed. It will be tried at the next interval.", connection.Id);
            return 0;
        }

        // The other records of a system that did not take one, or takes long, wait for the next pass, and the other connections do not.
        var started = time.GetTimestamp();
        var (ended, failed) = (0, 0);
        await Parallel.ForEachAsync(due,
            new ParallelOptions { MaxDegreeOfParallelism = probing ? 1 : Math.Max(1, _options.RecordsAtOnce), CancellationToken = cancellationToken },
            async (stateId, ct) =>
            {
                if (Volatile.Read(ref failed) > 0 || time.GetElapsedTime(started) > _options.SendTimeout)
                    return;
                switch (await LookAsync(connection, stateId, ct))
                {
                    case Look.Ended:
                        Interlocked.Increment(ref ended);
                        break;
                    case Look.Failed:
                        Interlocked.Increment(ref failed);
                        break;
                }
            });
        return ended;
    }

    /// <summary>
    /// Whether the connection may be sent anything now (D5, D6, D34): its agency active with the module on, its connector in this release and
    /// offered in the agency's state, one that sends, no real system while the host's switch is off, and with the address and the secret its connector needs. What
    /// the connector is told of the connection when it may; null when it may not. Asked before a record is looked at: the ledger's line is written before the
    /// message is handed over, and would tell of one that could not leave.
    /// </summary>
    private async Task<InterfaceSendContext?> MaySendAsync(IServiceProvider scope, Served connection, CancellationToken cancellationToken)
    {
        if (await scope.GetRequiredService<IAgencyDirectory>().FindAsync(connection.AgencyId, cancellationToken) is not { IsActive: true }
            || !scope.GetRequiredService<IAgencyModules>().IsEnabled(connection.AgencyId, ModuleCatalog.Interfaces))
            return null;
        var db = scope.GetRequiredService<AppDbContext>();
        var settings = await AgencySettings.ReadAsync(db, connection.AgencyId, cancellationToken);
        var setUp = await InterfaceSending.ToSendAsync(
            db.InterfaceSigningSecrets.IgnoreQueryFilters().Where(s => s.JurisdictionId == connection.JurisdictionId), scope.GetRequiredService<IFieldProtector>(),
            host.CurrentValue, SenderOf(connection.ConnectorKey, settings), connection.Id, connection.AgencyId, Now, cancellationToken);
        return setUp.Needs.Count == 0 ? setUp.Context(connection.Id, connection.AgencyId, _options.SendTimeout) : null;
    }

    private IInterfaceSender? SenderOf(string connectorKey, AgencySettings settings) =>
        services.GetRequiredService<IInterfaceConnectorRegistry>().Find(connectorKey) is IInterfaceSender sender && sender.Descriptor.OfferedIn(settings.State)
            ? sender
            : null;

    /// <summary>One look at one record, in a scope of its own.</summary>
    private async Task<Look> LookAsync(Served served, Guid stateId, CancellationToken cancellationToken)
    {
        using var scope = ScopeOf(served);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();

        InterfaceSendState? state;
        InterfaceConnection? connection;
        InterfaceRule? rule;
        InterfaceSendContext? sending;
        int tries;
        Guid tryId;
        try
        {
            state = await StateAsync(db, served, stateId, cancellationToken);
            if (state is null || !state.IsReady(Now, _options.Quiet, _options.LongestQuietWait, _options.ClaimTimeout))
                return Look.Nothing;
            connection = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == served.Id && c.JurisdictionId == served.JurisdictionId && c.AgencyId == served.AgencyId, cancellationToken);
            // Paused, or something switched off, since the pass began: it waits.
            if (connection?.Status != InterfaceConnectionStatus.Live || (sending = await MaySendAsync(scope.ServiceProvider, served, cancellationToken)) is null)
                return Look.Nothing;
            tries = (await InterfaceSettings.ReadAsync(db, served.AgencyId, cancellationToken)).SendTries;
            var claimed = state.Claim(tries, Now);
            await db.SaveChangesAsync(cancellationToken);
            if (!claimed)
            {
                logger.LogWarning("Send state {StateId} on interface connection {ConnectionId} failed: its tries ran out ({Tries}).", stateId, served.Id, tries);
                return Look.Ended;
            }
            tryId = state.TryId!.Value;
            // Read after the claim: a rule turned off or changed before it no longer counts.
            rule = await db.InterfaceRules.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(r => r.ConnectionId == served.Id && r.JurisdictionId == served.JurisdictionId && r.AgencyId == served.AgencyId
                                           && r.MessageTypeKey == state.MessageTypeKey && r.Status == InterfaceRuleStatus.Live, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Look.Nothing; // Another worker claimed it, or it was raised again: the next pass sees it as it is.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Send state {StateId} on interface connection {ConnectionId} could not be claimed. It will be tried at the next interval.", stateId, served.Id);
            return Look.Nothing;
        }

        try
        {
            var prepared = rule is null ? null : await PrepareAsync(scope.ServiceProvider, db, connection, rule, state, cancellationToken);
            if (rule is null || prepared is null)
            {
                state.NothingSent(InterfaceSendOutcome.NotMatched, Now);
                return await SaveLookAsync();
            }
            // Saved while it was being read: what to send is not known yet, and nothing would raise it again.
            if (prepared.ChangedMeanwhile)
                return await LookAgainAsync();
            var connector = SenderOf(connection.ConnectorKey, await AgencySettings.ReadAsync(db, served.AgencyId, cancellationToken))
                ?? throw new InvalidOperationException("The connection's connector stopped being available during the pass.");
            if (prepared.Message is not { } message)
            {
                await InterfaceLedger.AddWithheldAsync(db, connection, connector.Descriptor, prepared, Now, cancellationToken);
                state.NothingSent(InterfaceSendOutcome.Withheld, Now);
                return await SaveLookAsync();
            }

            var digest = await services.GetRequiredService<IFieldProtector>().DigestAsync(message.Content, InterfaceOutbound.DigestContext(state), cancellationToken);
            if (state.EndIfNothingNew(digest, Now))
                return await SaveLookAsync();

            // Asked once more: a mark or an order put on the record, the rule ended or the connection paused, since the decision.
            if (!await InterfaceOutbound.StillStandsAsync(db, connection, rule, prepared, cancellationToken))
                return await LookAgainAsync();

            var handOver = state.HandOver(digest);
            // The same message again changes nothing of the state, and its row version must be compared all the same: a change of the record, an order
            // that removed it, or a worker that took the try over is seen by this save.
            db.TouchConcurrencyToken(state);
            if (handOver.IsNew || !await InterfaceLedger.TellsOfAsync(
                    db, connection, connector.Descriptor, prepared, handOver.MessageId, state.OutcomeUtc, Now, cancellationToken))
                await InterfaceLedger.AddHandedOverAsync(
                    db, scope.ServiceProvider.GetRequiredService<IAuditIdentifierTokenizer>(), connection, connector.Descriptor, prepared, handOver.MessageId, Now,
                    cancellationToken);
            await InterfaceSentContents.KeepAsync(
                db, services.GetRequiredService<IFieldProtector>(), state, handOver.MessageId, message.Content, Now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            var outcome = await SendAsync(connector,
                new InterfaceDelivery(handOver.MessageId, message.Type, CustodyStatusMessage.RecordKeyOf(state.RecordType, state.RecordId), handOver.Sequence, message.Content),
                sending, stateId, cancellationToken);
            return await AnswerAsync(served, stateId, tryId, handOver, outcome, message.RecordVersion, message.Type == ArrestCancelledMessage.Type, tries);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await SettleAsync(served, stateId, tryId, (s, _) => s.GiveBack());
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            // The record was raised again under the try, or the try outlived its claim. Nothing left, and nothing of the look was saved: the
            // record is looked at again as it is now.
            return await LookAgainAsync();
        }
        catch (Exception ex)
        {
            // Its type only, never the exception itself: met while the message was open, its text can quote it.
            logger.LogError("Send state {StateId} on interface connection {ConnectionId}: the try failed with {ErrorType}.", stateId, served.Id, ex.GetType().FullName);
            await SettleAsync(served, stateId, tryId, (s, now) => s.TryFailed(InterfaceFailureCause.OurError, OurErrorReason, tries, WaitAfter(s.Tries + 1), now));
            return Look.Nothing;
        }

        // Nothing of the look is saved, and no try is counted: the record stays due.
        async Task<Look> LookAgainAsync()
        {
            await SettleAsync(served, stateId, tryId, (s, _) => s.GiveBack());
            return Look.Nothing;
        }

        async Task<Look> SaveLookAsync()
        {
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Send state {StateId} on interface connection {ConnectionId}: {Outcome}.", stateId, served.Id, state.Outcome);
            return Look.Ended;
        }
    }

    /// <summary>The record as the rule's message, or the decision that holds it back; null when the rule is not for it.</summary>
    private async Task<InterfacePrepared?> PrepareAsync(
        IServiceProvider scope, AppDbContext db, InterfaceConnection connection, InterfaceRule rule, InterfaceSendState state, CancellationToken cancellationToken)
    {
        // A type or a connector that this release no longer has sends nothing; the rule's page says so.
        if (InterfaceMessageTypes.Find(rule.MessageTypeKey, rule.MessageTypeVersion) is not { } type
            || services.GetRequiredService<IInterfaceConnectorRegistry>().Find(connection.ConnectorKey) is not { } connector
            || !connector.Descriptor.MessageTypes.Contains(type))
            return null;
        return await InterfaceOutbound.PrepareAsync(db, scope.GetRequiredService<ICaseAssigneeDirectory>(), connection, connector, type,
            ArrestForBookingConditions.Of(rule), state.RecordId, cancellationToken, rule.HeldBackFields, InterfaceHandedOver.Of(state));
    }

    /// <summary>Hands one message over. Whatever the connector does, there is an outcome, unless the host is stopping.</summary>
    private async Task<InterfaceDeliveryOutcome> SendAsync(
        IInterfaceSender connector, InterfaceDelivery delivery, InterfaceSendContext context, Guid stateId, CancellationToken cancellationToken)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        giveUp.CancelAfter(_options.SendTimeout);
        try
        {
            // Waited for no longer than that, even where a connector does not heed its token.
            return await connector.SendAsync(delivery, context, giveUp.Token).WaitAsync(giveUp.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && giveUp.IsCancellationRequested)
        {
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, TimedOutReason);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Send state {StateId} on interface connection {ConnectionId}: the connector {Connector} failed with {ErrorType}.",
                stateId, context.ConnectionId, connector.Descriptor.Key, ex.GetType().FullName);
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.OurError, OurErrorReason);
        }
    }

    /// <summary>Saves what the other system said: on the send state, and on the ledger's line where it took or refused the message.</summary>
    private async Task<Look> AnswerAsync(
        Served served, Guid stateId, Guid tryId, InterfaceHandOver handOver, InterfaceDeliveryOutcome outcome, long recordVersion, bool cancels, int tries)
    {
        var messageId = handOver.MessageId;
        logger.LogInformation("Send state {StateId} on interface connection {ConnectionId}: message {MessageId} {Outcome} ({Cause}).",
            stateId, served.Id, messageId, outcome.Kind, outcome.Cause);
        switch (outcome.Kind)
        {
            // It was never handed over before, so they cannot have had it: what they have is a later one, from before a restored backup (D22).
            case InterfaceOutcomeKind.Delivered when outcome.AlreadyHad && handOver.IsNew:
                logger.LogWarning("Send state {StateId} on interface connection {ConnectionId}: the other system keeps a later message about the record than is known here.",
                    stateId, served.Id);
                await SettleAsync(served, stateId, tryId, (s, now) => s.KeptALaterOne(KeptALaterOneReason, now), messageId, InterfaceLedgerOutcome.Refused,
                    // The number in their answer goes with the later one, which can be about somebody who is off the record since.
                    outcome with { BookingNumber = null });
                return Look.Ended;
            case InterfaceOutcomeKind.Delivered:
                await SettleAsync(served, stateId, tryId, (s, now) => s.Delivered(recordVersion,
                    // What they call the one they had goes the way of its booking number, of a record that an order took a person off (ofSomebodyElse).
                    outcome.AlreadyHad && s.UnheardUntilDelivered ? null : outcome.OtherSystemReference, now, cancels), messageId, InterfaceLedgerOutcome.Sent, outcome);
                return Look.Ended;
            case InterfaceOutcomeKind.NeedsPerson:
                await SettleAsync(served, stateId, tryId, (s, now) => s.Refused(outcome.Reason!, now), messageId, InterfaceLedgerOutcome.Refused, outcome);
                return Look.Ended;
            default:
                await SettleAsync(served, stateId, tryId, (s, now) => s.TryFailed(outcome.Cause, outcome.Reason!, tries, WaitAfter(s.Tries + 1, outcome), now), outcome: outcome);
                return Look.Failed;
        }
    }

    /// <summary>
    /// Ends the try on the send state as it is now, in a scope of its own, so nothing of a look that failed is saved with it: tried again when the
    /// record was raised at the same moment. A try that another took over changes only the ledger's line. Where an order removed the
    /// record meanwhile there is neither, and nothing is written of it. What the <paramref name="outcome"/> of a hand-over says of the other system is saved with it
    /// in any case. Not cut short by the host stopping, but given little time.
    /// </summary>
    private async Task SettleAsync(
        Served served, Guid stateId, Guid tryId, Action<InterfaceSendState, DateTime> end, Guid? messageId = null, InterfaceLedgerOutcome? answer = null,
        InterfaceDeliveryOutcome? outcome = null)
    {
        using var timeout = new CancellationTokenSource(LastSave);
        var ended = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var scope = ScopeOf(served);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                using var system = SystemAccess.Begin();
                using var engine = InterfaceEngineWork.Begin();
                var turned = outcome is null ? null : await NoteAsync(db, served, outcome, timeout.Token);
                var state = await StateAsync(db, served, stateId, timeout.Token);
                // A repeat they had already, of a record that an order took a person off: after a restored backup, what they had can be a later one, about that person.
                var ofSomebodyElse = state is { UnheardUntilDelivered: true } && outcome is { AlreadyHad: true };
                if (state is not null && state.TryId == tryId)
                    end(state, Now);
                // What the other system calls the person is so whichever try asked it (D24), as long as this is a message they have: an order that took
                // the person off the arrest while it was on its way had the state forget it.
                if (state is not null && messageId is { } ours && (state.SentMessageId == ours || state.PendingMessageId == ours || state.UnansweredMessageId == ours)
                    && !ofSomebodyElse && outcome?.BookingNumber is { } number)
                    await OutsideReferences.SayAsync(db, state, InterfaceReferenceKind.BookingNumber, number, asOfUtc: null, ours, Now, timeout.Token);
                // The last line that tells of the message: it can have left twice, long apart (InterfaceLedger.TellsOfAsync).
                if (state is not null && answer is { } said && await db.InterfaceLedgerEntries.IgnoreQueryFilters()
                        .Where(e => e.RecordId == state.RecordId && e.ConnectionId == served.Id && e.MessageId == messageId)
                        .OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.Id).FirstOrDefaultAsync(timeout.Token) is { } line)
                    line.Answered(said);
                await db.SaveChangesAsync(timeout.Token);
                if (turned is true)
                    logger.LogWarning("Interface connection {ConnectionId}: the other system does not take what it is sent ({Cause}). Its records wait, and one goes out per wait.",
                        served.Id, outcome!.Cause);
                else if (turned is false)
                {
                    logger.LogInformation("Interface connection {ConnectionId}: the other system answers again.", served.Id);
                    ended = true;
                }
                break;
            }
            catch (DbUpdateException) when (attempt < SaveTries)
            {
                // Raised again, or removed, at the same moment, or another try of the connection ended then: read it again.
            }
            catch (Exception ex)
            {
                // Left claimed: the claim runs out, the try counts as abandoned, and the same message goes again under the same id.
                logger.LogError(ex, "Send state {StateId} on interface connection {ConnectionId}: how the try ended could not be saved.", stateId, served.Id);
                return;
            }
        }
        if (ended)
            await LetTheRestGoAsync(served, timeout.Token);
    }

    /// <summary>The records that were tried while the other system did not answer have a wait of their own, which was for that: they go now, with the others.</summary>
    private async Task LetTheRestGoAsync(Served served, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = ScopeOf(served);
            using var system = SystemAccess.Begin();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().InterfaceSendStates.IgnoreQueryFilters()
                .Where(s => s.ConnectionId == served.Id && s.JurisdictionId == served.JurisdictionId && s.AgencyId == served.AgencyId && s.LastCause != InterfaceFailureCause.OurError)
                .EndWaitsAsync(Now, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Interface connection {ConnectionId}: the records that were tried before go after their own waits.", served.Id);
        }
    }

    /// <summary>
    /// What a hand-over says of the other system (D27): it answers, or it failed again; an error on our side says nothing of it. Whether the connection
    /// has a problem from now on (true) or has one no longer (false); null when that did not change. An answer to a message that was on its way when the other
    /// system asked us to slow down does not end the wait it asked for.
    /// </summary>
    private async Task<bool?> NoteAsync(AppDbContext db, Served served, InterfaceDeliveryOutcome outcome, CancellationToken cancellationToken)
    {
        var health = await HealthAsync(db.InterfaceConnectionHealth, served, cancellationToken);
        var had = health is { HasProblem: true };
        if (outcome.Kind != InterfaceOutcomeKind.WillRetry)
        {
            if (health is not { Cause: InterfaceFailureCause.SlowDown } || health.MaySend(Now))
                health?.Answered(Now);
        }
        else if (InterfaceConnectionHealth.IsTheConnections(outcome.Cause))
        {
            if (health is null)
                db.InterfaceConnectionHealth.Add(health = InterfaceConnectionHealth.Of(served.Id, served.JurisdictionId, served.AgencyId));
            health.Failed(outcome.Cause, failures => WaitAfter(failures, outcome), Now);
        }
        return health is { HasProblem: true } == had ? null : !had;
    }

    private static Task<InterfaceConnectionHealth?> HealthAsync(IQueryable<InterfaceConnectionHealth> health, Served served, CancellationToken cancellationToken) =>
        health.IgnoreQueryFilters()
            .SingleOrDefaultAsync(h => h.ConnectionId == served.Id && h.JurisdictionId == served.JurisdictionId && h.AgencyId == served.AgencyId, cancellationToken);

    private static Task<InterfaceSendState?> StateAsync(AppDbContext db, Served served, Guid stateId, CancellationToken cancellationToken) =>
        db.InterfaceSendStates.IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == stateId && s.ConnectionId == served.Id && s.JurisdictionId == served.JurisdictionId && s.AgencyId == served.AgencyId,
                cancellationToken);

    private IServiceScope ScopeOf(Served served)
    {
        var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(served.JurisdictionId);
        return scope;
    }

    /// <summary><see cref="InterfaceSendState.IsReady"/>, for the database.</summary>
    private Expression<Func<InterfaceSendState, bool>> Ready(DateTime now)
    {
        var (quietSince, dueLongSince, claimedBefore) = (now - _options.Quiet, now - _options.LongestQuietWait, now - _options.ClaimTimeout);
        return s => s.DueSinceUtc != null && (s.RaisedUtc <= quietSince || s.DueSinceUtc <= dueLongSince)
                    && (s.NextTryUtc == null || s.NextTryUtc <= now)
                    && (s.TryingSinceUtc == null || s.TryingSinceUtc <= claimedBefore);
    }

    /// <summary>The engine's growing wait (D27), and up to a fifth more, so records that failed together do not all come back together.</summary>
    private static TimeSpan WaitAfter(int failedTries) =>
        InterfaceMessage.WaitAfter(failedTries) * (1 + RandomNumberGenerator.GetInt32(0, 201) / 1000d);

    /// <summary>As long as the other system asked for (PR 13), where that is longer: up to the engine's longest wait, so that one wrong answer does not stop a connection for days.</summary>
    private static TimeSpan WaitAfter(int failedTries, InterfaceDeliveryOutcome outcome)
    {
        var wait = WaitAfter(failedTries);
        var asked = outcome.RetryAfter is { } said && said < InterfaceMessage.LongestWait ? said : outcome.RetryAfter is null ? TimeSpan.Zero : InterfaceMessage.LongestWait;
        return asked > wait ? asked : wait;
    }

    /// <summary>True once the host has started (after migrations and the start-up steps); false if it is stopping first.</summary>
    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
            return true;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>A connection a pass serves.</summary>
    private sealed record Served(Guid Id, Guid JurisdictionId, Guid AgencyId, string ConnectorKey);

    private enum Look
    {
        /// <summary>Not looked at to an end: somebody else has it, it changed, or our own error ended it.</summary>
        Nothing,

        /// <summary>Sent, held back, refused, or nothing to send.</summary>
        Ended,

        /// <summary>The other system did not take it now: it is tried again.</summary>
        Failed,
    }
}
