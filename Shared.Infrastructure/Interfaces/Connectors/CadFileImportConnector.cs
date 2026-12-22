using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>
/// The CAD file import (roadmap 1G.0 PR 5a, item 4.6): the calls for service of a dispatch system that can export a file, in
/// CSV, JSON or XML, which a signed-in person uploads. It knows no vendor's format: the file's own fields go through the
/// mapping the agency writes on its connection. The agency uploads its own file, so nothing reaches another system by machine
/// and going live needs no agreement (D3's exception).
/// </summary>
/// <remarks>
/// A file is split when it is uploaded (<see cref="ReadFile"/>), and each call of it is stored as a message holding that one
/// call's fields (<see cref="InterfaceFileItem"/>), which <see cref="ReadAsync"/> reads back. A mapping's sample is a file as it
/// is exported, read within the sample's limits.
/// </remarks>
public sealed class CadFileImportConnector(IInterfaceFileReader files) : IInterfaceFileImporter
{
    public const string ConnectorKey = "cad-file-import";

    /// <summary>
    /// A day's calls and more: 8 MiB, 5,000 calls, 200 fields a call, a value as long as the longest remarks kept, 16 deep. The
    /// whole file is read in memory; what its calls come to once split is bounded by the upload itself.
    /// </summary>
    public static readonly InterfaceFileLimits Limits =
        InterfaceFileLimits.Default with { MaxBytes = InterfaceMessage.MaxContentBytes, MaxValueLength = CallRemarks.RemarksMaxLength };

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Dispatch file import",
        Description = "Brings in calls for service from a file your dispatch system exports (CSV, JSON or XML), which you upload each day or "
            + "as often as you like. You map its fields and codes once. The calls are listed as dispatch sent them; a report is started "
            + "from a call by an officer, never by the file.",
        SystemKind = InterfaceSystemKind.Dispatch,
        Direction = InterfaceDirection.Inbound,
        MessageTypes = [InterfaceMessageTypes.CallForService],
        Transport = InterfaceTransport.FileUpload,
        Maximum = InterfaceMaximum.NoRecords("Receives calls for service: it sends nothing, so no record leaves by it."),
        DestinationKind = InterfaceDestinationKind.ReceivesNothing,
        ReachesRealSystem = false,
        NeedsAgreement = false,
        Mapped = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    public InterfaceFileLimits FileLimits => Limits;

    public InterfaceReading ReadFile(ReadOnlyMemory<byte> file) => files.Read(file, Limits);

    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Sample
            ? files.Read(message.Content, Limits with { MaxBytes = InterfaceFileLimits.Sample.MaxBytes, MaxItems = InterfaceFileLimits.Sample.MaxItems })
            : files.Read(message.Content, Limits with { MaxItems = 1 }, InterfaceFileFormat.Json));
}
