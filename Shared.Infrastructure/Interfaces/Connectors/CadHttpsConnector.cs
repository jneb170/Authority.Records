using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>
/// A dispatch system that calls in (roadmap 1G.0 PR 11, items 1G.1 and 1G.2): its vendor writes to our published contract, the
/// systems routes' API document, and hands each call for service in over HTTPS as it changes, with the connection's key. It is no
/// one vendor's connector: the message's own field names go through the mapping the agency writes, which "suggest matches" fills
/// for a system that uses ours.
/// </summary>
/// <remarks>
/// It reaches a real system, so going live needs the agreement (D3), and no key for it can be made while the host allows no live
/// traffic (D5): the demo offers it and it never receives there.
/// </remarks>
public sealed class CadHttpsConnector(IInterfaceFileReader files) : IInterfaceReceiver
{
    public const string ConnectorKey = "cad-https";

    /// <summary>One call: as much as the route takes, and a value as long as the longest remarks kept.</summary>
    public static readonly InterfaceFileLimits Limits = InterfaceFileLimits.Default with
    {
        MaxBytes = ReceiveInterfaceMessageCommand.MaxContentBytes, MaxItems = 1, MaxValueLength = CallRemarks.RemarksMaxLength,
    };

    public static InterfaceConnectorDescriptor Declared { get; } = new()
    {
        Key = ConnectorKey,
        Name = "Dispatch system over HTTPS",
        Description = "Receives calls for service from your dispatch system as they happen. Its vendor sends each call, and each update of it, "
            + "to this server with a key you make for the connection, as JSON or XML. You map its fields and codes once. A report is "
            + "started from a call by an officer, never by the dispatch system.",
        SystemKind = InterfaceSystemKind.Dispatch,
        Direction = InterfaceDirection.Inbound,
        MessageTypes = [InterfaceMessageTypes.CallForService],
        Transport = InterfaceTransport.HttpsIn,
        Maximum = InterfaceMaximum.NoRecords("Receives calls for service: it sends nothing, so no record leaves by it."),
        DestinationKind = InterfaceDestinationKind.ReceivesNothing,
        ReachesRealSystem = true,
        NeedsAgreement = true,
        Mapped = true,
    };

    public InterfaceConnectorDescriptor Descriptor => Declared;

    /// <summary>
    /// A message is one call, in JSON or XML as its first character says. A mapping's sample may hold several, and be a file the
    /// system can export instead (CSV too).
    /// </summary>
    public Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken)
    {
        if (context.Sample)
            return Task.FromResult(files.Read(message.Content, InterfaceFileLimits.Sample with { MaxValueLength = Limits.MaxValueLength }));
        return Task.FromResult(FormatOf(message.Content.Span) is { } format
            ? files.Read(message.Content, Limits, format)
            : InterfaceReading.Unreadable("The message is not JSON or XML."));
    }

    private static InterfaceFileFormat? FormatOf(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> byteOrderMark = [0xEF, 0xBB, 0xBF];
        if (content.StartsWith(byteOrderMark))
            content = content[byteOrderMark.Length..];
        content = content.TrimStart(" \t\r\n"u8);
        return content.IsEmpty ? null : content[0] switch
        {
            (byte)'{' or (byte)'[' => InterfaceFileFormat.Json,
            (byte)'<' => InterfaceFileFormat.Xml,
            _ => null,
        };
    }
}
