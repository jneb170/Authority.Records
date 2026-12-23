using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Simulators;

/// <summary>
/// Northline CAD (roadmap 1G.0 PR 10, item 4.6): an invented dispatch system, for the demo, the end-to-end tests and a developer's
/// own machine. It hands in one call for service a message, in JSON with field names of its own, and the connection's mapping makes
/// our call of it, as a real system's would. What plays the dispatch system runs inside the host (the demo's
/// <c>NorthlineCadSimulator</c>) and calls in with the connection's key, so nothing reaches another system and going live needs no agreement (D3, D5).
/// </summary>
/// <remarks>
/// Registered only where the demo is on (<see cref="InterfaceConnectorRegistration.AddInterfaceSimulators"/>): a host
/// with the demo off never offers it.
/// </remarks>
public sealed class NorthlineCadConnector(IInterfaceFileReader files) : IInterfaceReceiver
{
    public const string ConnectorKey = "northline-cad";

    /// <summary>One call: 64 KiB is many times the longest the simulator sends.</summary>
    public static readonly InterfaceFileLimits Limits = InterfaceFileLimits.Default with { MaxBytes = 64 * 1024, MaxItems = 1 };

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Northline CAD (simulated)",
        Description = "An invented dispatch system that runs inside this server, to show a dispatch interface at work. It calls in with "
            + "the connection's key, as a real system would, and sends made-up calls for service by itself while its connection is in test "
            + "or on. You match its fields and codes once, as you would for a real system.",
        SystemKind = InterfaceSystemKind.Dispatch,
        Direction = InterfaceDirection.Inbound,
        MessageTypes = [InterfaceMessageTypes.CallForService],
        Transport = InterfaceTransport.InProcess,
        Maximum = InterfaceMaximum.NoRecords("Receives made-up calls for service: it sends nothing, so no record leaves by it."),
        DestinationKind = InterfaceDestinationKind.ReceivesNothing,
        ReachesRealSystem = false,
        NeedsAgreement = false,
        Mapped = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
        Task.FromResult(files.Read(message.Content, context.Sample ? InterfaceFileLimits.Sample : Limits, InterfaceFileFormat.Json));
}
