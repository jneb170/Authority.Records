using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>Who handed a message in (D8): a system's key (PR 11) or a signed-in person's upload (PR 5a), exactly one.</summary>
public sealed record InterfaceHandedInBy(Guid? KeyId, Guid? UserId)
{
    public static InterfaceHandedInBy Key(Guid keyId) => new(keyId, null);
    public static InterfaceHandedInBy Person(Guid userId) => new(null, userId);
}

/// <summary>
/// What storing a message answered (D8 step 2): its id, when it was received, and whether the source's identifier had already
/// been received on that connection, in which case nothing was stored and both are the first one's (the systems route answers
/// 200, not 202).
/// </summary>
public sealed record InterfaceReceipt(Guid MessageId, DateTime ReceivedUtc, bool AlreadyHad);

/// <summary>
/// The source's identifier was already received on the connection with other content (PR 11): not a repeat, which is answered
/// with the first one's id, but a message that would otherwise be lost without a word. A system that sends a call's number as
/// the identifier of each of its updates meets this at its first update. Nothing was stored.
/// </summary>
public sealed class InterfaceMessageIdReusedException(Guid firstMessageId)
    : DomainException(ErrorCode,
        "This identifier was already used for a message with other content, so nothing was stored. Give each message an identifier of its own, "
        + "an update of the same call included.")
{
    public const string ErrorCode = "message-id-reused";

    /// <summary>The message the identifier belongs to.</summary>
    public Guid FirstMessageId { get; } = firstMessageId;
}

/// <summary>What storing a file's items answered (PR 5a): the batch they share, and how many messages it is.</summary>
public sealed record InterfaceBatchReceipt(Guid BatchId, int Messages);

/// <summary>
/// The message store's front door (roadmap 1G.0, D8 step 2): receive, store, answer, stop. The content is stored raw and
/// encrypted (D32) beside its connection, its message type, who handed it in, when, and its keyed digest; nothing is read or
/// decided until the inbound worker takes it. The agency is always the connection's, never anything in the message.
/// </summary>
/// <remarks>
/// The file upload (PR 5a, <see cref="ReceiveBatchAsync"/>) and PR 11's systems route call it from their own requests, which
/// carry their permissions and their audit row (D33). The caller has found the connection through the agency's own filters.
/// </remarks>
public static class InterfaceMessageStore
{
    /// <summary>What a connection's content digests are made for: the same content on two connections never digests alike.</summary>
    public static string DigestContext(Guid connectionId) => $"InterfaceMessages:{connectionId:D}";

    /// <summary>
    /// Stores <paramref name="content"/> as a message of <paramref name="messageType"/> received on
    /// <paramref name="connection"/> at <paramref name="receivedUtc"/>. A repeat of <paramref name="sourceMessageId"/> on the
    /// connection, in the same mode (test or live), stores nothing and answers with the first message's id (D8).
    /// </summary>
    /// <exception cref="InterfaceMessageIdReusedException">The identifier is another message's: its content was not this.</exception>
    /// <exception cref="DomainException">
    /// The connection is not receiving (it must be in test or live), its connector does not receive that message type, the
    /// content is empty or too large, or the source's identifier is not one the monitor can show.
    /// </exception>
    public static async Task<InterfaceReceipt> ReceiveAsync(
        IApplicationDbContext db,
        IFieldProtector protector,
        IInterfaceConnectorRegistry registry,
        InterfaceConnection connection,
        InterfaceMessageType messageType,
        ReadOnlyMemory<byte> content,
        string? sourceMessageId,
        InterfaceHandedInBy handedInBy,
        DateTime receivedUtc,
        CancellationToken cancellationToken)
    {
        EnsureReceives(registry, connection, messageType);
        EnsureWithinLimit(content);

        var testMode = connection.Status == InterfaceConnectionStatus.Test;
        var sourceId = InterfaceMessage.CheckedSourceMessageId(sourceMessageId);
        var digest = await DigestAsync(protector, connection, content, cancellationToken);
        if (sourceId is not null && await FindBySourceAsync(db, connection, testMode, sourceId, digest, cancellationToken) is { } first)
            return first;

        var (message, stored) = await MakeAsync(
            db, protector, connection, messageType, content, digest, sourceId, handedInBy, receivedUtc, batch: null, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (sourceId is not null)
        {
            // Two hand-overs of one identifier at once: the unique index kept the first. Answer with its id.
            db.Detach(stored);
            db.Detach(message);
            if (await FindBySourceAsync(db, connection, testMode, sourceId, digest, cancellationToken) is { } raced)
                return raced;
            throw;
        }
        return new InterfaceReceipt(message.Id, message.ReceivedUtc, AlreadyHad: false);
    }

    /// <summary>
    /// Stores each of <paramref name="contents"/>, the items of one file in its order, as a message of its own under one batch
    /// (PR 5a, "a file of many calls is one message per call under one batch"), all in one save: the whole file is stored, or
    /// nothing of it. They share one time received, and their place in the file orders them. An item has no identifier of the
    /// source's own message: one sent before, unchanged, is told by its content (D8) when it is processed. The same file sent
    /// again is told here, by all its items in their order, and its messages say when it first came.
    /// </summary>
    /// <exception cref="DomainException">As <see cref="ReceiveAsync"/>; and when the file held no item.</exception>
    public static async Task<InterfaceBatchReceipt> ReceiveBatchAsync(
        IApplicationDbContext db,
        IFieldProtector protector,
        IInterfaceConnectorRegistry registry,
        InterfaceConnection connection,
        InterfaceMessageType messageType,
        IReadOnlyList<ReadOnlyMemory<byte>> contents,
        InterfaceHandedInBy handedInBy,
        DateTime receivedUtc,
        CancellationToken cancellationToken)
    {
        EnsureReceives(registry, connection, messageType);
        if (contents.Count == 0)
            throw new DomainException("interface.message.content", "The file holds nothing to store.");
        foreach (var content in contents)
            EnsureWithinLimit(content);

        var digests = new List<string>(contents.Count);
        foreach (var content in contents)
            digests.Add(await DigestAsync(protector, connection, content, cancellationToken));
        var firstReceivedUtc = await FileFirstReceivedAsync(db, connection, digests, cancellationToken);

        var batchId = Guid.NewGuid();
        // Accepted together too, by its count (PR 23, A28), where the engine considers what the connection brings.
        var acceptance = connection.Status == InterfaceConnectionStatus.Live && handedInBy.UserId is { } uploader
            ? await AcceptanceBatches.MakeAsync(
                db, connection, InterfaceAcceptanceBatchOrigins.File, contents.Count, uploader, receivedUtc, cancellationToken, id: batchId)
            : null;
        for (var i = 0; i < contents.Count; i++)
            await MakeAsync(db, protector, connection, messageType, contents[i], digests[i], sourceId: null, handedInBy, receivedUtc,
                new InterfaceBatchPlace(batchId, i + 1, firstReceivedUtc, acceptance?.Id), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new InterfaceBatchReceipt(batchId, contents.Count);
    }

    /// <summary>
    /// When the file of these items, in this order, was first uploaded to the connection in the same mode, or null when it was
    /// not. A dispatch export often gives no update number or time, so without this an old file uploaded again by mistake would
    /// be the newest word on every call in it, and undo what later files said (a call's type, and so who may see it, included).
    /// </summary>
    private static async Task<DateTime?> FileFirstReceivedAsync(
        IApplicationDbContext db, InterfaceConnection connection, List<string> digests, CancellationToken cancellationToken)
    {
        var testMode = connection.Status == InterfaceConnectionStatus.Test;
        var (first, last, count) = (digests[0].ToLowerInvariant(), digests[^1].ToLowerInvariant(), digests.Count);
        var messages = db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(m => m.ConnectionId == connection.Id && m.JurisdictionId == connection.JurisdictionId && m.AgencyId == connection.AgencyId
                        && m.TestMode == testMode && m.BatchId != null);
        // As long, and alike at both ends: few enough to compare whole, even where every export begins with the same call.
        var alike = await messages
            .Where(m => m.ContentDigest == first && m.BatchPosition == 1
                        && messages.Any(l => l.BatchId == m.BatchId && l.BatchPosition == count && l.ContentDigest == last)
                        && !messages.Any(l => l.BatchId == m.BatchId && l.BatchPosition > count))
            .OrderBy(m => m.ReceivedUtc).ThenBy(m => m.Id)
            .Select(m => new { m.BatchId, m.ReceivedUtc, m.FileFirstReceivedUtc })
            .ToListAsync(cancellationToken);
        foreach (var file in alike)
        {
            var theirs = await messages.Where(m => m.BatchId == file.BatchId).OrderBy(m => m.BatchPosition)
                .Select(m => m.ContentDigest).ToListAsync(cancellationToken);
            if (theirs.SequenceEqual(digests, StringComparer.OrdinalIgnoreCase))
                return file.FileFirstReceivedUtc ?? file.ReceivedUtc;
        }
        return null;
    }

    private static Task<string> DigestAsync(
        IFieldProtector protector, InterfaceConnection connection, ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
        protector.DigestAsync(content, DigestContext(connection.Id), cancellationToken);

    private static void EnsureReceives(IInterfaceConnectorRegistry registry, InterfaceConnection connection, InterfaceMessageType messageType)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(messageType);

        if (connection.Status is not (InterfaceConnectionStatus.Test or InterfaceConnectionStatus.Live))
            throw new DomainException("interface.message.not-receiving",
                $"The connection is {Describe(connection.Status)}: it receives messages only while in test or live.");
        if (registry.Find(connection.ConnectorKey) is not IInterfaceReceiver receiver
            || !receiver.Descriptor.MessageTypes.Contains(messageType)
            || messageType.Direction != InterfaceDirection.Inbound)
            throw new DomainException("interface.message.type",
                $"This connection does not receive the message type {messageType.Key} version {messageType.Version}.");
    }

    private static void EnsureWithinLimit(ReadOnlyMemory<byte> content)
    {
        if (content.IsEmpty)
            throw new DomainException("interface.message.content", "The message is empty.");
        if (content.Length > InterfaceMessage.MaxContentBytes)
            throw new DomainException("interface.message.content",
                $"The message is larger than {InterfaceMessage.MaxContentBytes / (1024 * 1024)} MB, the most one message may carry.");
    }

    /// <summary>The message and its encrypted content, added to <paramref name="db"/> and not saved.</summary>
    private static async Task<(InterfaceMessage Message, InterfaceMessageContent Stored)> MakeAsync(
        IApplicationDbContext db, IFieldProtector protector, InterfaceConnection connection, InterfaceMessageType messageType,
        ReadOnlyMemory<byte> content, string digest, string? sourceId, InterfaceHandedInBy handedInBy, DateTime receivedUtc,
        InterfaceBatchPlace? batch, CancellationToken cancellationToken)
    {
        var message = InterfaceMessage.Receive(
            connection.JurisdictionId, connection.AgencyId, connection.Id, messageType.Key, messageType.Version,
            connection.Status == InterfaceConnectionStatus.Test, receivedUtc, sourceId, digest, handedInBy.KeyId, handedInBy.UserId, batch);
        var stored = InterfaceMessageContent.For(
            message,
            await protector.ProtectAsync(content, InterfaceMessageContent.ProtectionContext(message.Id), cancellationToken),
            receivedUtc);
        db.InterfaceMessages.Add(message);
        db.InterfaceMessageContents.Add(stored);
        return (message, stored);
    }

    /// <summary>
    /// The message the connection already holds with <paramref name="sourceId"/> in that mode, by the connection alone
    /// whatever agency the caller works in: the unique index is per connection and mode, so the question is whether the
    /// insert could succeed. A message is never soft deleted and has no restrictions, so only the agency filter is lifted.
    /// Its content is compared by digest, which one key makes for good; were that key ever lost and replaced, a repeat of a
    /// message from before would read as another content, and be refused rather than taken twice.
    /// </summary>
    private static async Task<InterfaceReceipt?> FindBySourceAsync(
        IApplicationDbContext db, InterfaceConnection connection, bool testMode, string sourceId, string digest, CancellationToken cancellationToken)
    {
        var first = await db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(m => m.ConnectionId == connection.Id && m.JurisdictionId == connection.JurisdictionId && m.AgencyId == connection.AgencyId
                        && m.TestMode == testMode && m.SourceMessageId == sourceId)
            .Select(m => new { m.Id, m.ReceivedUtc, m.ContentDigest })
            .FirstOrDefaultAsync(cancellationToken);
        if (first is null)
            return null;
        if (first.ContentDigest is not null && !string.Equals(first.ContentDigest, digest, StringComparison.OrdinalIgnoreCase))
            throw new InterfaceMessageIdReusedException(first.Id);
        return new InterfaceReceipt(first.Id, first.ReceivedUtc, AlreadyHad: true);
    }

    private static string Describe(InterfaceConnectionStatus status) => status switch
    {
        InterfaceConnectionStatus.Setup => "being set up",
        InterfaceConnectionStatus.Paused => "paused",
        InterfaceConnectionStatus.Retired => "retired",
        _ => status.ToString().ToLowerInvariant(),
    };
}
