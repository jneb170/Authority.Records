using System.Security.Cryptography;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>One field of a message, by our name for it.</summary>
public sealed record InterfaceSentValueDto(string Name, string? Value);

/// <summary>A list in a message (the charges), each item with its fields.</summary>
public sealed record InterfaceSentListDto(string Name, IReadOnlyList<IReadOnlyList<InterfaceSentValueDto>> Items);

/// <summary>What a message to another system said, as it was handed over: the record as it was then.</summary>
public sealed record InterfaceSentContentDto(
    Guid EntryId, string MessageType, string Party, DateTime AtUtc, IReadOnlyList<InterfaceSentValueDto> Fields, IReadOnlyList<InterfaceSentListDto> Lists);

/// <summary>
/// Opens what a message said, through the line of the ledger that says it left (roadmap 1G.0 PR 12b, D32). <c>interface.content</c> adds to the
/// reader's own access and never replaces it: the line must be one they are shown, and the record, and every person of the name index in the message, ones they may see
/// now, whatever they were when it left. It is a view of the record, recorded as one, with the row of a restricted record that was opened where it
/// carries a mark.
/// </summary>
/// <param name="RecordId">The record of the line, as the ledger names it: what the audit row is about. A line of another record is not found.</param>
/// <remarks>Null for a line, or a record, that the reader may not see, as for one that is not there: neither says which.</remarks>
[RequiresPermission(Permissions.InterfaceContent)]
[Audited(AuditKind.View, OpensRecord = true)]
public sealed record GetInterfaceSentContentQuery(Guid EntryId, [property: AuditKeep] string RecordType, Guid RecordId)
    : IRequest<InterfaceSentContentDto?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        RestrictableRecordTypes.All.Contains(RecordType) ? AuditSubjects.ByIds((RecordType, RecordId)) : [];
}

/// <summary>Keeps what is sent, and reads it again.</summary>
public static class InterfaceSentContents
{
    /// <summary>
    /// Adds what the message says, protected, for the caller to save with the ledger's line before the message is handed over. The same message handed over again
    /// keeps its one row, for as long as the last time asks.
    /// </summary>
    public static async Task KeepAsync(
        IApplicationDbContext db, IFieldProtector protector, InterfaceSendState state, Guid messageId, ReadOnlyMemory<byte> content, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (await db.InterfaceSentContents.FirstOrDefaultAsync(c => c.MessageId == messageId, cancellationToken) is { } kept)
            kept.HandedOverAgain(nowUtc);
        else
            db.InterfaceSentContents.Add(InterfaceSentContent.For(state, messageId,
                await protector.ProtectAsync(content, InterfaceSentContent.ProtectionContext(messageId), cancellationToken), nowUtc));
    }

    /// <summary>The fields and the lists of a message of <paramref name="type"/>, by their names; what the type does not have is not shown.</summary>
    internal static (IReadOnlyList<InterfaceSentValueDto> Fields, IReadOnlyList<InterfaceSentListDto> Lists) Read(InterfaceMessageType type, ReadOnlyMemory<byte> content)
    {
        using var message = JsonDocument.Parse(content);
        return (Of(message.RootElement, list: null),
            type.Fields.Where(f => f.List is not null).Select(f => f.List!).Distinct()
                .Where(l => message.RootElement.TryGetProperty(l, out var items) && items.ValueKind == JsonValueKind.Array)
                .Select(l => new InterfaceSentListDto(char.ToUpperInvariant(l[0]) + l[1..], message.RootElement.GetProperty(l).EnumerateArray().Select(i => Of(i, l)).ToList()))
                .ToList());

        IReadOnlyList<InterfaceSentValueDto> Of(JsonElement item, string? list) =>
            type.Fields.Where(f => f.List == list && item.TryGetProperty(f.Key, out _))
                .Select(f => new InterfaceSentValueDto(f.Name, item.GetProperty(f.Key).ToString())).ToList();
    }

    /// <summary>
    /// Which fields two messages of <paramref name="type"/> about one record say differently, by name and never by what they say; of a list with more or fewer
    /// items, the list. None when they say the same; null when <paramref name="sent"/> is another kind of message.
    /// </summary>
    internal static IReadOnlyList<string>? DifferingFields(InterfaceMessageType type, ReadOnlyMemory<byte> sent, ReadOnlyMemory<byte> now)
    {
        using var before = JsonDocument.Parse(sent);
        using var after = JsonDocument.Parse(now);
        if (Text(before.RootElement, "message-type") != Text(after.RootElement, "message-type"))
            return null;
        var names = type.Fields.Where(f => f.List is null && Text(before.RootElement, f.Key) != Text(after.RootElement, f.Key)).Select(f => f.Name).ToList();
        foreach (var list in type.Fields.Where(f => f.List is not null).Select(f => f.List!).Distinct())
        {
            var (these, those) = (Items(before.RootElement, list), Items(after.RootElement, list));
            if (these.Count != those.Count)
                names.Add(char.ToUpperInvariant(list[0]) + list[1..]);
            else
                names.AddRange(type.Fields.Where(f => f.List == list && these.Zip(those).Any(p => Text(p.First, f.Key) != Text(p.Second, f.Key))).Select(f => f.Name));
        }
        // What differs is in no field the type names (a version of it that this release does not write): something does.
        return names.Count == 0 && !sent.Span.SequenceEqual(now.Span) ? null : names;

        static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var value) ? value.GetRawText() : null;

        static List<JsonElement> Items(JsonElement message, string list) =>
            message.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().ToList() : [];
    }
}

public sealed class GetInterfaceSentContentHandler(IApplicationDbContext db, ITenantProvider tenant, IFieldProtector protector)
    : IRequestHandler<GetInterfaceSentContentQuery, InterfaceSentContentDto?>
{
    private const string Gone = "What the message said is no longer kept.";

    public async Task<InterfaceSentContentDto?> Handle(GetInterfaceSentContentQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var access = db.Access;
        // The one kind of record that is sent so far; the next brings its own question here.
        if (request.RecordType != RestrictableRecordTypes.Arrest
            || !await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(access).AnyAsync(a => a.Id == request.RecordId, cancellationToken))
            return null;
        // As the ledger shows it: a line about a court order is not there for who may not know of one, nor is a sealed record's to any but its custodian.
        var entry = await InterfaceLedgerReading.ShownTo(access, db.InterfaceLedgerEntries.AsNoTracking().Include(e => e.People).Where(e => e.AgencyId == agencyId))
            .FirstOrDefaultAsync(e => e.Id == request.EntryId && e.RecordType == request.RecordType && e.RecordId == request.RecordId, cancellationToken);
        if (entry is null)
            return null;
        if (entry.MessageId is not { } messageId)
            throw new DomainException("interface.ledger.not-sent", "The record was held back, so no message was made.");
        await RequireSeesPeopleAsync(access, entry.People.Select(p => p.NameId).ToList(), cancellationToken);

        var type = InterfaceMessageTypes.Find(entry.MessageTypeKey, entry.MessageTypeVersion)
                   ?? throw new DomainException("interface.message.unreadable", "This release does not know the message's type, so it cannot show it.");
        var stored = await db.InterfaceSentContents.AsNoTracking().Where(c => c.MessageId == messageId && c.AgencyId == agencyId && c.RecordId == entry.RecordId)
                         .Select(c => c.Protected).FirstOrDefaultAsync(cancellationToken)
                     ?? throw new DomainException("interface.message.content-gone", Gone);
        byte[] content;
        try
        {
            content = await protector.RevealAsync(stored, InterfaceSentContent.ProtectionContext(messageId), cancellationToken);
        }
        catch (FieldProtectionException)
        {
            throw new DomainException("interface.message.unopened", "What the message said cannot be opened on this server.");
        }
        try
        {
            var (fields, lists) = InterfaceSentContents.Read(type, content);
            return new InterfaceSentContentDto(entry.Id, type.Name, entry.Party, entry.AtUtc, fields, lists);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <summary>
    /// Refuses a message that names a person of the name index whom the reader may not see. One whose name record was merged into another, or deleted,
    /// since then is nobody's to see any more, and does not stop who may see the arrest that says as much.
    /// </summary>
    private async Task RequireSeesPeopleAsync(RecordAccess access, IReadOnlyList<Guid> people, CancellationToken cancellationToken)
    {
        List<Guid> there;
        using (SystemAccess.Begin())
            there = await db.Names.AsNoTracking().Where(n => people.Contains(n.Id)).Select(n => n.Id).ToListAsync(cancellationToken);
        var seen = await db.Names.AsNoTracking().WhereVisibleTo(access).Where(n => there.Contains(n.Id)).CountAsync(cancellationToken);
        if (seen < there.Count)
            throw new UnauthorizedAccessException("This message names a person you may not see, so you cannot open what it said.");
    }
}
