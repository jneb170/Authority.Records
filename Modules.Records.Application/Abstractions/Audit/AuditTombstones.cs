namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>What stands where the content of an audit entry was (roadmap 1.20 PR 9). The same for every reason content goes, so it tells none.</summary>
/// <remarks>
/// The PostgreSQL function that writes them (<c>AuditTombstoneFunction</c>) holds the same texts. Changing one is a new function in a new
/// migration, and an entry emptied before keeps what it has.
/// </remarks>
public static class AuditTombstone
{
    public const string Message = "Content removed.";
    public const string Payload = """{"contentRemoved":true}""";
}

/// <summary>The parts of an audit entry that can be emptied. Who did what kind of thing, and when, is never one of them.</summary>
[Flags]
public enum AuditContentParts
{
    None = 0,
    Message = 1,
    Payload = 2,

    /// <summary>The id and the number of the record the entry is about. Its kind stays.</summary>
    Record = 4,

    /// <summary>The restrictable record it was stamped with (<c>RestrictedRecordId</c>).</summary>
    RestrictedRecord = 8,
}

/// <summary>
/// Whose entries, by a person's name record, are emptied where they also name a record: one that stays and does not say it of them any more, or one
/// that is gone. A vehicle or an address, by its own record, for one that is gone.
/// </summary>
/// <param name="Key">The caller's own, for the counts.</param>
/// <param name="Number">The name record's number, for an entry that lists them by number alone.</param>
public readonly record struct AuditPersonOnRecord(Guid NameId, Guid RecordId, Guid Key, long? Number = null);

/// <summary>
/// What an <see cref="IAuditTombstones"/> takes out of the audit trail. Every id has a key of the caller's own, by which the counts come
/// back: a court order's line, or one value for all.
/// </summary>
/// <param name="JurisdictionId">Whose entries: this jurisdiction's, of every agency of it, and those of none.</param>
public sealed record AuditTombstoneRequest(Guid JurisdictionId)
{
    /// <summary>
    /// The ids of what is gone: whole records, and rows of theirs. An entry that names one anywhere loses its message, its payload and
    /// that id, and one that only lists it among others loses it from the list (and see <see cref="WithWhatWasAsked"/>).
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> Removed { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>The record numbers of the whole records among them, for an entry that names one by number alone.</summary>
    public IReadOnlyDictionary<(string RecordType, long Number), Guid> Numbers { get; init; } = new Dictionary<(string, long), Guid>();

    /// <summary>
    /// The ids of what stays and does not say any more what it said, with the rows of it: a change to one from before
    /// <see cref="ChangedBeforeUtc"/> loses its payload, and its message unless <see cref="PlainMessages"/> lists it.
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> Changed { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>
    /// Rows whose text somebody read and left as it is, with the line of each: an entry from before <see cref="ChangedBeforeUtc"/> that holds old and new
    /// values of one is emptied as a change of a record of <see cref="Changed"/> is. The words read are the row's now; what it said before a rewording is
    /// in the trail alone, where nobody reads it for the order (1.20, D23).
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> Read { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>
    /// Every row that was asked for its texts, with the line of each, whether or not it holds one now: an entry from before <see cref="ChangedBeforeUtc"/> that
    /// holds what a text (<see cref="Texts"/>) of one said or came to say, or of a part taken off one, is emptied as one of <see cref="Read"/> is. A text that
    /// was cleared, or went with its part, is in the trail alone, and nobody was shown it for the order.
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> Asked { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>The fields that hold such a text, as the old and new values name them: the kind of row, and the field.</summary>
    public IReadOnlySet<(string Entity, string Field)> Texts { get; init; } = new HashSet<(string, string)>();

    /// <summary>
    /// The fields of rows that stay whose past values went, by the row and the field as the entity names it, with the line of each: an entry from before
    /// <see cref="ChangedBeforeUtc"/> that holds any value of one, old, new or as it stood, is emptied as one of <see cref="Read"/> is (roadmap 1.29, D19). Which value it is
    /// is not asked: a phone or a birth date is there as a code. One that holds none of them says nothing of what went, and is kept.
    /// </summary>
    public IReadOnlyDictionary<(Guid Row, string Field), Guid> PastValues { get; init; } = new Dictionary<(Guid, string), Guid>();

    /// <summary>When it changed. Later changes to it are kept whole.</summary>
    public DateTime ChangedBeforeUtc { get; init; } = DateTime.MaxValue;

    /// <summary>The kinds of change (<c>EventType</c>) whose message says nothing of a person and quotes nothing typed. Any other loses it.</summary>
    public IReadOnlySet<string> PlainMessages { get; init; } = new HashSet<string>();

    /// <summary>
    /// People taken out of a record of <see cref="Changed"/>, or that a record of <see cref="Removed"/> was about: an entry from before
    /// <see cref="ChangedBeforeUtc"/> that names both loses the person.
    /// </summary>
    public IReadOnlyCollection<AuditPersonOnRecord> People { get; init; } = [];

    /// <summary>
    /// Whether an entry that listed any of it among others loses its payload too: what somebody asked for, a name typed into the search that
    /// found it among them. Without it, such an entry loses no more than its place in the list. One of which nothing listed is left loses it either way.
    /// So does a search, a list or an export from before <see cref="ChangedBeforeUtc"/> that found a record of <see cref="Changed"/>.
    /// </summary>
    public bool WithWhatWasAsked { get; init; }

    /// <summary>
    /// The agency whose entries are counted, with those of none; null for every agency's. What another agency's people did with a record that the agencies share is
    /// emptied alike, and is not this one's to be told of.
    /// </summary>
    public Guid? CountedFor { get; init; }

    /// <summary>Only entries from then on, where the earlier ones were done before; null for all.</summary>
    public DateTime? WrittenSinceUtc { get; init; }
}

/// <param name="Entries">Entries that lost something of their own.</param>
/// <param name="Subjects">Records taken off the lists of entries that name several.</param>
public readonly record struct AuditTombstoneCount(Guid Key, int Entries, int Subjects);

/// <summary>
/// Takes a record that is gone out of the audit trail (roadmap 1.20 PR 9; 1.4, "Integrity"): the entries stay, with who did what kind of
/// thing and when, and what they say of the record is replaced. Each replacement is backed by an integrity entry of its own, so every
/// chain still verifies, and content that anything else replaced is still found altered.
/// </summary>
public interface IAuditTombstones
{
    /// <summary>
    /// Empties the entries that <paramref name="request"/> reaches, in the caller's transaction on <paramref name="db"/>. What the caller
    /// changed has to be saved first. Entries of requests still running are not seen: a caller asks again once none can be.
    /// </summary>
    /// <returns>How many were emptied, by key, of those that are counted (<see cref="AuditTombstoneRequest.CountedFor"/>). Done again it finds none, and answers none.</returns>
    Task<IReadOnlyList<AuditTombstoneCount>> ReplaceAsync(
        IApplicationDbContext db, AuditTombstoneRequest request, CancellationToken cancellationToken);
}
