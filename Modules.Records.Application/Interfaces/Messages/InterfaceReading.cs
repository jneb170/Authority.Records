using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>
/// A connector that receives (roadmap 1G.0, D1, D8 step 3): it reads a stored message's content, in its own system's format,
/// into its own fields. The inbound worker calls it in system mode with the content just opened; what the fields become (the
/// live mapping, the crosswalks, the outcome) is the engine's, not the connector's (PR 4).
/// </summary>
/// <remarks>
/// A receiver never throws for what the content holds: content it cannot read comes back
/// <see cref="InterfaceReading.Unreadable"/>, with a reason in plain words that quotes nothing of it. It writes nothing of the
/// content to a log line, and keeps nothing of it once the call returns.
/// </remarks>
public interface IInterfaceReceiver : IInterfaceConnector
{
    /// <summary>Reads <paramref name="message"/>'s content into the connector's own fields.</summary>
    Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken);
}

/// <summary>A received message handed to its connector to read. <see cref="Content"/> is never logged, and neither is this.</summary>
public sealed record InterfaceReceived(Guid MessageId, InterfaceMessageType MessageType, ReadOnlyMemory<byte> Content)
{
    /// <summary>The message by id, type and size: never its content.</summary>
    public override string ToString() => $"Message {MessageId} ({MessageType.Key} v{MessageType.Version}, {Content.Length} bytes)";
}

/// <summary>What the engine tells a receiver about the connection the message came on.</summary>
/// <param name="TestMode">Received while the connection was in test (D4): it ends as a test result.</param>
/// <param name="Sample">A mapping's sample, not a message: a connector that reads files reads it within the sample's limits.</param>
public sealed record InterfaceReadContext(Guid ConnectionId, Guid AgencyId, bool TestMode, bool Sample = false);

/// <summary>One thing a message carries (one call of a file of calls): its fields by the connector's own names. Never logged.</summary>
public sealed class InterfaceReadItem(IReadOnlyDictionary<string, string?> fields)
{
    public IReadOnlyDictionary<string, string?> Fields { get; } = fields;

    /// <summary>How many fields: never their names or values.</summary>
    public override string ToString() => $"Item of {Fields.Count} fields";
}

/// <summary>What a receiver made of a message's content: the items it read, or why it could not.</summary>
public sealed class InterfaceReading
{
    private InterfaceReading(IReadOnlyList<InterfaceReadItem> items, string? unreadableReason)
    {
        Items = items;
        UnreadableReason = unreadableReason;
    }

    /// <summary>What it read, in order; empty when it could not read it.</summary>
    public IReadOnlyList<InterfaceReadItem> Items { get; }

    /// <summary>Why it could not read it, in plain words that quote nothing of the content; null when it could.</summary>
    public string? UnreadableReason { get; }

    public bool Readable => UnreadableReason is null;

    public static InterfaceReading Read(IReadOnlyList<InterfaceReadItem> items) => new(items ?? throw new ArgumentNullException(nameof(items)), null);

    public static InterfaceReading Unreadable(string reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? throw new ArgumentException("Content that cannot be read comes back with the reason, in plain words.", nameof(reason))
            : new([], reason);

    /// <summary>
    /// What it held, kept after the content is gone (D32): how many items and how many fields, never a name or a value. A
    /// source names its own fields, and a format such as JSON can carry data in a field's name (an object keyed by a person's
    /// name), so the summary quotes none of them; PR 4 names the fields of our own message type, once mapped.
    /// </summary>
    public string Summary()
    {
        if (!Readable)
            return "Not read.";
        var fields = Items.SelectMany(i => i.Fields.Keys).Distinct(StringComparer.Ordinal).Count();
        var items = Items.Count == 1 ? "1 item" : $"{Items.Count} items";
        return $"{items}, {(fields == 1 ? "1 field" : $"{fields} fields")} read.";
    }

    /// <summary>Readable or not, and how many items: never what they hold.</summary>
    public override string ToString() => Readable ? $"Read {Items.Count} items" : "Unreadable";
}
