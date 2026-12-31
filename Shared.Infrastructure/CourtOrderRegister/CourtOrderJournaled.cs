using System.Text.Json;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// One entry of the carried-out journal, read from both its homes (D29, A4). They are compared, never trusted blindly: records
/// are deleted for good on the word of an entry.
/// </summary>
internal sealed class CourtOrderJournaled
{
    private CourtOrderJournaled(Guid id) => Id = id;

    public Guid Id { get; }

    /// <summary>What can be acted on: the copy that is as it was written, and that the other, if it is too, agrees with.</summary>
    public CourtOrderJournalEntry? Entry { get; private init; }

    /// <summary>Every copy there is, sound or not.</summary>
    public IReadOnlyList<CourtOrderJournalEntry> Copies { get; private init; } = [];

    /// <summary>When it was completed, by either home; null for an intent.</summary>
    public DateTime? CompletedAtUtc { get; private init; }

    /// <summary>
    /// One home says, in a form that can be read and that belongs to this entry, that it was completed. Anything less is a sign
    /// that it was, and not enough to delete records for: the attempt may have been undone.
    /// </summary>
    public bool IsCompletionSound { get; private init; }

    /// <summary>One home does not hold it as it was written, or the two differ: somebody has to look at the journal itself.</summary>
    public bool Damaged { get; private init; }

    /// <summary>The accounts database has no such entry, or does not say that it was completed.</summary>
    public bool AccountsLack { get; private init; }

    /// <summary>The store has no such entry, or does not say that it was completed. A damaged object is not a missing one.</summary>
    public bool FilesLack { get; private init; }

    public static IReadOnlyList<CourtOrderJournaled> Merge(IReadOnlyCollection<CourtOrderJournalEntry> accounts, CourtOrderJournalObjects files)
    {
        var rows = accounts.ToDictionary(e => e.Id);
        var objects = files.Entries.ToDictionary(e => e.Id);
        return rows.Keys.Concat(objects.Keys).Concat(files.Unreadable).Concat(files.WithoutIntent).Distinct()
            .Select(id => Of(id, rows.GetValueOrDefault(id), objects.GetValueOrDefault(id), files)).ToList();
    }

    private static CourtOrderJournaled Of(Guid id, CourtOrderJournalEntry? row, CourtOrderJournalEntry? file, CourtOrderJournalObjects files)
    {
        var copies = new[] { row, file }.OfType<CourtOrderJournalEntry>().ToList();
        var sound = copies.Where(e => e.IsIntact).ToList();
        var agree = sound.Count < 2 || sound[0].Says(sound[1]);
        var completed = row?.CompletedAtUtc ?? file?.CompletedAtUtc ?? (files.WithoutIntent.Contains(id) ? row?.WrittenAtUtc ?? DateTime.UtcNow : null);
        return new CourtOrderJournaled(id)
        {
            Entry = agree ? sound.FirstOrDefault() : null,
            Copies = copies,
            CompletedAtUtc = completed,
            IsCompletionSound = row?.CompletedAtUtc is not null || (file?.CompletedAtUtc is not null && !files.Unreadable.Contains(id)),
            Damaged = copies.Count == 0 || sound.Count < copies.Count || !agree || files.Unreadable.Contains(id),
            AccountsLack = row is null || (row.CompletedAtUtc is null && completed is not null),
            FilesLack = !files.Unreadable.Contains(id) && (file is null || (file.CompletedAtUtc is null && completed is not null)),
        };
    }

    /// <summary>It is about a mark, by any copy of it: a line that put one on, or a lift that took them off. Nothing went with it, so its record is always there.</summary>
    public bool IsOfMark => Copies.Any(c => CourtOrderJournalForm.IsOfMark(c.Disposition));

    /// <summary>
    /// It is about a seal, by any copy of it (PR 7b-1b): a line that sealed its record. Its record stays, as a mark's does. The check puts the seal on again
    /// by such an entry where it can be relied on (PR 7b-2, B6), and asks of every other whether the record still carries the seal.
    /// </summary>
    public bool IsOfSeal => Copies.Any(c => c.Disposition == CourtOrders.Seal);

    /// <summary>
    /// It is about an order that was reduced, by any copy of it (PR 10b): the register forgot whom it was about. It names no record, so there is none to hide or
    /// to ask about.
    /// </summary>
    public bool IsOfReduction => Copies.Any(c => c.Disposition == CourtOrderJournalEntry.Reduced);

    /// <summary>It is about what became of an order's person, by any copy of it (PR 10c). As with a reduction there is no record to hide or to ask about.</summary>
    public bool IsOfPerson => Copies.Any(c => c.Disposition == CourtOrderJournalEntry.PersonOut);

    /// <summary>It is about the register alone, and says nothing of what was done to a record.</summary>
    public bool IsOfRegister => IsOfReduction || IsOfPerson;

    /// <summary>What the entry says went, or null when this version does not know its form.</summary>
    public CourtOrderJournalContent? Content => _content ??= Entry switch
    {
        { Format: CourtOrderJournalEntry.FormatOfRows } entry => Read(entry.Content) is { Texts: null, Identity: null, Mark: null } content ? content : null,
        { Format: CourtOrderJournalEntry.FormatWithTexts } entry => Read(entry.Content) is { Texts: not null, Identity: null, Mark: null } content ? content : null,
        { Format: CourtOrderJournalEntry.FormatWithIdentity } entry => Read(entry.Content) is { Identity: not null, Mark: null } content ? content : null,
        { Format: CourtOrderJournalEntry.FormatOfMark or CourtOrderJournalEntry.FormatOfSeal } entry => Read(entry.Content) is { Texts: null, Identity: null, Mark: not null } content ? content : null,
        { Format: CourtOrderJournalEntry.FormatOfReduction } entry => Read(entry.Content) is { Texts: null, Identity: null, Mark: null, Reduction: not null } content ? content : null,
        { Format: CourtOrderJournalEntry.FormatOfPerson } entry => Read(entry.Content) is { Texts: null, Identity: null, Mark: null, Reduction: null, Person: not null } content ? content : null,
        _ => null,
    };

    private CourtOrderJournalContent? _content;

    private static CourtOrderJournalContent? Read(string content)
    {
        try
        {
            return JsonSerializer.Deserialize<CourtOrderJournalContent>(content, CourtOrderJournalFileStore.Json) is
                { RecordType: not null, Rows: not null, Emptied: not null, Files: not null } read
                ? read
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The whole records any copy names, by table, read as far as they can be: what is hidden when the entry cannot be acted on.
    /// </summary>
    public IReadOnlyCollection<(string Table, Guid Id)> Records(IReadOnlyCollection<string> tables)
    {
        var records = new HashSet<(string, Guid)>();
        foreach (var copy in Copies)
        {
            try
            {
                using var content = JsonDocument.Parse(copy.Content);
                if (content.RootElement.ValueKind != JsonValueKind.Object)
                    continue;
                if (Text(content.RootElement, "recordType") is { } type && Guid.TryParse(Text(content.RootElement, "recordId"), out var record)
                    && CourtOrderMarking.FindTableOf(type) is { } of)
                    records.Add((of, record));
                if (content.RootElement.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Object)
                    foreach (var table in rows.EnumerateObject().Where(t => tables.Contains(t.Name) && t.Value.ValueKind == JsonValueKind.Array))
                        foreach (var row in table.Value.EnumerateArray())
                            if (row.ValueKind == JsonValueKind.String && Guid.TryParse(row.GetString(), out var id))
                                records.Add((table.Name, id));
            }
            catch (JsonException)
            {
                // Nothing of this copy can be read. The entry is reported as damaged.
            }
        }
        return records;
    }

    private static string? Text(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
