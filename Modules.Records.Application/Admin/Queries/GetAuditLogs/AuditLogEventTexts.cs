using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// Which words of an entry's own text, its message and its event, its reader is shown (the 1.4 specification, "What an entry's own text keeps back"): what the
/// record's own screen keeps from somebody, the log keeps from them too, as it does for the old and new values beside it (<see cref="AuditLogValues"/>).
/// </summary>
/// <remarks>
/// Why a field contact is kept past its time, and until when, is for who answers for that (1.17, D19), always. What was said of a file is for who may open the
/// record while it is on it, and once it is taken off, for who is also shown removed files there (1.8, D8); so is why it was taken off, whether or not it was
/// put back. Who did what, to which record and when is told in every case. The super-user opens no record and is shown none of it.
/// Nothing is changed in the entry, which keeps its words and its seal.
/// </remarks>
internal static class AuditLogEventTexts
{
    /// <summary>What an entry's event says in place of the words that were left out.</summary>
    public const string WithheldProperty = "TextWithheld";

    /// <summary>The text of <see cref="WithheldProperty"/>, and of a message, after what it says to everybody.</summary>
    public const string WithheldMessage = "Part of this entry is left out here. It is shown to those who may see it on the record itself.";

    private const string Why = " Reason: ";

    /// <param name="Entity">The kind of row the words are about.</param>
    /// <param name="Id">The event's property that says which.</param>
    /// <param name="Words">The event's properties that hold them.</param>
    /// <param name="MessageAfter">What stands before them in the entry's message; null where the message does not say them.</param>
    /// <param name="OfItsRemoval">They say why it was taken off its record, which the record shows only to who is shown removed files.</param>
    internal sealed record Kept(string Entity, string Id, string[] Words, string? MessageAfter = null, bool OfItsRemoval = false);

    /// <summary>An entry's text as a reader is shown it.</summary>
    /// <param name="Said">What its message says of the change.</param>
    /// <param name="Payload">Its payload.</param>
    /// <param name="IsCut">Some of the message was left out, which the page says after the rest.</param>
    internal readonly record struct Text(string Said, string Payload, bool IsCut = false)
    {
        /// <summary>
        /// The message for the page. A search of the text is asked of <see cref="Said"/> alone: a word of the notice would find the entries whose hidden words
        /// have it too, and no others.
        /// </summary>
        public string Message => IsCut ? $"{Said.TrimEnd('.')}. {WithheldMessage}" : Said;
    }

    /// <summary>The events with such words, by the name an entry has for each.</summary>
    internal static readonly FrozenDictionary<string, Kept> Rules = new Dictionary<string, Kept>
    {
        [Of<FieldContactHoldPlacedDomainEvent>()] = new(nameof(FieldContactHold), nameof(FieldContactHoldPlacedDomainEvent.HoldId),
            [nameof(FieldContactHoldPlacedDomainEvent.HoldReason), nameof(FieldContactHoldPlacedDomainEvent.ReviewOn)], " until "),
        [Of<FieldContactHoldReleasedDomainEvent>()] = new(nameof(FieldContactHold), nameof(FieldContactHoldReleasedDomainEvent.HoldId),
            [nameof(FieldContactHoldReleasedDomainEvent.ReleaseReason)]),

        [Of<AttachmentAddedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentAddedDomainEvent.AttachmentId),
            [nameof(AttachmentAddedDomainEvent.AttachmentTitle), nameof(AttachmentAddedDomainEvent.AttachmentDescription),
                nameof(AttachmentAddedDomainEvent.TypeCode), nameof(AttachmentAddedDomainEvent.TakenAtUtc)]),
        [Of<AttachmentDetailsChangedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentDetailsChangedDomainEvent.AttachmentId),
            [nameof(AttachmentDetailsChangedDomainEvent.AttachmentTitle), nameof(AttachmentDetailsChangedDomainEvent.AttachmentDescription),
                nameof(AttachmentDetailsChangedDomainEvent.TypeCode), nameof(AttachmentDetailsChangedDomainEvent.TakenAtUtc)]),
        [Of<AttachmentClearanceWithdrawnDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentClearanceWithdrawnDomainEvent.AttachmentId),
            [nameof(AttachmentClearanceWithdrawnDomainEvent.WithdrawnReason)], Why),
        [Of<AttachmentRemovedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentRemovedDomainEvent.AttachmentId),
            [nameof(AttachmentRemovedDomainEvent.RemovedReason)], Why, OfItsRemoval: true),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The entries that can have words left out of their event, by the event's name.</summary>
    public static readonly string[] EventTypes = [.. Rules.Keys];

    /// <summary>Those that can have them left out of their message too.</summary>
    public static readonly string[] EventTypesSayingThemInTheMessage = [.. Rules.Where(r => r.Value.MessageAfter is not null).Select(r => r.Key)];

    /// <summary>The text of each of <paramref name="rows"/> that has words left out for this reader, without them, by row id.</summary>
    /// <param name="payloadOf">The entry's payload as the reader is shown its old and new values (<see cref="AuditLogValues.ShownAsync"/>).</param>
    public static async Task<Dictionary<Guid, Text>> ShownAsync(
        IApplicationDbContext db, IEnumerable<AuditLogReadModel> rows, Func<AuditLogReadModel, string> payloadOf, RecordAccess? access,
        ICurrentUserContext? user, CancellationToken cancellationToken)
    {
        var asked = new List<(AuditLogReadModel Row, Kept Rule, JsonObject? Event, Guid Id)>();
        foreach (var row in rows)
            if (Rules.TryGetValue(row.EventType, out var rule))
            {
                var read = Read(payloadOf(row));
                asked.Add((row, rule, read, read?[rule.Id] is JsonValue value && value.TryGetValue<Guid>(out var id) ? id : Guid.Empty));
            }

        var texts = new Dictionary<Guid, Text>();
        foreach (var kind in asked.GroupBy(a => a.Rule.Entity))
        {
            var (onRecord, evenRemoved) = await ShownOfAsync(db, kind.Key, kind.Select(a => a.Id).ToHashSet(), access, user, cancellationToken);
            foreach (var (row, rule, read, id) in kind)
            {
                if (evenRemoved.Contains(id) || (!rule.OfItsRemoval && onRecord.Contains(id)))
                    continue;
                var at = rule.MessageAfter is { } after ? row.Message.IndexOf(after, StringComparison.Ordinal) : -1;
                // An entry emptied for a court order has none of the words left, and says so itself.
                var hadThem = read is null || rule.Words.Count(read.Remove) > 0;
                if (read is not null && hadThem)
                    read[WithheldProperty] = WithheldMessage;
                if (hadThem || at >= 0)
                    texts[row.Id] = new(at >= 0 ? row.Message[..at] : row.Message, read?.ToJsonString() ?? string.Empty, IsCut: at >= 0);
            }
        }
        return texts;
    }

    /// <summary>
    /// Of the rows in <paramref name="ids"/>, of one kind, those the reader is shown while they are on their record, and those the reader is shown whether or not
    /// they were taken off it.
    /// </summary>
    private static async Task<(HashSet<Guid> OnRecord, HashSet<Guid> EvenRemoved)> ShownOfAsync(
        IApplicationDbContext db, string entity, HashSet<Guid> ids, RecordAccess? access, ICurrentUserContext? user, CancellationToken cancellationToken)
    {
        // The super-user's log, which opens no record.
        if (access is null)
            return ([], []);
        // Every contact of the agency is in the list of those kept and past their time, for who answers for it (FieldContactPresenter.Retention).
        if (entity == nameof(FieldContactHold))
            return ([], access.ManagesFieldContactRetention ? ids : []);

        var files = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.OwnerType, a.OwnerId, IsRemoved = a.IsDeleted || a.RemovedAtUtc != null }).ToListAsync(cancellationToken);
        // A file is seen by who may open its record, removed or not (1.8, D8).
        if (!Holds(Permissions.RecordsRead))
            return ([], []);
        var open = await AuditLogValues.OpenableAsync(db, files.Select(f => $"{f.OwnerType}:{f.OwnerId}"), access, Holds, cancellationToken);
        var theirs = files.Where(f => open.Contains($"{f.OwnerType}:{f.OwnerId}")).ToList();
        return (theirs.Where(f => !f.IsRemoved).Select(f => f.Id).ToHashSet(), access.CanSeeDeletedAttachments ? theirs.Select(f => f.Id).ToHashSet() : []);

        bool Holds(string permission) => AuditLogValues.HoldsAgencyWide(permission, access, user);
    }

    private static string Of<TEvent>() where TEvent : IDomainEvent => AuditEventTypeFormatter.FromType(typeof(TEvent));

    private static JsonObject? Read(string payload)
    {
        try
        {
            return JsonNode.Parse(payload) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
