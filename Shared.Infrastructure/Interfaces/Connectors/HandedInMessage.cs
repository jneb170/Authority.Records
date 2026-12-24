using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Systems;

namespace Shared.Infrastructure.Interfaces.Connectors;

/// <summary>A message that a system hands in over our systems routes (roadmap 1G.0 PR 11): one item, in JSON or XML as its first character says.</summary>
internal static class HandedInMessage
{
    /// <summary>One item of short values, as our own contracts have it: as much as the route takes.</summary>
    public static readonly InterfaceFileLimits OneItem = InterfaceFileLimits.Default with { MaxBytes = ReceiveInterfaceMessageCommand.MaxContentBytes, MaxItems = 1 };

    public static InterfaceReading Read(IInterfaceFileReader files, ReadOnlyMemory<byte> content, InterfaceFileLimits limits) =>
        FormatOf(content.Span) is { } format
            ? files.Read(content, limits, format)
            : InterfaceReading.Unreadable("The message is not JSON or XML.");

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
