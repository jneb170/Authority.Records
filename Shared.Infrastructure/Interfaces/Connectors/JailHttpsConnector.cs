using Microsoft.Extensions.Logging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Https;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>
/// A jail's system that we call (roadmap 1G.0 PR 13, item 1G.7): its vendor, or the county, takes our published message, <c>arrest-for-booking</c>, at an address of its own, and the one that
/// cancels it. Where it can, it calls back with a key of the connection to say what became of the person (<c>custody-status</c>, PR 13b). It is no one
/// vendor's connector: one that needs its vendor's format is a connector of its own, when a pilot agency and that vendor's document are in hand.
/// </summary>
/// <remarks>
/// It reaches a real system, so going live needs the agreement (D3), and nothing is sent, nor its address called at all, while the host allows no real traffic (D5): the demo offers it and it
/// never calls there. It says of itself that it passes on no mark of a court order, so the release table sends it no record under one.
/// </remarks>
public sealed class JailHttpsConnector(ApprovedAddressHandlers lines, IInterfaceFileReader files, TimeProvider clock, ILogger<JailHttpsConnector> logger) : IInterfaceChecker, IInterfaceReceiver
{
    public const string ConnectorKey = "jail-https";

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Jail system over HTTPS",
        Description = "Sends an arrest to the jail's system as it is recorded, so the jail has it when the person arrives. The jail's vendor takes each arrest, and each correction of it, "
            + "at an address the platform operator approves, signed with a secret the jail gives you, and is told when an arrest it was sent is voided. What may leave is decided for each arrest "
            + "by the state's release table. The jail can send back its booking number and where the person stands with it: both are shown on the arrest beside the jail's name.",
        SystemKind = InterfaceSystemKind.Jail,
        Direction = InterfaceDirection.Both,
        MessageTypes = [InterfaceMessageTypes.ArrestForBooking, InterfaceMessageTypes.ArrestCancelled, InterfaceMessageTypes.CustodyStatus],
        Transport = InterfaceTransport.HttpsOut,
        Maximum = new InterfaceMaximum([RestrictableRecordTypes.Arrest], InterfaceMessageTypes.ArrestForBooking.Fields.Select(f => f.Key).ToList(),
            "An arrest for booking: the person, the arrest and its charges. No narrative, victim or witness, and no Social Security number."),
        DestinationKind = InterfaceDestinationKind.Jail,
        ReachesRealSystem = true,
        NeedsAgreement = true,
        SignsRequests = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    public async Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken)
    {
        var address = Address(context);
        using var line = lines.For(address);
        return Logged(context.ConnectionId, $"message {delivery.MessageId}",
            await SignedHttpsClient.SendAsync(line, address.Url, delivery, context, clock.GetUtcNow(), cancellationToken));
    }

    public async Task<InterfaceDeliveryOutcome> CheckAsync(InterfaceSendContext context, CancellationToken cancellationToken)
    {
        var address = Address(context);
        using var line = lines.For(address);
        return Logged(context.ConnectionId, "a check", await SignedHttpsClient.CheckAsync(line, address.Url, context, clock.GetUtcNow(), cancellationToken));
    }

    /// <summary>What the jail calls in with, in our own form: nothing is mapped (PR 13b).</summary>
    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
        Task.FromResult(HandedInMessage.Read(files, message.Content, HandedInMessage.OneItem));

    /// <summary>The message by our id, never its content or the record it is about.</summary>
    private InterfaceDeliveryOutcome Logged(Guid connectionId, string what, InterfaceDeliveryOutcome outcome)
    {
        logger.LogInformation("Jail connection {ConnectionId}: {Message} {Outcome} ({Cause}).", connectionId, what, outcome.Kind, outcome.Cause);
        return outcome;
    }

    private static InterfaceApprovedAddress Address(InterfaceSendContext context) =>
        context.Address ?? throw new InvalidOperationException("A connection with no approved address calls nothing.");
}
