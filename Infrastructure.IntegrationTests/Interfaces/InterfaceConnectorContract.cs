using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>What the other side of a connector does with the next message, in the contract's words.</summary>
public enum ContractAnswer
{
    /// <summary>Takes it and answers.</summary>
    Answer,

    /// <summary>Takes it but answers after the send gave up.</summary>
    AnswerTooLate,

    /// <summary>Neither takes it nor answers.</summary>
    NoAnswer,

    /// <summary>Fails (a 5xx).</summary>
    ServerError,

    /// <summary>Refuses our credential (401, 403).</summary>
    RefuseCredential,

    /// <summary>Asks us to slow down (429).</summary>
    SlowDown,

    /// <summary>Refuses the record (another 4xx, a validation error).</summary>
    RefuseRecord,
}

/// <summary>
/// The contract every connector that sends passes (roadmap 1G.0, the specification's "Testing plan"; D27): the same
/// message handed over twice is kept once, messages arrive in the order sent, each failure comes back classified with its
/// reason in plain words, one connection's messages are kept apart from another's, nothing of the content or the record is
/// logged, and the connector's descriptor is complete. A connector's tests derive from this class and say how to script
/// its other side (a fake of the outside system for a real connector); <see cref="InterfaceConnectorGuardTests"/> fails a
/// connector with no such class.
/// </summary>
public abstract class InterfaceConnectorContract
{
    /// <summary>A text no reason and no log line may ever hold: it stands for a person's details in the content.</summary>
    private const string Secret = "Quillfeather 1990-04-12 DL 41235678";

    protected readonly CapturingLogs Logs = new();
    private IInterfaceSender? _sender;

    /// <summary>The connector type under test, for the guard.</summary>
    public abstract Type ConnectorType { get; }

    /// <summary>A new connector whose logs go to <paramref name="logs"/>, with its other side ready to answer.</summary>
    protected abstract IInterfaceSender CreateSender(ILoggerFactory logs);

    /// <summary>Has the other side of <paramref name="connectionId"/> do <paramref name="answers"/> with the next messages, in order.</summary>
    protected abstract void OtherSideWill(Guid connectionId, params ContractAnswer[] answers);

    /// <summary>The messages the other side of <paramref name="connectionId"/> holds, by our id, in the order they arrived.</summary>
    protected abstract IReadOnlyList<Guid> OtherSideHolds(Guid connectionId);

    protected IInterfaceSender Sender => _sender ??= CreateSender(Logs.Factory);

    /// <summary>What the engine tells the connector; one that signs is given its secret, one that calls out its address.</summary>
    protected virtual InterfaceSendContext Context(Guid connectionId) => new(connectionId, Guid.NewGuid(), TimeSpan.FromSeconds(30));

    protected InterfaceDelivery Delivery(long sequence = 1, Guid? messageId = null) => new(
        messageId ?? Guid.NewGuid(),
        Sender.Descriptor.MessageTypes.First(t => t.Direction == InterfaceDirection.Outbound),
        $"arrest:{RecordId}",
        sequence,
        Encoding.UTF8.GetBytes($"{{\"person\":\"{Secret}\"}}"));

    private static readonly Guid RecordId = Guid.NewGuid();

    [Fact]
    public void Its_descriptor_is_complete()
    {
        Assert.Empty(Sender.Descriptor.Problems());
        Assert.Contains(Sender.Descriptor.MessageTypes, t => t.Direction == InterfaceDirection.Outbound);
    }

    [Fact]
    public async Task A_message_handed_over_twice_is_kept_once()
    {
        var connection = Guid.NewGuid();
        var message = Delivery();

        var first = await Sender.SendAsync(message, Context(connection), CancellationToken.None);
        var again = await Sender.SendAsync(message, Context(connection), CancellationToken.None);

        Assert.Equal((InterfaceOutcomeKind.Delivered, false), (first.Kind, first.AlreadyHad));
        Assert.Equal((InterfaceOutcomeKind.Delivered, true), (again.Kind, again.AlreadyHad));
        Assert.Equal([message.MessageId], OtherSideHolds(connection));
    }

    [Fact]
    public async Task Messages_arrive_in_the_order_they_were_sent()
    {
        var connection = Guid.NewGuid();
        var messages = Enumerable.Range(1, 5).Select(i => Delivery(sequence: i)).ToList();

        foreach (var message in messages)
            Assert.Equal(InterfaceOutcomeKind.Delivered, (await Sender.SendAsync(message, Context(connection), CancellationToken.None)).Kind);

        Assert.Equal(messages.Select(m => m.MessageId), OtherSideHolds(connection));
    }

    [Theory]
    [InlineData(ContractAnswer.NoAnswer, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.NoAnswer)]
    [InlineData(ContractAnswer.AnswerTooLate, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.TimedOut)]
    [InlineData(ContractAnswer.ServerError, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.ServerError)]
    [InlineData(ContractAnswer.RefuseCredential, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.CredentialRefused)]
    [InlineData(ContractAnswer.SlowDown, InterfaceOutcomeKind.WillRetry, InterfaceFailureCause.SlowDown)]
    [InlineData(ContractAnswer.RefuseRecord, InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused)]
    public async Task Each_failure_comes_back_classified_with_its_reason(ContractAnswer answer, InterfaceOutcomeKind kind, InterfaceFailureCause cause)
    {
        var connection = Guid.NewGuid();
        OtherSideWill(connection, answer);

        var outcome = await Sender.SendAsync(Delivery(), Context(connection), CancellationToken.None);

        Assert.Equal((kind, cause), (outcome.Kind, outcome.Cause));
        Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
        Assert.DoesNotContain(Secret, outcome.Reason);
        Assert.False(outcome.AlreadyHad);
    }

    [Fact]
    public async Task A_message_that_arrived_too_late_is_kept_once_when_sent_again()
    {
        var connection = Guid.NewGuid();
        OtherSideWill(connection, ContractAnswer.AnswerTooLate);
        var message = Delivery();

        var late = await Sender.SendAsync(message, Context(connection), CancellationToken.None);
        var again = await Sender.SendAsync(message, Context(connection), CancellationToken.None);

        Assert.Equal(InterfaceFailureCause.TimedOut, late.Cause);
        Assert.Equal((InterfaceOutcomeKind.Delivered, true), (again.Kind, again.AlreadyHad));
        Assert.Equal([message.MessageId], OtherSideHolds(connection));
    }

    [Fact]
    public async Task A_message_not_taken_is_taken_when_sent_again()
    {
        var connection = Guid.NewGuid();
        OtherSideWill(connection, ContractAnswer.NoAnswer, ContractAnswer.ServerError);
        var message = Delivery();

        await Sender.SendAsync(message, Context(connection), CancellationToken.None);
        await Sender.SendAsync(message, Context(connection), CancellationToken.None);
        var third = await Sender.SendAsync(message, Context(connection), CancellationToken.None);

        Assert.Equal((InterfaceOutcomeKind.Delivered, false), (third.Kind, third.AlreadyHad));
        Assert.Equal([message.MessageId], OtherSideHolds(connection));
    }

    [Fact]
    public async Task One_connections_messages_are_kept_apart_from_anothers()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var message = Delivery();

        await Sender.SendAsync(message, Context(first), CancellationToken.None);
        var other = await Sender.SendAsync(message, Context(second), CancellationToken.None);

        Assert.False(other.AlreadyHad);
        Assert.Equal([message.MessageId], OtherSideHolds(first));
        Assert.Equal([message.MessageId], OtherSideHolds(second));
    }

    [Fact]
    public async Task Nothing_of_the_content_or_the_record_is_logged()
    {
        var connection = Guid.NewGuid();
        OtherSideWill(connection, ContractAnswer.Answer, ContractAnswer.RefuseRecord, ContractAnswer.ServerError);

        for (var i = 1; i <= 3; i++)
            await Sender.SendAsync(Delivery(sequence: i), Context(connection), CancellationToken.None);

        Assert.NotEmpty(Logs.Lines);
        Assert.All(Logs.Lines, line =>
        {
            Assert.DoesNotContain(Secret, line);
            Assert.DoesNotContain(RecordId.ToString(), line, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task A_cancelled_send_is_not_taken()
    {
        var connection = Guid.NewGuid();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sender.SendAsync(Delivery(), Context(connection), cancelled.Token));

        Assert.Empty(OtherSideHolds(connection));
    }

    /// <summary>Every line a connector (or an engine worker, PR 2) logs: its level in brackets, then the line formatted, with its arguments.</summary>
    public sealed class CapturingLogs
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public CapturingLogs() => Factory = LoggerFactory.Create(builder => builder.AddProvider(new Provider(_lines)).SetMinimumLevel(LogLevel.Trace));

        public ILoggerFactory Factory { get; }

        public IReadOnlyList<string> Lines => _lines.ToList();

        private sealed class Provider(ConcurrentQueue<string> lines) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new Logger(lines);
            public void Dispose() { }
        }

        private sealed class Logger(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var arguments = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}"))
                    : string.Empty;
                lines.Enqueue($"[{logLevel}] {formatter(state, exception)} {arguments} {exception}");
            }
        }
    }
}
