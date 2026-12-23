using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Shared.Infrastructure.Interfaces.Https;

/// <summary>What the headers of a message to another system say of it (roadmap 1G.0 PR 13), beside what it holds. All of it is signed.</summary>
/// <param name="Record">Names the record, the same in each message about it; empty for a check.</param>
/// <param name="Sequence">Orders the messages of a record; 0 for a check.</param>
public sealed record InterfaceRequestHead(
    Guid ConnectionId, Guid MessageId, string MessageType, int Version, string Record, long Sequence, DateTimeOffset SentAt);

/// <summary>
/// How a message says that it is this agency's and arrived as it left (roadmap 1G.0 PR 13, D30): HMAC-SHA-256, keyed with the connection's secret, over the address, the
/// headers and the content's SHA-256. The contract, with an example worked through, is <c>Documents/interface-contracts/signed-https.md</c>: the other
/// party builds to it, so a change here is a new scheme (<c>v2</c>) beside this one.
/// </summary>
public static class InterfaceRequestSignature
{
    public const string Scheme = "v1";

    public const string ConnectionHeader = "Interface-Connection";
    public const string MessageIdHeader = "Idempotency-Key";
    public const string MessageTypeHeader = "Interface-Message-Type";
    public const string VersionHeader = "Interface-Message-Version";
    public const string RecordHeader = "Interface-Record";
    public const string SequenceHeader = "Interface-Sequence";
    public const string TimestampHeader = "Interface-Timestamp";
    public const string SignatureHeader = "Interface-Signature";

    /// <summary>The headers of one message, the signature among them, by their names.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Headers(Uri url, InterfaceRequestHead head, ReadOnlySpan<byte> content, ReadOnlySpan<byte> secret)
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new(ConnectionHeader, head.ConnectionId.ToString("D")),
            new(MessageIdHeader, head.MessageId.ToString("D")),
            new(MessageTypeHeader, head.MessageType),
            new(VersionHeader, Number(head.Version)),
            new(TimestampHeader, Number(head.SentAt.ToUnixTimeSeconds())),
            new(SignatureHeader, $"{Scheme}={Sign(TextToSign(url, head, content), secret)}"),
        };
        if (head.Record.Length > 0)
        {
            headers.Add(new(RecordHeader, head.Record));
            headers.Add(new(SequenceHeader, Number(head.Sequence)));
        }
        return headers;
    }

    /// <summary>The ten lines that are signed, in this order, each ended by a line feed but the last.</summary>
    public static string TextToSign(Uri url, InterfaceRequestHead head, ReadOnlySpan<byte> content) => string.Join('\n',
        Scheme,
        url.AbsoluteUri,
        head.ConnectionId.ToString("D"),
        head.MessageId.ToString("D"),
        head.MessageType,
        Number(head.Version),
        head.Record,
        Number(head.Sequence),
        Number(head.SentAt.ToUnixTimeSeconds()),
        Convert.ToHexStringLower(SHA256.HashData(content)));

    public static string Sign(string text, ReadOnlySpan<byte> secret) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
