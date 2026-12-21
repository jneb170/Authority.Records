using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>
/// The mapping test bench (roadmap 1G.0 PR 4): a mapped connector that reads a test file of made-up items, in CSV, JSON or
/// XML, through the file readers (<see cref="IInterfaceFileReader"/>), into the test item message type
/// (<see cref="InterfaceMessageTypes.TestItemIn"/>). It reaches no outside system and needs no agreement: an administrator
/// uploads the file. Use it to try a mapping and its crosswalk before a real connector exists; nothing applies a test item.
/// </summary>
public sealed class TestFileConnector(IInterfaceFileReader files) : IInterfaceReceiver
{
    public const string ConnectorKey = "test-file";

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Test file (mapping test bench)",
        Description = "Reads a file of made-up test items (CSV, JSON or XML) through a mapping you write. Use it to try mapping fields "
            + "and codes: nothing it reads changes a record, and nothing leaves the server.",
        SystemKind = InterfaceSystemKind.TestBench,
        Direction = InterfaceDirection.Inbound,
        MessageTypes = [InterfaceMessageTypes.TestItemIn],
        Transport = InterfaceTransport.FileUpload,
        Maximum = InterfaceMaximum.NoRecords("Made-up test items only: no record and no person."),
        DestinationKind = InterfaceDestinationKind.ReceivesNothing,
        ReachesRealSystem = false,
        NeedsAgreement = false,
        Mapped = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
        Task.FromResult(files.Read(message.Content, context.Sample ? InterfaceFileLimits.Sample : InterfaceFileLimits.Default));
}
