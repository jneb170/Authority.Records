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
/// Two kinds of text are kept back. Why a field contact is kept past its time, and until when, is for who answers for that (1.17, D19), always. What was typed
/// about a file, a narrative or a hazard note is the record's readers' while it is on the record, and once it is taken off it, for who is shown such things
/// there and may open the record; so is why it was taken off, whether or not it was put back. Who did what, to which record and when is told in every case. The
/// super-user opens no record and is shown none of it. Nothing is changed in the entry, which keeps its words and its seal.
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
    /// <param name="OfItsRemoval">They say why it was taken off its record, which the record shows only to who is shown such things.</param>
    internal sealed record Kept(string Entity, string Id, string[] Words, string? MessageAfter = null, bool OfItsRemoval = false);

    /// <summary>The events with such words, by the name an entry has for each.</summary>
    internal static readonly FrozenDictionary<string, Kept> Rules = new Dictionary<string, Kept>
    {
        [Of<FieldContactHoldPlacedDomainEvent>()] = new(nameof(FieldContactHold), nameof(FieldContactHoldPlacedDomainEvent.HoldId),
            [nameof(FieldContactHoldPlacedDomainEvent.HoldReason), nameof(FieldContactHoldPlacedDomainEvent.ReviewOn)], " until "),
        [Of<FieldContactHoldReleasedDomainEvent>()] = new(nameof(FieldContactHold), nameof(FieldContactHoldReleasedDomainEvent.HoldId),
            [nameof(FieldContactHoldReleasedDomainEvent.ReleaseReason)]),

        [Of<AttachmentAddedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentAddedDomainEvent.AttachmentId),
            [nameof(AttachmentAddedDomainEvent.AttachmentTitle), nameof(AttachmentAddedDomainEvent.AttachmentDescription)]),
        [Of<AttachmentDetailsChangedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentDetailsChangedDomainEvent.AttachmentId),
            [nameof(AttachmentDetailsChangedDomainEvent.AttachmentTitle), nameof(AttachmentDetailsChangedDomainEvent.AttachmentDescription)]),
        [Of<AttachmentClearanceWithdrawnDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentClearanceWithdrawnDomainEvent.AttachmentId),
            [nameof(AttachmentClearanceWithdrawnDomainEvent.WithdrawnReason)], Why),
        [Of<AttachmentRemovedDomainEvent>()] = new(nameof(Attachment), nameof(AttachmentRemovedDomainEvent.AttachmentId),
            [nameof(AttachmentRemovedDomainEvent.RemovedReason)], Why, OfItsRemoval: true),

        [Of<NarrativeCreatedDomainEvent>()] = new(nameof(Narrative), nameof(NarrativeCreatedDomainEvent.NarrativeId), [nameof(NarrativeCreatedDomainEvent.Title)]),
        [Of<NarrativeContentUpdatedDomainEvent>()] = new(nameof(Narrative), nameof(NarrativeContentUpdatedDomainEvent.NarrativeId),
            [nameof(NarrativeContentUpdatedDomainEvent.Title)]),

        [Of<PremiseNoteWrittenDomainEvent>()] = new(nameof(PremiseNote), nameof(PremiseNoteWrittenDomainEvent.NoteId), [nameof(PremiseNoteWrittenDomainEvent.Remarks)]),
        [Of<PremiseNoteChangedDomainEvent>()] = new(nameof(PremiseNote), nameof(PremiseNoteChangedDomainEvent.NoteId), [nameof(PremiseNoteChangedDomainEvent.Remarks)]),
        [Of<PremiseNoteRemovedDomainEvent>()] = new(nameof(PremiseNote), nameof(PremiseNoteRemovedDomainEvent.NoteId),
            [nameof(PremiseNoteRemovedDomainEvent.RemovedReason)], Why, OfItsRemoval: true),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The entries that can have words left out of their event, by the event's name.</summary>
    public static readonly string[] EventTypes = [.. Rules.Keys];

    /// <summary>Those that can have them left out of their message too.</summary>
    public static readonly string[] EventTypesSayingThemInTheMessage = [.. Rules.Where(r => r.Value.MessageAfter is not null).Select(r => r.Key)];

    /// <summary>The message and the payload of each of <paramref name="rows"/> that has words left out for this reader, without them.</summary>
    /// <param name="payloadOf">The entry's payload as the reader is shown its old and new values (<see cref="AuditLogValues.ShownAsync"/>).</param>
    public static async Task<Dictionary<Guid, (string Message, string Payload)>> ShownAsync(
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

        var texts = new Dictionary<Guid, (string, string)>();
        foreach (var kind in asked.GroupBy(a => a.Rule.Entity))
        {
            var (still, takenOff) = await ShownOfAsync(db, kind.Key, kind.Select(a => a.Id).ToHashSet(), access, user, cancellationToken);
            foreach (var (row, rule, read, id) in kind)
            {
                if (takenOff.Contains(id) || (!rule.OfItsRemoval && still.Contains(id)))
                    continue;
                var message = rule.MessageAfter is { } after && row.Message.IndexOf(after, StringComparison.Ordinal) is >= 0 and var at
                    ? $"{row.Message[..at].TrimEnd('.')}. {WithheldMessage}"
                    : row.Message;
                // An entry emptied for a court order has none of the words left, and says so itself.
                var hasThem = read is null || rule.Words.Count(read.Remove) > 0;
                if (read is not null && hasThem)
                    read[WithheldProperty] = WithheldMessage;
                if (hasThem || !ReferenceEquals(message, row.Message))
                    texts[row.Id] = (message, read?.ToJsonString() ?? string.Empty);
            }
        }
        return texts;
    }

    /// <summary>
    /// Of the rows in <paramref name="ids"/>, of one kind, those the reader is shown because they are on their record still, and those they are shown taken off
    /// it, or would be: who is shown such rows and may open the record it was on.
    /// </summary>
    private static async Task<(HashSet<Guid> Still, HashSet<Guid> TakenOff)> ShownOfAsync(
        IApplicationDbContext db, string entity, HashSet<Guid> ids, RecordAccess? access, ICurrentUserContext? user, CancellationToken cancellationToken)
    {
        // Every contact of the agency is in the list of those kept and past their time, for who answers for it (FieldContactPresenter.Retention).
        if (entity == nameof(FieldContactHold))
            return ([], access?.ManagesFieldContactRetention == true ? ids : []);

        var still = (await AuditLogValues.StillOnItsRecord(db, entity, ids).ToListAsync(cancellationToken)).ToHashSet();
        var holds = AuditLogValues.Holding(access, user);
        if (access is null || !holds(Permissions.RecordsRead) || !AuditLogValues.MaySeeTakenOff(entity, access, holds))
            return (still, []);

        var records = (await RecordsOf(db, entity, ids).ToListAsync(cancellationToken)).ToDictionary(r => r.Id, r => $"{r.OwnerType}:{r.OwnerId}");
        var open = await AuditLogValues.OpenableAsync(db, records.Values, access, holds, cancellationToken);
        return (still, records.Where(r => open.Contains(r.Value)).Select(r => r.Key).ToHashSet());
    }

    /// <summary>The record each row is on, or was: of a narrative itself, which is opened through the records it is on.</summary>
    private static IQueryable<OnRecord> RecordsOf(IApplicationDbContext db, string entity, HashSet<Guid> ids) => entity switch
    {
        nameof(Attachment) => db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(a => ids.Contains(a.Id))
            .Select(a => new OnRecord(a.Id, a.OwnerType, a.OwnerId)),
        nameof(Narrative) => db.Narratives.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => ids.Contains(n.Id))
            .Select(n => new OnRecord(n.Id, nameof(Narrative), n.Id)),
        nameof(PremiseNote) => db.PremiseNotes.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => ids.Contains(n.Id))
            .Select(n => new OnRecord(n.Id, nameof(Location), n.LocationId)),
        _ => throw new ArgumentOutOfRangeException(nameof(entity), entity, "Nobody said which record such a row is on."),
    };

    private sealed record OnRecord(Guid Id, string OwnerType, Guid OwnerId);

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
