using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Https;

namespace Shared.Infrastructure.Interfaces.Simulators;

/// <summary>
/// County Jail (roadmap 1G.0 PR 13): an invented jail system, for the demo, the end-to-end tests and a developer's own machine. A message to it is made, signed and answered as one
/// to a real jail over HTTPS (<see cref="SignedHttpsClient"/>), but the line it goes over ends inside this server, at <see cref="CountyJail"/>: nothing leaves the host, so going live needs no
/// agreement (D3) and it works while real traffic is off (D5).
/// </summary>
/// <remarks>
/// It is a jail in law, so the release table holds back from it all that it holds back from a real one. Registered only where the demo is on
/// (<see cref="InterfaceConnectorRegistration.AddInterfaceSimulators"/>).
/// </remarks>
public sealed class CountyJailConnector(IInterfaceFileReader files, TimeProvider clock, ILogger<CountyJailConnector> logger) : IInterfaceChecker, IInterfaceReceiver
{
    public const string ConnectorKey = "county-jail";

    /// <summary>An address that can exist nowhere (RFC 2606): it is signed and never called.</summary>
    public static readonly Uri Address = new("https://county-jail.invalid/arrests");

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "County Jail (simulated)",
        Description = "An invented jail that runs inside this server, to show how arrests are sent to a jail. It takes each arrest signed with the connection's secret, as a real jail's "
            + "system would, answers with a booking number, and is held to the same rules on what may leave. Nothing it is sent leaves the server. "
            + $"To see what happens when a jail does not answer, store a signing secret that starts with \"{CountyJail.SilentSecret}\".",
        SystemKind = InterfaceSystemKind.Jail,
        Direction = InterfaceDirection.Both,
        MessageTypes = [InterfaceMessageTypes.ArrestForBooking, InterfaceMessageTypes.ArrestCancelled, InterfaceMessageTypes.CustodyStatus],
        Transport = InterfaceTransport.InProcess,
        Maximum = new InterfaceMaximum([RestrictableRecordTypes.Arrest], InterfaceMessageTypes.ArrestForBooking.Fields.Select(f => f.Key).ToList(),
            "An arrest for booking: the person, the arrest and its charges. No narrative, victim or witness, and no Social Security number."),
        DestinationKind = InterfaceDestinationKind.Jail,
        ReachesRealSystem = false,
        NeedsAgreement = false,
        SignsRequests = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    /// <summary>The jail itself: what it holds, and what it answers next.</summary>
    public CountyJail Jail { get; } = new(clock);

    public async Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken) =>
        Logged(context.ConnectionId, $"message {delivery.MessageId}",
            await SignedHttpsClient.SendAsync(Jail.Line(context), Address, delivery, context, clock.GetUtcNow(), cancellationToken));

    public async Task<InterfaceDeliveryOutcome> CheckAsync(InterfaceSendContext context, CancellationToken cancellationToken) =>
        Logged(context.ConnectionId, "a check", await SignedHttpsClient.CheckAsync(Jail.Line(context), Address, context, clock.GetUtcNow(), cancellationToken));

    /// <summary>What it calls in with, as a real jail would (PR 13b).</summary>
    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
        Task.FromResult(HandedInMessage.Read(files, message.Content, HandedInMessage.OneItem));

    /// <summary>The message by our id, never its content or the record it is about.</summary>
    private InterfaceDeliveryOutcome Logged(Guid connectionId, string what, InterfaceDeliveryOutcome outcome)
    {
        logger.LogInformation("Jail connection {ConnectionId}: {Message} {Outcome} ({Cause}).", connectionId, what, outcome.Kind, outcome.Cause);
        return outcome;
    }
}
