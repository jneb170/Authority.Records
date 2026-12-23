using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The loopback connector (roadmap 1G.0 PR 1) passes the connector contract, and keeps to what it declares: a test bench
/// inside this server that needs no agreement, reaches no real system and carries no record.
/// </summary>
public sealed class LoopbackConnectorContractTests : InterfaceConnectorContract
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);
    private LoopbackConnector? _loopback;

    public override Type ConnectorType => typeof(LoopbackConnector);

    protected override IInterfaceSender CreateSender(ILoggerFactory logs) =>
        _loopback = new LoopbackConnector(new FixedClock(Now), logs.CreateLogger<LoopbackConnector>());

    private LoopbackConnector Loopback => _loopback ?? (LoopbackConnector)Sender;

    protected override void OtherSideWill(Guid connectionId, params ContractAnswer[] answers) =>
        Loopback.Script(connectionId, answers.Select(answer => answer switch
        {
            ContractAnswer.Answer => new LoopbackStep(LoopbackAnswer.Answer),
            ContractAnswer.AnswerTooLate => LoopbackStep.Slowly(TimeSpan.FromMinutes(5)),
            ContractAnswer.NoAnswer => new LoopbackStep(LoopbackAnswer.NoAnswer),
            ContractAnswer.ServerError => new LoopbackStep(LoopbackAnswer.ServerError),
            ContractAnswer.RefuseCredential => new LoopbackStep(LoopbackAnswer.RefuseCredential),
            ContractAnswer.SlowDown => new LoopbackStep(LoopbackAnswer.SlowDown),
            ContractAnswer.RefuseRecord => LoopbackStep.Refuse("The jail has no booking with that number."),
            _ => throw new ArgumentOutOfRangeException(nameof(answers)),
        }).ToArray());

    protected override IReadOnlyList<Guid> OtherSideHolds(Guid connectionId) =>
        Loopback.Received(connectionId).Select(r => r.MessageId).ToList();

    [Fact]
    public void It_declares_a_test_bench_that_needs_no_agreement_and_is_told_of_arrests_and_of_no_child()
    {
        var declared = Loopback.Descriptor;

        Assert.Equal(LoopbackConnector.ConnectorKey, declared.Key);
        Assert.False(declared.ReachesRealSystem);
        Assert.False(declared.NeedsAgreement);
        Assert.Null(declared.State);
        Assert.Equal(InterfaceTransport.InProcess, declared.Transport);
        // PR 12a: it carries arrests for booking, so that "what would be sent" has an answer before there is a jail to send to.
        Assert.Equal([RestrictableRecordTypes.Arrest], declared.Maximum.RecordKinds);
        Assert.Equal(InterfaceMessageTypes.ArrestForBooking.Fields.Select(f => f.Key), declared.Maximum.Fields);
        Assert.False(declared.KeepsChildrensRecordsApart);
        Assert.False(declared.CarriesOrderMark);
        Assert.Equal([InterfaceMessageTypes.LoopbackTest, InterfaceMessageTypes.LoopbackTestIn, InterfaceMessageTypes.ArrestForBooking], declared.MessageTypes);
        Assert.Equal(InterfaceDirection.Both, declared.Direction);
    }

    [Fact]
    public async Task It_answers_slowly_within_the_time_out_and_records_what_it_took_with_its_clock()
    {
        var connection = Guid.NewGuid();
        Loopback.Script(connection, LoopbackStep.Slowly(TimeSpan.FromSeconds(1)));
        var message = Delivery(sequence: 7);

        var outcome = await Loopback.SendAsync(message, Context(connection), CancellationToken.None);

        Assert.Equal(InterfaceOutcomeKind.Delivered, outcome.Kind);
        Assert.Equal($"LOOP-{message.MessageId:N}", outcome.OtherSystemReference);
        var receipt = Assert.Single(Loopback.Received(connection));
        Assert.Equal((message.MessageId, 7L, Now.UtcDateTime), (receipt.MessageId, receipt.Sequence, receipt.ReceivedAtUtc));
        Assert.Equal(message.Content.ToArray(), receipt.Content);
    }

    [Fact]
    public async Task A_refusal_without_a_reason_still_gives_one()
    {
        var connection = Guid.NewGuid();
        Loopback.Script(connection, new LoopbackStep(LoopbackAnswer.RefuseRecord));

        var outcome = await Loopback.SendAsync(Delivery(), Context(connection), CancellationToken.None);

        Assert.Equal("The other system refused the message.", outcome.Reason);
    }

    [Fact]
    public async Task It_keeps_only_the_last_messages_of_each_connection()
    {
        var connection = Guid.NewGuid();
        for (var i = 1; i <= LoopbackConnector.KeptPerConnection + 3; i++)
            await Loopback.SendAsync(Delivery(sequence: i), Context(connection), CancellationToken.None);

        var held = Loopback.Received(connection);
        Assert.Equal(LoopbackConnector.KeptPerConnection, held.Count);
        Assert.Equal(4, held[0].Sequence);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
