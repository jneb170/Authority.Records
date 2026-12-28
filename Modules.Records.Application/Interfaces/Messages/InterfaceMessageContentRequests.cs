using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>A field of what another system sent, by its name there. <paramref name="Shortened"/>: the value was longer than is shown.</summary>
public sealed record InterfaceContentFieldDto(string Name, string? Value, bool Shortened);

/// <summary>What a message carried: the fields of each item it held, as the other system named them.</summary>
/// <param name="ItemCount">How many items it held; at most <see cref="InterfaceMessageContents.MostItems"/> are shown.</param>
/// <param name="CallIds">The calls it is about, for the audit row: the reader may see each.</param>
public sealed record InterfaceMessageContentDto(
    Guid MessageId, int ItemCount, IReadOnlyList<IReadOnlyList<InterfaceContentFieldDto>> Items, IReadOnlyList<Guid> CallIds) : IAuditSubjects
{
    /// <summary>Opening it is a reading of the message and of each call it is about (D32).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        yield return AuditSubject.ById(AuditSubjects.InterfaceMessage, MessageId);
        foreach (var callId in CallIds)
            yield return AuditSubject.ById(AuditSubjects.CallForService, callId);
    }
}

/// <summary>
/// Opens what a message carried (D32). interface.content adds to the reader's own access and never replaces it: a message type
/// whose content takes a permission of its own takes it here (a call's caller and remarks, <c>call.remarks</c>), one that can tell
/// of a child takes seeing juvenile records, and every record the message names, or can be seen to be about, must be one the
/// reader may see. Always recorded, as an administrator's read, and a refusal names the message too, as does asking for
/// one the agency does not have, which is refused as not found: nothing was opened, so the audit log does not say it was.
/// </summary>
[RequiresPermission(Permissions.InterfaceContent)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.InterfaceMessage, SubjectKey = nameof(MessageId))]
public sealed record GetInterfaceMessageContentQuery(Guid MessageId) : IRequest<InterfaceMessageContentDto>;

/// <summary>Who may open what a message carried, and the reading of it.</summary>
internal static class InterfaceMessageContents
{
    /// <summary>How many items, and how much of one value, are shown.</summary>
    public const int MostItems = 25, MostOfAValue = 4_000, MostCallsNamed = 100;

    private const string RecordWithheld = "This message is about a record you may not see, so you cannot open what it carried.";

    /// <summary>
    /// Why the reader cannot open what <paramref name="message"/> carried, in plain words, as far as its row tells; null when they
    /// can. Opening it also looks for a call its fields name (<see cref="GetInterfaceMessageContentHandler"/>).
    /// </summary>
    public static string? Refusal(ICurrentUserContext currentUser, RecordAccess access, InterfaceMessage message, bool recordWithheld)
    {
        if (!currentUser.HasPermission(Permissions.InterfaceContent))
            return "Opening what a message carried takes the permission interface.content.";
        if (InterfaceMessageTypes.Find(message.MessageTypeKey, message.MessageTypeVersion) is not { } type)
            return "This release does not know the message's type, so it cannot say who may open it.";
        if (TypeRefusal(currentUser, access, type) is { } refusal)
            return refusal;
        if (recordWithheld)
            return RecordWithheld;
        return message.ContentDigest is null || message.ContentClearedUtc is not null ? "What it carried is no longer kept." : null;
    }

    /// <summary>Why the reader can open what no message of <paramref name="type"/> carried, in plain words; null when they can, whatever record each is about.</summary>
    public static string? TypeRefusal(ICurrentUserContext currentUser, RecordAccess access, InterfaceMessageType type)
    {
        // Not while it waits either: it can be of a record its reader may not see, or that a court closed, and nothing has asked yet.
        if (type.ContentGoesWithOutcome)
            return $"What {type.Name} messages carry is shown to nobody, and deleted once they are read. What one said is on the record it is about.";
        if (type.ContentPermission is { } permission && !currentUser.HasPermission(permission))
            return $"{type.Name} messages also take the permission {permission} to open.";
        // Asked whatever the call's type is today: an earlier message of it can carry another one.
        if (type.ContentMayTellOfAChild && !access.QualifiesForUnownedJuvenile)
            return $"{type.Name} messages can be about a child, so they also take the permission {Permissions.RestrictedJuvenile} to open.";
        return null;
    }

    /// <summary>
    /// Refuses content that is about a call its reader may not see, though the message's row names none (it was held, or repeats
    /// another), and answers the calls it is about, for the audit row. A call is one it is about when the message it repeats names
    /// it, or when any value it carries, or that a mapping live now or earlier makes a call's number or identifier of, is that
    /// call's, whichever connection of the agency brought the call. It errs toward refusing.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> CallsSeenAsync(
        IApplicationDbContext db, InterfaceMessage message, InterfaceMessageType type, IReadOnlyList<InterfaceReadItem> items, CancellationToken cancellationToken) =>
        await CallsAsync(db, message, type, items, cancellationToken) ?? throw new UnauthorizedAccessException(RecordWithheld);

    /// <summary>The same, null where <see cref="CallsSeenAsync"/> refuses: for a reader of many messages, who is told of the others.</summary>
    public static async Task<IReadOnlyList<Guid>?> CallsAsync(
        IApplicationDbContext db, InterfaceMessage message, InterfaceMessageType type, IReadOnlyList<InterfaceReadItem> items, CancellationToken cancellationToken)
    {
        if (type.Key != CallForServiceMessage.Key)
            return [];
        var values = items.SelectMany(i => i.Fields).Select(f => f.Value).ToList();
        var mappings = await db.InterfaceMappings.AsNoTracking().Where(m =>
                m.ConnectionId == message.ConnectionId && m.AgencyId == message.AgencyId && m.MessageTypeKey == type.Key
                && m.MessageTypeVersion == type.Version && (m.Status == InterfaceMappingStatus.Live || m.Status == InterfaceMappingStatus.Earlier))
            .ToListAsync(cancellationToken);
        foreach (var mapping in mappings)
        {
            // Only the two that name the call; neither is a time or a code, so no zone and no crosswalk is asked.
            var lines = mapping.Lines.Where(l => l.To is CallForServiceMessage.CallNumber or CallForServiceMessage.CallId).ToList();
            values.AddRange(items.Select(i => InterfaceMappingRunner.Run(type, lines, i, InterfaceCrosswalkBook.None, TimeZoneInfo.Utc))
                .SelectMany(i => new[] { i.Values[CallForServiceMessage.CallNumber].Value, i.Values[CallForServiceMessage.CallId].Value }));
        }
        var known = values.Where(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= InterfaceMessage.SourceMessageIdMaxLength)
            .Select(v => v!.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToList();
        var keys = known.SelectMany(v => new[] { CallForService.KeyOf(v, v), CallForService.KeyOf(null, v) }).ToList();
        // Read to decide, whoever may see each call: only that there is one leaves this method, as a refusal.
        var about = db.CallsForService.AsNoTracking().Where(c =>
            c.AgencyId == message.AgencyId
            && (keys.Contains(c.SourceKey) || known.Contains(c.CallNumber.ToUpper())
                || (message.DuplicateOfMessageId != null && db.InterfaceMessageRecords.Any(r =>
                    r.MessageId == message.DuplicateOfMessageId && r.RecordType == InterfaceMessageRecord.CallForServiceType && r.RecordId == c.Id))));
        var seen = db.CallsForService.WhereVisibleTo(db.Access, db);
        if (await about.AnyAsync(c => !seen.Any(s => s.Id == c.Id), cancellationToken))
            return null;
        return await about.OrderBy(c => c.Id).Select(c => c.Id).Take(MostCallsNamed).ToListAsync(cancellationToken);
    }
}

public sealed class GetInterfaceMessageContentHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry, IFieldProtector protector)
    : IRequestHandler<GetInterfaceMessageContentQuery, InterfaceMessageContentDto>
{
    public async Task<InterfaceMessageContentDto> Handle(GetInterfaceMessageContentQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var message = await db.InterfaceMessages.AsNoTracking().ToldTo(db.Access)
                          .FirstOrDefaultAsync(m => m.Id == request.MessageId && m.AgencyId == agencyId, cancellationToken)
                      ?? throw new InvalidOperationException(InterfaceMessageReading.NotFound);
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);
        var item = (await InterfaceMessageReading.ToItemsAsync(db, connections, [message], cancellationToken))[0];
        if (InterfaceMessageContents.Refusal(currentUser, db.Access, message, item.RecordWithheld) is { } refusal)
            throw message.ContentClearedUtc is null && message.ContentDigest is not null
                ? new UnauthorizedAccessException(refusal)
                : new DomainException("interface.message.content-gone", refusal);

        var type = InterfaceMessageTypes.Find(message.MessageTypeKey, message.MessageTypeVersion)!;
        var connectorKey = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.Id == message.ConnectionId && c.AgencyId == agencyId).Select(c => c.ConnectorKey).FirstAsync(cancellationToken);
        if (registry.Find(connectorKey) is not IInterfaceReceiver receiver || !receiver.Descriptor.MessageTypes.Contains(type))
            throw new DomainException("interface.message.unreadable", "The connection's connector does not read this message in this release.");
        var stored = await db.InterfaceMessageContents.AsNoTracking()
                         .Where(c => c.MessageId == message.Id && c.AgencyId == agencyId).Select(c => c.Protected).FirstOrDefaultAsync(cancellationToken)
                     ?? throw new DomainException("interface.message.content-gone", "What it carried is no longer kept.");

        var reading = await ReadAsync(receiver, message, type, stored, cancellationToken);
        if (!reading.Readable)
            // Not shown as it came: with no fields, nobody can tell whom it is about.
            throw new DomainException("interface.message.unreadable",
                "It cannot be read, so there are no fields to show: " + reading.UnreadableReason);
        var calls = await InterfaceMessageContents.CallsSeenAsync(db, message, type, reading.Items, cancellationToken);
        return new InterfaceMessageContentDto(
            message.Id, reading.Items.Count,
            reading.Items.Take(InterfaceMessageContents.MostItems).Select(i => (IReadOnlyList<InterfaceContentFieldDto>)i.Fields.Select(f =>
                new InterfaceContentFieldDto(f.Key,
                    f.Value is null ? null : InterfaceMappingRunner.Shortened(f.Value, InterfaceMessageContents.MostOfAValue),
                    f.Value?.Length > InterfaceMessageContents.MostOfAValue)).ToList()).ToList(),
            calls.Append(item.CallId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList());
    }

    private async Task<InterfaceReading> ReadAsync(
        IInterfaceReceiver receiver, InterfaceMessage message, InterfaceMessageType type, byte[] stored, CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = await protector.RevealAsync(stored, InterfaceMessageContent.ProtectionContext(message.Id), cancellationToken);
        }
        catch (FieldProtectionException)
        {
            throw new DomainException("interface.message.unopened",
                "What it carried cannot be opened on this server. The reason of each try says why.");
        }
        try
        {
            return await receiver.ReadAsync(new InterfaceReceived(message.Id, type, content),
                new InterfaceReadContext(message.ConnectionId, message.AgencyId, message.TestMode), cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }
}
