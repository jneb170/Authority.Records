using System.Text;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>What the loopback connector's other side does with the next message a connection sends (the test plan's script).</summary>
public enum LoopbackAnswer
{
    /// <summary>Takes it and answers.</summary>
    Answer,

    /// <summary>Takes it, then answers after <see cref="LoopbackStep.Delay"/>: past the send's time-out the send has timed out, though the message arrived.</summary>
    AnswerSlowly,

    /// <summary>Never answers, and never takes it.</summary>
    NoAnswer,

    /// <summary>Fails (a 503).</summary>
    ServerError,

    /// <summary>Refuses our credential (a 401).</summary>
    RefuseCredential,

    /// <summary>Asks us to slow down (a 429).</summary>
    SlowDown,

    /// <summary>Refuses the record (a 422), with <see cref="LoopbackStep.Reason"/>.</summary>
    RefuseRecord,
}

/// <summary>One step of the loopback's script.</summary>
public sealed record LoopbackStep(LoopbackAnswer Answer, TimeSpan Delay = default, string? Reason = null)
{
    public static LoopbackStep Slowly(TimeSpan delay) => new(LoopbackAnswer.AnswerSlowly, delay);
    public static LoopbackStep Refuse(string reason) => new(LoopbackAnswer.RefuseRecord, Reason: reason);
}

/// <summary>What the loopback does with the next message a connection received, when the inbound worker has it read (PR 2).</summary>
public enum LoopbackRead
{
    /// <summary>Reads it: UTF-8 text, one item with one field, <c>text</c>.</summary>
    Read,

    /// <summary>Answers that it cannot read it.</summary>
    Unreadable,

    /// <summary>Fails while reading (throws), as a connector with a fault would: the engine's own error, tried again.</summary>
    Fail,
}

/// <summary>A message the loopback's other side holds: what it was, when it arrived by the connector's clock, and in which order.</summary>
public sealed record LoopbackReceipt(Guid MessageId, string MessageType, int MessageTypeVersion, string RecordKey, long Sequence, DateTime ReceivedAtUtc, byte[] Content);

/// <summary>
/// The loopback connector (roadmap 1G.0, the specification's "Testing plan"): a connector whose other side is inside this
/// server. Nothing it is sent leaves the host, so it needs no agreement (D3), works while real traffic is off (D5), and is
/// the agency's test bench and the fake every engine test sends to. Its other side follows a script per connection (answer,
/// refuse, time out, answer slowly; <see cref="Script"/>), answers every message not scripted, records what it took with the
/// clock it was given, and keeps a message once however often it is handed over: a second hand-over is answered as already
/// held. Its answer always comes with the send: an answer that arrives apart from it, and so can arrive twice, comes with the first
/// connector that has one (PR 13). It also receives (PR 2): its own test message in (<see cref="InterfaceMessageTypes.LoopbackTestIn"/>),
/// read as UTF-8 text, or not, or failing, as <see cref="ScriptReading"/> says, so the inbound worker's tests have a reader.
/// It declares <c>arrest-for-booking</c> (PR 12a), so an agency sees what would be sent, and held back, before it has a jail to
/// send to. It does not say that it keeps children's records apart, and so is told of none.
/// </summary>
/// <remarks>
/// What it holds is in memory only, for the last <see cref="KeptPerConnection"/> messages of each connection, and is gone on
/// a restart; nothing of a message's content is ever logged. A script is for tests and local QA: no route sets one.
/// </remarks>
public sealed class LoopbackConnector(TimeProvider clock, ILogger<LoopbackConnector> logger) : IInterfaceSender, IInterfaceReceiver
{
    public const string ConnectorKey = "loopback";

    /// <summary>How many messages of each connection the other side keeps (and recognises when sent again).</summary>
    public const int KeptPerConnection = 200;

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Loopback (test bench)",
        Description = "A connection that answers inside this server. Use it to see how sending and receiving work: nothing it is sent leaves the server, and nothing it receives changes a record.",
        SystemKind = InterfaceSystemKind.TestBench,
        Direction = InterfaceDirection.Both,
        MessageTypes = [InterfaceMessageTypes.LoopbackTest, InterfaceMessageTypes.LoopbackTestIn, InterfaceMessageTypes.ArrestForBooking],
        Transport = InterfaceTransport.InProcess,
        Maximum = new InterfaceMaximum([RestrictableRecordTypes.Arrest], InterfaceMessageTypes.ArrestForBooking.Fields.Select(f => f.Key).ToList(),
            "Its own test messages, and an arrest for booking (the person, the arrest and its charges) to try the rules with. No narrative, victim or witness."),
        DestinationKind = InterfaceDestinationKind.OwnSystem,
        ReachesRealSystem = false,
        NeedsAgreement = false,
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Queue<LoopbackStep>> _scripts = [];
    private readonly Dictionary<Guid, List<LoopbackReceipt>> _received = [];
    private readonly Dictionary<Guid, Queue<LoopbackRead>> _readings = [];

    /// <summary>The field a read loopback message's text is in.</summary>
    public const string TextField = "text";

    public InterfaceConnectorDescriptor Descriptor => Declared;

    /// <summary>What the other side does with the next messages <paramref name="connectionId"/> sends, in order; then it answers.</summary>
    public void Script(Guid connectionId, params LoopbackStep[] steps)
    {
        lock (_gate)
        {
            if (!_scripts.TryGetValue(connectionId, out var queue))
                _scripts[connectionId] = queue = new Queue<LoopbackStep>();
            foreach (var step in steps)
                queue.Enqueue(step);
        }
    }

    /// <summary>What the other side holds from <paramref name="connectionId"/>, in the order it arrived.</summary>
    public IReadOnlyList<LoopbackReceipt> Received(Guid connectionId)
    {
        lock (_gate)
            return _received.TryGetValue(connectionId, out var list) ? list.ToList() : [];
    }

    public Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var step = NextStep(context.ConnectionId);
        var outcome = step.Answer switch
        {
            LoopbackAnswer.Answer => Take(delivery, context),
            LoopbackAnswer.AnswerSlowly when step.Delay < context.Timeout => Take(delivery, context),
            LoopbackAnswer.AnswerSlowly => TookButTimedOut(delivery, context),
            LoopbackAnswer.NoAnswer => InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "The other system did not answer."),
            LoopbackAnswer.ServerError => InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.ServerError, "The other system failed (it answered 503)."),
            LoopbackAnswer.RefuseCredential => InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.CredentialRefused, "The other system refused our credential."),
            LoopbackAnswer.SlowDown => InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.SlowDown, "The other system asked us to slow down."),
            LoopbackAnswer.RefuseRecord => InterfaceDeliveryOutcome.Person(
                string.IsNullOrWhiteSpace(step.Reason) ? "The other system refused the message." : step.Reason),
            _ => InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.ServerError, "The loopback has no answer for this step."),
        };
        // The message by our id and type only: never its content or the record it is about.
        logger.LogInformation("Loopback connection {ConnectionId}: message {MessageId} ({MessageType}) {Outcome} ({Cause}).",
            context.ConnectionId, delivery.MessageId, delivery.MessageType.Key, outcome.Kind, outcome.Cause);
        return Task.FromResult(outcome);
    }

    /// <summary>What the loopback does with the next messages <paramref name="connectionId"/> received, in order; then it reads them.</summary>
    public void ScriptReading(Guid connectionId, params LoopbackRead[] steps)
    {
        lock (_gate)
        {
            if (!_readings.TryGetValue(connectionId, out var queue))
                _readings[connectionId] = queue = new Queue<LoopbackRead>();
            foreach (var step in steps)
                queue.Enqueue(step);
        }
    }

    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LoopbackRead step;
        lock (_gate)
            step = _readings.TryGetValue(context.ConnectionId, out var queue) && queue.TryDequeue(out var next) ? next : LoopbackRead.Read;

        // The message by our id and type only: never its content.
        logger.LogInformation("Loopback connection {ConnectionId}: reading message {MessageId} ({MessageType}): {Step}.",
            context.ConnectionId, message.MessageId, message.MessageType.Key, step);
        if (step == LoopbackRead.Fail)
            throw new InvalidOperationException("The loopback was told to fail while reading.");
        if (step == LoopbackRead.Unreadable)
            return Task.FromResult(InterfaceReading.Unreadable("The loopback was told not to read it."));

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(message.Content.Span);
        }
        catch (DecoderFallbackException)
        {
            // Never the exception's message: it quotes the bytes it could not read.
            return Task.FromResult(InterfaceReading.Unreadable("The content is not UTF-8 text."));
        }
        return Task.FromResult(InterfaceReading.Read([new InterfaceReadItem(new Dictionary<string, string?> { [TextField] = text })]));
    }

    private LoopbackStep NextStep(Guid connectionId)
    {
        lock (_gate)
            return _scripts.TryGetValue(connectionId, out var queue) && queue.TryDequeue(out var step) ? step : new LoopbackStep(LoopbackAnswer.Answer);
    }

    private InterfaceDeliveryOutcome Take(InterfaceDelivery delivery, InterfaceSendContext context)
    {
        var alreadyHad = Keep(delivery, context);
        return InterfaceDeliveryOutcome.Delivered($"LOOP-{delivery.MessageId:N}", alreadyHad);
    }

    private InterfaceDeliveryOutcome TookButTimedOut(InterfaceDelivery delivery, InterfaceSendContext context)
    {
        // It arrived, but the answer came after the send gave up: sent again, it is answered as already held.
        Keep(delivery, context);
        return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, "The other system answered too late.");
    }

    /// <summary>Keeps the message once; true when the other side already held it.</summary>
    private bool Keep(InterfaceDelivery delivery, InterfaceSendContext context)
    {
        lock (_gate)
        {
            if (!_received.TryGetValue(context.ConnectionId, out var list))
                _received[context.ConnectionId] = list = [];
            if (list.Any(r => r.MessageId == delivery.MessageId))
                return true;
            list.Add(new LoopbackReceipt(delivery.MessageId, delivery.MessageType.Key, delivery.MessageType.Version, delivery.RecordKey,
                delivery.Sequence, clock.GetUtcNow().UtcDateTime, delivery.Content.ToArray()));
            if (list.Count > KeptPerConnection)
                list.RemoveAt(0);
            return false;
        }
    }
}
